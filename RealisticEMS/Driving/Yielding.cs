using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Pathfind;
using Game.Vehicles;
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using SubLane = Game.Net.SubLane;
using CarLaneFlags = Game.Vehicles.CarLaneFlags;
using Edge = Game.Net.Edge;
using Transform = Game.Objects.Transform;

namespace RealisticEMS
{
    /// <summary>
    /// Shared by every road type: corridor constants and self-check, cars stopped for an emergency vehicle (Hold,
    /// convoy-aware), cars easing back after a corridor (SteerBack), the route ahead, and PassThrough, which lets the
    /// vehicle roll through stopped cars on its real lane. All offsets are in the traffic frame (see LaneOps).
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        private const float Gap = 0.4f;            // metres between a yielding car and the passing vehicle
        private const float GapScan = 250f;        // route ahead in which slow traffic forms the Rettungsgasse
        private const float GapSlow = 8f;          // m/s (~30 km/h): below this traffic counts as slow / jammed
        private const float GapNear = 80f;         // cars at least this far ahead of a vehicle in the gap stop (more when fast)
        private const float GapEnter = 60f;        // the vehicle moves into the gap with slow cars this close (more when fast)
        private const int GapGraceFrames = 120;    // ~2 s: keeps gap mode across short holes in the queue
        private const float GapSpeed = 8f;         // m/s (~30 km/h): vehicle speed while the corridor is forming
        private const float GapSpeedFormed = 14f;  // m/s (~50 km/h): vehicle speed in a formed corridor
        private const float Behind = 30f;          // cars behind the vehicle in its lane stop: nobody follows it through
        private const float HoldBehind = 15f;      // a passed car drives on once this far behind the vehicle's tail
        private const int HoldMaxFrames = 600;     // ~10 s, in case the vehicle stops right after passing
        private const float ConvoyLookback = 200f; // a held car waits while another vehicle in the gap is this close behind it
        private const int StillGiveUp = 600;       // ~10 s standing in a corridor: release everyone
        private const int RetryCooldown = 1200;    // ~20 s before the next try
        private const float BigVehicleLength = 6.5f; // trucks, buses, campers: they keep their line in a one-lane squeeze
        private const float TypicalCarWidth = 2f;
        private const float CorridorBuildingDistance = 100f;

        // Every corridor is made wide enough for the widest emergency vehicle (fire engine), so one gap serves all.
        // The real width is read from the city's fire engines once a save is loaded (MeasureFireEngines).
        private const float MinCorridorVehicle = 2.8f, MaxCorridorVehicle = 3.3f;
        private static float s_FireEngineWidth = MinCorridorVehicle;
        private static float CorridorVehicleWidth => Mod.Setting?.CorridorV2 == true ? s_FireEngineWidth : MinCorridorVehicle; // v1 as it was

        private readonly List<Entity> m_Keys = new List<Entity>(); // reused key buffer (never nested)

        /// <summary>Corridor layout for 1-4 lanes, lane widths 3 / 3.75 m, with and without shoulders; checked at load.</summary>
        public static void SelfCheck()
        {
            const float V = DesignVehicleWidth;
            float W = CorridorVehicleWidth + 2f * Gap;
            foreach (var lw in new[] { 3f, 3.75f })
                foreach (var room in new[] { 0f, 2.5f })
                    for (int n = 1; n <= 4; n++)
                    {
                        var widths = new float[n]; var offsets = new float[n]; var shift = new float[n];
                        for (int k = 0; k < n; k++) { widths[k] = lw; offsets[k] = k * lw; }
                        float line = CorridorLayout(offsets, widths, room, room, shift);
                        string at = $"{n} lane(s), width {lw}, shoulder {room}";
                        // Free space: from the road edge (one lane) or the lane 0 trucks to the lane 1 trucks.
                        float left = n == 1 ? -lw * 0.5f - room : shift[0] + V * 0.5f;
                        float right = n == 1 ? shift[0] - V * 0.5f : offsets[1] + shift[1] - V * 0.5f;
                        if (math.abs(FreeWidth(offsets, widths, room, shift) - (right - left)) > 0.01f) throw new Exception($"Rettungsgasse: free width wrong: {at}");
                        if (room > 0f && right - left < W - 0.01f) throw new Exception($"Rettungsgasse too narrow: {at}");
                        if (line < left - 0.01f || line > right + 0.01f) throw new Exception($"Rettungsgasse: line outside the gap: {at}");
                        if (n > 1 && shift[0] > 0f) throw new Exception($"Rettungsgasse: lane 0 moves the wrong way: {at}");
                        for (int k = n > 1 ? 1 : 0; k < n; k++) if (shift[k] < 0f) throw new Exception($"Rettungsgasse: lane {k} moves the wrong way: {at}");
                        for (int k = 1; k + 1 < n; k++)
                            if (offsets[k + 1] + shift[k + 1] - offsets[k] - shift[k] < V + LaneSqueeze - 0.01f) throw new Exception($"Rettungsgasse: lanes overlap: {at}");
                        if (shift[n - 1] + V * 0.5f > lw * 0.5f + room + Overhang + 0.01f) throw new Exception($"Rettungsgasse: off the road on the kerb side: {at}");
                        if (n > 1 && shift[0] - V * 0.5f < -lw * 0.5f - room - Overhang - 0.01f) throw new Exception($"Rettungsgasse: off the road on the centre side: {at}");

                        // Fire engine kerb layout: everyone to the kerb, the space along the centre line free.
                        foreach (var shared in new[] { true, false })
                        {
                            float need = shared ? W * 0.5f : W;
                            float kerbLine = KerbLayout(offsets, widths, 0f, room, shared, shift);
                            string kat = $"kerb, {at}, shared {shared}";
                            float free = shift[0] - V * 0.5f + lw * 0.5f; // centre line (or road edge) to the lane 0 trucks
                            bool atKerb = shift[n - 1] + V * 0.5f >= lw * 0.5f + room + Overhang - 0.01f; // no more room: narrower is fine
                            if (!atKerb && free < need - 0.01f) throw new Exception($"Rettungsgasse too narrow: {kat}");
                            for (int k = 0; k < n; k++) if (shift[k] < 0f) throw new Exception($"Rettungsgasse: lane {k} moves the wrong way: {kat}");
                            for (int k = 0; k + 1 < n; k++)
                                if (offsets[k + 1] + shift[k + 1] - offsets[k] - shift[k] < V + LaneSqueeze - 0.01f) throw new Exception($"Rettungsgasse: lanes overlap: {kat}");
                            if (shift[n - 1] + V * 0.5f > lw * 0.5f + room + Overhang + 0.01f) throw new Exception($"Rettungsgasse: off the road on the kerb side: {kat}");
                            if (kerbLine < -lw * 0.5f - 0.01f || kerbLine > shift[0] - V * 0.5f + 0.01f) throw new Exception($"Rettungsgasse: fire engine line outside: {kat}");
                        }
                    }
            // One-lane ramp: the vehicle's line hardly moves where cars must stay off the right shoulder.
            {
                float[] one = { 0f }, ramp = { 4f }, shift = new float[1];
                float open = CorridorLayout(one, ramp, 1.7f, 1.7f, shift), near = CorridorLayout(one, ramp, 1.7f, 0f, shift);
                if (math.abs(open - near) > 0.3f) throw new Exception($"Rettungsgasse: line jumps {math.abs(open - near):F2} m near an exit");
            }
            // Two town lanes of 3 m without any shoulder: with normal cars on both sides a fire engine still gets through.
            {
                float[] offsets = { 0f, 3f }, widths = { 3f, 3f }, shift = new float[2];
                CorridorLayout(offsets, widths, 0f, 0f, shift);
                float left = shift[0] - ToEdge(2f) + 1f, right = 3f + shift[1] + ToEdge(2f) - 1f;
                if (right - left < MinCorridorVehicle + 0.1f) throw new Exception($"Rettungsgasse: fire engine does not fit between cars: {right - left:F2} m");
                if (ToEdge(DesignVehicleWidth) != 0f || ToEdge(3f) != 0f) throw new Exception("Rettungsgasse: truck pushed off the road");
            }
            // Wide sidewalk on one or both sides: never narrower than without it, pedestrians keep their strip.
            foreach (var (left, right) in new[] { (0f, SidewalkSpare(4f)), (SidewalkSpare(4f), 0f), (SidewalkSpare(5f), SidewalkSpare(5f)) })
                for (int n = 1; n <= 3; n++)
                {
                    var widths = new float[n]; var offsets = new float[n]; var shift = new float[n];
                    for (int k = 0; k < n; k++) { widths[k] = 3f; offsets[k] = k * 3f; }
                    CorridorLayout(offsets, widths, 0f, 0f, shift);
                    float without = FreeWidth(offsets, widths, 0f, shift);
                    CorridorLayout(offsets, widths, left, right, shift);
                    if (FreeWidth(offsets, widths, left, shift) < without - 0.01f) throw new Exception($"sidewalk: corridor narrower with room {left}/{right}, {n} lane(s)");
                    if (left + right > 3f && FreeWidth(offsets, widths, left, shift) < W - 0.01f) throw new Exception($"sidewalk: fire engine does not fit, {n} lane(s)");
                }
            foreach (var walk in new[] { 0f, 2.9f, 3f, 4f, 9f })
                if (SidewalkSpare(walk) < 0f || (SidewalkSpare(walk) > 0f && walk - SidewalkSpare(walk) < Footway - 0.01f)) throw new Exception($"sidewalk: no strip left for pedestrians at {walk} m");
            // Driving past listed cars: brakes in time, never jumps, and the exit is prepared earlier the more lanes to cross.
            if (ApproachSpeed(0f, 0f, 5f) != 0f || ApproachSpeed(-5f, 0f, 5f) != 0f) throw new Exception("raise speed: does not stop at an obstacle");
            float toStop = ApproachSpeed(40f, 0f, 5f);
            if (toStop * VanillaStep + toStop * toStop / 10f > 40.01f) throw new Exception("raise speed: cannot stop within 40 m");
            if (RaisedSpeed(10f, 3f, 22f) > 10f + 3f * VanillaStep + 0.01f || RaisedSpeed(10f, 3f, 4f) != 4f) throw new Exception("raise speed: limits ignored");
            if (ExitPrep(1, 14f) != ExitPrepDistance || ExitPrep(3, 22f) <= ExitPrepDistance) throw new Exception("exit: prepared too late");
            foreach (float v in new[] { 0f, 8f, 14f, RollFormed })
                for (int lanes = 1; lanes <= 3; lanes++)
                    if (LateExit(lanes, v) >= ExitPrep(lanes, v) || LateExit(lanes, v) < lanes * 1.75f * v + 30f) throw new Exception($"exit: cuts into the queue too early or too late, {lanes} lane(s), {v} m/s");
            if (MapLanes(new[] { false, false, true }, 2) is not { } m || m[0] || !m[1]) throw new Exception("exit: wrong side after a lane ended");
            // Beside the queue: full speed when it gets over in time, slower the more is missing, never faster than it can brake.
            if (SideSpeed(0f, 5f, 14f, 5f) != float.MaxValue || SideSpeed(1f, 30f, 14f, 5f) != float.MaxValue) throw new Exception("side: slows down without need");
            if (SideSpeed(0.2f, 1f, 14f, 5f) != 5f || SideSpeed(2f, 0f, 8f, 5f) != 1.2f) throw new Exception("side: wrong speed beside a car");
            if (SideSpeed(2f, 15f, 14f, 5f) >= 14f) throw new Exception("side: drives into a car it is not clear of");
            // Bus in the kerb lane (0), next lane at -3: pass there; bus in the next lane: stay; both blocked: normal line.
            if (ClearLine(-1.5f, new List<float> { 0f }, 2.9f, -3.75f, 0.75f) != -2.9f) throw new Exception("bus: not passed on the next lane");
            if (ClearLine(-1.5f, new List<float> { -6f }, 2.9f, -6.75f, 0.75f) != -1.5f) throw new Exception("bus: line moved without need");
            if (ClearLine(-1.5f, new List<float> { 0f, -3f }, 2.9f, -3.75f, 0.75f) != -1.5f) throw new Exception("bus: line through a blocked road");
            // Truck at our kerb, oncoming lane empty: far enough into it. Vehicles on both sides: the middle. Nobody: unchanged.
            var beside = new List<(float at, float need)> { (0.8f, 2.6f) };
            if (math.abs(BestLine(-1.5f, beside, -3.5f, 0.5f) + 1.8f) > 0.11f) throw new Exception("line: scrapes the truck beside a free lane");
            beside.Add((-4f, 2.6f));
            if (math.abs(BestLine(-1f, beside, -3.5f, 0.5f) + 1.6f) > 0.11f) throw new Exception("line: not in the middle of a narrow gap");
            if (BestLine(-1.5f, new List<(float, float)>(), -3.5f, 0.5f) != -1.5f) throw new Exception("line: moved without need");
            var walk1 = new Cw { Lanes = new Entity[1], Shift = new[] { 2f }, RampShift = new[] { 1f }, NoWalk = new[] { new List<WalkBlock> { new WalkBlock { From = 0.4f, To = 0.6f, On = true } } } };
            if (walk1.CarShift(0, 0.5f) != 1f || walk1.CarShift(0, 0.2f) != 2f) throw new Exception("sidewalk: shelter blocks the wrong stretch");
            // Steering point of a wide vehicle: beside the lane on the asked side, never behind the vehicle.
            var straight = new Bezier4x3(new float3(0f, 0f, 0f), new float3(0f, 0f, 20f), new float3(0f, 0f, 40f), new float3(0f, 0f, 60f));
            var wide = WideTarget(straight, new float3(0f, 0f, 10f), new float3(-2f, 0f, 8f), 1f, -3f, 1.5f);
            if (math.distance(wide, new float3(-2.5f, 0f, 10f)) > 0.1f) throw new Exception("wide: steers to the wrong point");
            if (WideTarget(straight, new float3(0f, 0f, 10f), new float3(-2f, 0f, 10f), 1f, -3f, 1.5f).z < 11.4f) throw new Exception("wide: point beside the vehicle");
            if (math.distance(WideTarget(straight, new float3(0f, 0f, 10f), new float3(0f, 0f, 14f), -1f, 2f, 1.5f), new float3(-1.4f, 0f, 10f)) > 0.1f) throw new Exception("wide: wrong side against the curve");
            NearestSelfCheck();
            KeepClearSelfCheck();
            TramPassSelfCheck();
            foreach (float off in new[] { -4f, -1f, 2f, 4f })
            {
                float3 aim = WideTarget(straight, new float3(0f, 0f, 11f), new float3(0f, 0f, 10f), 1f, off, 1f);
                if (math.abs(aim.x) > 0.4f * (aim.z - 10f)) throw new Exception($"wide: turns across the road at {off} m");
            }
            SteerSelfCheck();
            TrackSelfCheck();
            BusSelfCheck();
            RingSelfCheck();
            ExitSelfCheck();
            FlowSelfCheck();
            ExitSpeedSelfCheck();
            MoveOnSelfCheck();
            GiveWaySelfCheck();
            LeftSelfCheck();
            LostSelfCheck();
            Log.Debug("corridor self-check ok");
        }

        private static void LostSelfCheck()
        {
            if (Lost(1f, 3.5f, 5f, false) || Lost(0.95f, 7f, 60f, false)) throw new Exception("steer: gives up a normal pull-out");
            if (Place(1.2f, 1f, 0.1f) != 1f || Place(0.7f, 0.6f, 0.1f) >= 0.6f || Place(0.3f, 0.6f, 0.1f) != 0.3f) throw new Exception("steer: put at the driveway before it is there");
            if (!Lost(1f, 66f, 40f, false) || !Lost(0f, 1f, 100f, false) || !Lost(-1f, 0f, 100f, false) || !Lost(1f, 5f, 0f, true)) throw new Exception("steer: works against vanilla turning it round");
        }

        private static void ExitSpeedSelfCheck()
        {
            if (TownSpeed(14f) <= 14f || TownSpeed(5f) != GapSpeedFormed || TownSpeed(40f) != TownFormedMax) throw new Exception("blue light: wrong speed past a queue");
            foreach (float v in new[] { 0f, 8f, 14f, RollForming, RollFormed })
                for (int lanes = 1; lanes <= 3; lanes++)
                    if (LateExit(lanes, v) >= ExitPrep(lanes, v) || LateExit(lanes, v) < lanes * 1.75f * v + 30f) throw new Exception($"blue light: exit missed at {v} m/s, {lanes} lane(s)");
        }

        /// <summary>
        /// Drives a vehicle 3 m over to the oncoming side and holds it there, one vanilla update at a time, on a straight and in
        /// a curve: it gets there, does not swing past its line, and its nose never turns sharply.
        /// </summary>
        private static void SteerSelfCheck()
        {
            const float Line = -3f;
            var straight = new Bezier4x3(new float3(0f, 0f, 0f), new float3(0f, 0f, 60f), new float3(0f, 0f, 120f), new float3(0f, 0f, 180f));
            var curve = new Bezier4x3(new float3(0f, 0f, 0f), new float3(0f, 0f, 55f), new float3(45f, 0f, 100f), new float3(100f, 0f, 100f)); // radius ~100 m
            foreach (var road in new[] { straight, curve })
                foreach (float speed in new[] { 3f, 8f, 14f })
                {
                    float step = speed * VanillaStep, line = 0f, lateral = 0f, turned = 0f;
                    float3 at = road.a; float2 nose = new float2(0f, 1f);
                    for (int i = 0; i * step < 110f; i++)
                    {
                        line = math.max(Line, line - LateralStep * 16f); // Ease
                        float3 aim = WideTarget(road, at, at, 1f, line, math.max(1f, step));
                        float2 to = math.normalize(aim.xz - at.xz);
                        turned = math.max(turned, math.degrees(math.acos(math.clamp(math.dot(to, nose), -1f, 1f))));
                        nose = to;
                        at.xz += to * step;
                        Nearest(road, at, out float t);
                        lateral = math.dot(at.xz - MathUtils.Position(road, t).xz, MathUtils.Right(math.normalize(MathUtils.Tangent(road, t).xz)));
                        if (lateral < Line - 0.25f) throw new Exception($"steer: swings past its line at {speed} m/s: {lateral:F2} m");
                    }
                    if (math.abs(lateral - Line) > 0.25f) throw new Exception($"steer: leans off its line at {speed} m/s: {lateral:F2} m");
                    if (turned > 11f) throw new Exception($"steer: nose turns {turned:F0} degrees at once at {speed} m/s");
                }
        }

        // ---- Cars stopped for an emergency vehicle ----

        private readonly Dictionary<Entity, (Entity ev, int frames)> m_Held = new Dictionary<Entity, (Entity, int)>();
        private readonly List<(float3 pos, float3 fwd)> m_GapEvs = new List<(float3, float3)>(); // vehicles in gap mode this frame

        // Car -> frame a vehicle last needed it to drive on (Pinched): no other emergency vehicle may stop it then.
        private readonly Dictionary<Entity, int> m_LetGo = new Dictionary<Entity, int>();

        private void Hold(Entity car, Entity ev)
        {
            if (KeepsExitClear(car, ev)) { m_Held.Remove(car); return; }
            // Held already: ReleaseHeld stops it again when it counts and lets go of one that turns around.
            if (m_Held.ContainsKey(car)) { m_Held[car] = (ev, 0); return; }
            if (Turning(car) || (m_LetGo.TryGetValue(car, out var at) && m_Frame - at <= HiddenFrames)) return;
            Freeze(car); m_Held[car] = (ev, 0);
        }

        /// <summary>
        /// After all vehicles: a held car still ahead of its vehicle that was not refreshed for a few frames (corridor ended)
        /// drives on; a passed one waits until the vehicle is HoldBehind metres ahead. Either way it keeps waiting while
        /// another vehicle in the gap comes up behind it (convoy), up to HoldMaxFrames.
        /// </summary>
        private void ReleaseHeld()
        {
            if (m_Held.Count == 0) return;
            var em = EntityManager;
            m_Keys.Clear();
            m_Keys.AddRange(m_Held.Keys);
            foreach (var car in m_Keys)
            {
                // Looked at every 4th frame; in between only stopped again right after vanilla planned it (every 16th):
                // a speed written on any other frame is never read.
                if (((car.Index + m_Frame) & 3) != 0) { if (MovesNow(car)) Freeze(car); continue; }
                var (ev, frames) = m_Held[car];
                bool gone = !em.Exists(car) || em.HasComponent<Deleted>(car) || !em.HasComponent<Transform>(car);
                bool release = gone || frames >= HoldMaxFrames || !em.Exists(ev) || !em.HasComponent<Transform>(ev);
                if (!release)
                {
                    float along = Along(ev, car);
                    // Ahead and not held again for a few frames (vehicles refresh every 4): the corridor ended.
                    release = along > 0f ? frames > HiddenFrames : -along > VehicleLength(ev) * 0.5f + HoldBehind;
                }
                // v2: arrived and parked, it never gets HoldBehind metres ahead.
                if (!release && UseV2 && em.HasComponent<Stopped>(ev)) release = true;
                if (release && !gone && frames < HoldMaxFrames && ConvoyComing(car)) release = false;
                if (!release && Turning(car)) release = true;
                if (release) { m_Held.Remove(car); m_ParkAside.Remove(car); }
                else { Freeze(car); m_Held[car] = (ev, frames + 4); }
            }
        }

        /// <summary>A vehicle in gap mode up to ConvoyLookback metres behind the car, roughly in line with it.</summary>
        private bool ConvoyComing(Entity car)
        {
            if (m_GapEvs.Count == 0) return false;
            float3 p = EntityManager.GetComponentData<Transform>(car).m_Position;
            foreach (var (pos, fwd) in m_GapEvs)
            {
                float3 d = p - pos;
                float along = math.dot(d, fwd);
                if (along > 0f && along < ConvoyLookback && math.lengthsq((d - fwd * along).xz) < 144f) return true;
            }
            return false;
        }

        /// <summary>
        /// No corridor next to the own station, the target hospital or a police/fire station: emergency vehicles queue
        /// there behind each other and frozen cars would only jam the surroundings.
        /// </summary>
        private bool NearOwnBuilding(Entity e)
        {
            var em = EntityManager;
            float3 pos = em.GetComponentData<Transform>(e).m_Position;
            for (int i = 0; i < 2; i++)
            {
                var building = i == 0 ? (em.HasComponent<Owner>(e) ? em.GetComponentData<Owner>(e).m_Owner : Entity.Null)
                    : (em.HasComponent<Target>(e) ? em.GetComponentData<Target>(e).m_Target : Entity.Null);
                if (building == Entity.Null || !em.HasComponent<Game.Buildings.Building>(building) || !em.HasComponent<Transform>(building)) continue;
                if (!em.HasComponent<Game.Buildings.Hospital>(building) && !em.HasComponent<Game.Buildings.PoliceStation>(building) && !em.HasComponent<Game.Buildings.FireStation>(building)) continue;
                if (math.distance(em.GetComponentData<Transform>(building).m_Position.xz, pos.xz) < CorridorBuildingDistance) return true;
            }
            return false;
        }

        /// <summary>Lane of a road with highway rules (motorway, highway ramps, also its nodes).</summary>
        private bool IsHighway(Entity lane) =>
            EntityManager.HasComponent<Owner>(lane) && IsHighwayRoad(EntityManager.GetComponentData<Owner>(lane).m_Owner);

        /// <summary>Road segment or node of a road prefab with highway rules.</summary>
        private bool IsHighwayRoad(Entity road)
        {
            var em = EntityManager;
            if (!em.HasComponent<Game.Prefabs.PrefabRef>(road)) return false;
            var prefab = em.GetComponentData<Game.Prefabs.PrefabRef>(road).m_Prefab;
            return em.HasComponent<Game.Prefabs.RoadData>(prefab)
                && (em.GetComponentData<Game.Prefabs.RoadData>(prefab).m_Flags & Game.Prefabs.RoadFlags.UseHighwayRules) != 0;
        }

        // ---- Cars leaving a corridor ----

        /// <summary>
        /// Cars no open corridor placed for a full vanilla cycle return to their lane gently (vanilla would snap their
        /// lane position back to [-0.5, 0.5]); each is looked at once per 16 frames, like vanilla moves it. A standing
        /// one keeps its spot until it drives off, a moving one eases back; on a junction lane (between two segments)
        /// or while hidden for a passing vehicle the value is kept. Once within vanilla's own range vanilla takes over.
        /// </summary>
        private void SteerBack()
        {
            if (m_ShiftedAt.Count == 0) return;
            var em = EntityManager;
            m_Keys.Clear();
            foreach (var kv in m_ShiftedAt)
                if (m_Frame - kv.Value > 20 && ((kv.Key.Index + m_Frame) & 15) == 0) m_Keys.Add(kv.Key);
            foreach (var car in m_Keys)
            {
                m_Settled.Remove(car);
                m_Sliding.Remove(car);
                (float value, int frame) x = default;
                bool done = !em.Exists(car) || !IsCivilian(car) || !m_Eased.TryGetValue(car, out x) || math.abs(x.value) <= 0.5f;
                var cl = done ? default : em.GetComponentData<CarCurrentLane>(car);
                if (done || cl.m_ChangeLane != Entity.Null) { m_ShiftedAt.Remove(car); continue; }
                m_Visited++;
                if (Speed(car) < 0.5f || !em.HasComponent<EdgeLane>(cl.m_Lane) || m_Hidden.ContainsKey(car)) { cl.m_LanePosition = x.value; m_Eased[car] = (x.value, m_Frame); }
                else cl.m_LanePosition = Ease(car, cl.m_LanePosition, 0f, LateralStep * 16f / math.max(0.1f, LaneWidth(cl.m_Lane) - VehicleWidth(car)));
                // Its point on the lane stays ahead of it, else vanilla brakes and reverses to get there.
                if (UseV2 && Speed(car) >= 0.5f && m_LkTransform.TryGetComponent(car, out var tr) && LateralFrom(cl.m_Lane, car, out float off))
                {
                    Nearest(m_LkCurve[cl.m_Lane].m_Bezier, tr.m_Position, out float t);
                    KeepProgress(car, ref cl, t, off * m_Side, 0f);
                }
                em.SetComponentData(car, cl);
            }
        }

        // Built once per vehicle and frame: left lane / bus lane check and corridor scan ask for it in the same one.
        private (Entity e, Entity lane, int frame) m_RouteOf;
        private readonly List<(Entity lane, float from, float to)> m_Route = new List<(Entity, float, float)>();
        private readonly HashSet<Entity> m_RouteNav = new HashSet<Entity>(), m_PassSeen = new HashSet<Entity>();
        private readonly List<Entity> m_PassLanes = new List<Entity>();

        /// <summary>Segment lanes along the route, from the vehicle's tail up to GapScan metres: (lane, from, to) curve positions.</summary>
        // Reused list: read it before the next call, never keep it.
        private List<(Entity lane, float from, float to)> RouteAhead(Entity e, CarCurrentLane lane)
        {
            var em = EntityManager;
            var result = m_Route;
            if (m_RouteOf == (e, lane.m_Lane, m_Frame)) return result;
            m_RouteOf = (e, lane.m_Lane, m_Frame);
            result.Clear();
            m_RouteNav.Clear();
            float budget = GapScan;
            // Up to the end of the leader (plus a bend's worth): its corridor goes on from there.
            if (m_State.TryGetValue(e, out var st) && st.Leader != Entity.Null) budget = math.clamp(Along(e, st.Leader) + VehicleLength(e) + VehicleLength(st.Leader) + 15f, 0f, GapScan);
            void Add(Entity l, float2 range)
            {
                if (budget <= 0f || !m_LkCurve.TryGetComponent(l, out var curve)) return;
                if (UseV2 && l != lane.m_Lane && IsRoundabout(l)) { budget = 0f; return; } // nothing opens or stops beyond the ring
                float length = math.max(1f, curve.m_Length);
                if (range.y < range.x) { budget -= length * (range.x - range.y); return; } // driven against the curve: no gap there
                if (m_LkEdgeLane.HasComponent(l)) result.Add((l, range.x, math.min(range.y, range.x + budget / length)));
                budget -= length * (range.y - range.x);
            }
            if (m_LkCurve.TryGetComponent(lane.m_Lane, out var own))
            {
                float back = VehicleLength(e) / math.max(1f, own.m_Length);
                bool fwd = lane.m_CurvePosition.z >= lane.m_CurvePosition.x;
                Add(lane.m_Lane, fwd ? new float2(math.max(0f, lane.m_CurvePosition.x - back), 1f) : new float2(lane.m_CurvePosition.x, 0f));
            }
            if (m_LkNav.TryGetBuffer(e, out var nav))
                foreach (var n in nav) { m_RouteNav.Add(n.m_Lane); if (n.m_Lane != lane.m_Lane) Add(n.m_Lane, n.m_CurvePosition); }
            if (em.HasBuffer<PathElement>(e) && em.HasComponent<PathOwner>(e))
            {
                var path = em.GetBuffer<PathElement>(e, true);
                for (int k = em.GetComponentData<PathOwner>(e).m_ElementIndex; k < path.Length && budget > 0f; k++)
                    if (!m_RouteNav.Contains(path[k].m_Target)) Add(path[k].m_Target, path[k].m_TargetDelta);
            }
            return result;
        }

        // ---- Passing through: the vehicle stays on its real lane, cars on its way stop and are hidden from it ----

        /// <summary>
        /// Civilian cars on the lanes vanilla checks for this vehicle (current, change and navigation lanes), from level
        /// with it to <paramref name="ahead"/> metres in front, stop and leave those lane lists, so it does not brake for
        /// them. Once passed they are left alone; vanilla lists them again and ReleaseHeld lets them drive on.
        /// </summary>
        private void PassThrough(Entity e, CarCurrentLane lane, float ahead)
        {
            var em = EntityManager;
            float from = -(VehicleLength(e) * 0.5f + 4f); // a car beside the vehicle is not passed yet
            if (m_NoHide && m_State.TryGetValue(e, out var st) && !KeepListed(st)) ahead = math.min(ahead, ForceReach);
            var lanes = m_PassLanes;
            lanes.Clear(); lanes.Add(lane.m_Lane); lanes.Add(lane.m_ChangeLane);
            m_PassSeen.Clear(); // junction lanes overlap each other: every lane once
            if (em.HasBuffer<CarNavigationLane>(e))
            {
                var nav = em.GetBuffer<CarNavigationLane>(e, true);
                for (int k = 0; k < nav.Length && k < 8; k++) lanes.Add(nav[k].m_Lane);
            }
            foreach (var l in lanes)
            {
                if (m_PassSeen.Add(l)) ClearLane(e, l, from, ahead, letClear: true);
                // Junction lanes: vanilla also waits for cars on lanes crossing or merging into this one.
                if (l == Entity.Null || !em.HasBuffer<LaneOverlap>(l)) continue;
                using var overlaps = em.GetBuffer<LaneOverlap>(l, true).ToNativeArray(Allocator.Temp);
                foreach (var ov in overlaps) if (m_PassSeen.Add(ov.m_Other)) ClearLane(e, ov.m_Other, from, ahead, letClear: true);
            }
        }

        /// <summary>
        /// Cars on <paramref name="l"/> between <paramref name="from"/> and <paramref name="to"/> metres along the
        /// vehicle leave the lane lists. A civilian (any car without lights, also ambulances on a normal transport)
        /// stops too; an emergency vehicle is passed only while it stands (on scene, or stuck itself).
        /// </summary>
        private void ClearLane(Entity e, Entity l, float from, float to, bool letClear = false)
        {
            var em = EntityManager;
            if (l == Entity.Null || !m_LkObjects.TryGetBuffer(l, out var buffer) || buffer.Length == 0) return;
            using var objects = buffer.ToNativeArray(Allocator.Temp); // RemoveFromLanes edits the buffer
            m_State.TryGetValue(e, out var own);
            bool listed = KeepListed(own);
            foreach (var o in objects)
            {
                var car = Tractor(o.m_LaneObject);
                if (car == e || !m_LkCar.HasComponent(car) || !m_LkCurrent.HasComponent(car) || m_LkDeleted.HasComponent(car)) continue;
                bool civilian = IsCivilian(car);
                if (!civilian && (Speed(car) > 0.5f || (own != null && InConvoy(e, own, car)))) continue; // a moving emergency vehicle: follow it
                if (letClear && own != null && Clearing(own, car)) { m_Held.Remove(car); continue; } // leaves the junction first
                if (Pinched(e, car)) continue; // drives on until it is past the bus, we follow
                float along = Along(e, car);
                if (along < from || along > to) continue;
                if (civilian && m_Roll && listed) { if (along > 0f) SlowBeside(car); }
                else if (civilian) Hold(car, e);
                if (listed) continue; // the vehicle uses IgnoreBlocker
                RemoveFromLanes(car);
                // Also where vanilla listed it: an entry on another lane than the car's own still blocks.
                NetUtils.RemoveLaneObject(em.GetBuffer<LaneObject>(l), o.m_LaneObject);
            }
        }

        /// <summary>Lane change onto <paramref name="target"/>, the stretch next to the vehicle there cleared first.</summary>
        /// <returns>False (v2 on highways only): still waiting for a slot, keep driving the line.</returns>
        private bool StepTo(Entity e, EvState st, ref CarCurrentLane lane, Entity target, string why)
        {
            if (m_Roll && EntityManager.HasBuffer<LaneObject>(target))
            {
                float behind = VehicleLength(e) + 3f;
                bool free = IsFreeWindow(target, lane.m_CurvePosition.x, e, -behind, 12f);
                if (!free && ++st.StepWait < (st.ExitQueued ? QueueWaitFrames : StepWaitFrames))
                {
                    // The cars beside and behind us there hang back a little; the slot opens while we roll on.
                    foreach (var o in EntityManager.GetBuffer<LaneObject>(target, true))
                    {
                        var car = Tractor(o.m_LaneObject);
                        if (IsCivilian(car) && Along(e, car) is float along && along > -(behind + 15f) && along < 5f) CapSpeed(car, math.max(2f, Speed(e) - 4f));
                    }
                    return false;
                }
                st.StepWait = 0;
                st.ForceStep = !free; // none opened: the cars there stop and are unlisted, as in v1 (PassThrough keeps them so)
                ClearLane(e, target, -behind, 15f);
            }
            else ClearLane(e, target, -(VehicleLength(e) + 3f), 15f);
            StartChange(e, st, ref lane, target, why);
            return true;
        }

        private const int StepWaitFrames = 120; // ~2 s
        private const int QueueWaitFrames = 15; // into a queue at the last moment: nobody there can open a slot
    }
}
