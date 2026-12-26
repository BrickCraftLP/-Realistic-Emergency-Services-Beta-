using Colossal.Entities;
using Colossal.Mathematics;
using Game;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Rendering;
using Game.UI.InGame;
using Game.Vehicles;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

namespace RealisticEMS
{
    /// <summary>
    /// Rettungsgasse v2, the better v1. Switched live from the Debug tab (UseV2,
    /// session only). Differences to v1:
    ///  - Jams open a highway carriageway only within JamRadius of an emergency vehicle (ScanJams).
    ///  - Highways with 2+ lanes: traffic keeps rolling and flowing traffic makes room too, the vehicle drives past at up to
    ///    ~140 km/h (Highway.cs, RaiseSpeed) and prepares for its exit across segments (ExitAhead).
    ///  - Town: same driving as v1, but where a fire engine would not fit cars also use a wide paved sidewalk (SidewalkRoom).
    ///  - Two or more lanes and thin traffic: the vehicle drives left, the cars change to the right lanes (LeftLane.cs).
    ///  - Buses pass queues on dedicated tram tracks (BusTrack.cs).
    ///  - On highways cars stay in the lane lists unless the vehicle is stuck behind them (KeepListed): the vehicle drives its line with IgnoreBlocker + RaiseSpeed; on one-lane ramps cars in its window
    ///    stop (m_NoHide in ClearLane / ForceThrough).
    ///  - Every open highway carriageway fades its layout in and out over ShiftFrames (Cw.Progress, smoothstep), and
    ///    one Burst job writes every car's lane position from it: no per-car dictionaries, no 16-frame turns.
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        public static bool UseV2 { get => Mod.Setting.CorridorV2; set { Mod.Setting.CorridorV2 = value; Mod.Setting.ApplyAndSave(); } }
        public static bool DebugOverlay;     // Debug tab: draw the selected vehicle's corridor
        public static string StatsText = ""; // Debug tab: live numbers, ~1/s

        private const int ShiftFrames = 150;      // ~2.5 s: a carriageway's layout fades in / out over this
        private const float JamRadius = 600f;     // v2: highway jams open only this close to an emergency vehicle
        private bool m_NoHide;                    // v2 on a highway: ClearLane slows or stops cars but does not unlist them (KeepListed)
        private const float ForceReach = 30f;     // stuck there: only cars this close are stopped and unlisted

        /// <summary>
        /// Cars stay in the lane lists while the vehicle gets past them. Not once it stood behind one (Forced) or no slot
        /// opened for its lane change in a jam (ForceStep): vanilla never finishes a change onto a lane with cars beside it.
        /// </summary>
        private bool KeepListed(EvState st) => m_NoHide && !(st != null && (st.ForceStep || st.Forced.Count > 0));
        private bool m_WasV2;
        private readonly System.Collections.Generic.List<float2> m_EvPos = new System.Collections.Generic.List<float2>(); // emergency vehicles, this frame
        private int m_EvPosFrame = -1;

        private const float CrawlSpeed = 1.5f;    // m/s: below this cars glide sideways instead of steering

        /// <summary>
        /// Metres a car may be told to steer sideways at once. Vanilla steers to a point 1-2 m ahead of a crawling car, so the
        /// whole shift at once turned it across the road.
        /// </summary>
        private static float SteerReach(float speed) => 0.15f + 0.25f * speed;

        private struct LaneShift
        {
            public float Shift, RampShift, Width, Length, Factor, ToEdge, RampToEdge; // ToEdge: side (-1, 1) a narrower car goes further to, or 0
            public bool RampStart, RampEnd;
        }

        /// <summary>One pass over the lane lists of every open highway carriageway: driving cars get their target, standing ones off it are returned for the glide.</summary>
        [BurstCompile]
        private struct ShiftJob : IJob
        {
            [ReadOnly] public NativeList<Entity> Lanes;
            [ReadOnly] public NativeParallelHashMap<Entity, LaneShift> Info;
            [ReadOnly] public BufferLookup<LaneObject> Objects;
            [ReadOnly] public ComponentLookup<Car> Cars;
            [ReadOnly] public ComponentLookup<Moving> Moving;
            public ComponentLookup<Transform> Transforms;
            public BufferLookup<TransformFrame> Frames;
            [ReadOnly] public BufferLookup<LayoutElement> Layouts;
            [ReadOnly] public ComponentLookup<Curve> Curves;
            [ReadOnly] public ComponentLookup<Game.Prefabs.PrefabRef> Prefabs;
            [ReadOnly] public ComponentLookup<Game.Prefabs.ObjectGeometryData> Geometry;
            [ReadOnly] public ComponentLookup<PublicTransport> Buses;
            [ReadOnly] public ComponentLookup<Deleted> Deleted;
            public ComponentLookup<CarCurrentLane> Current;
            public float Side;
            public int Frame;
            public NativeList<Entity> Touched; // each car once per 16 frames, for SteerBack once it leaves
            public NativeReference<int> Count, Glided; // Glided: cars moved sideways directly

            public void Execute()
            {
                int count = 0, glided = 0;
                for (int i = 0; i < Lanes.Length; i++)
                {
                    var lane = Lanes[i];
                    if (!Objects.HasBuffer(lane) || !Info.TryGetValue(lane, out var s) || !Curves.HasComponent(lane)) continue;
                    var bez = Curves[lane].m_Bezier;
                    var objects = Objects[lane];
                    for (int j = 0; j < objects.Length; j++)
                    {
                        var car = objects[j].m_LaneObject; // trailers have no Car: they follow their tractor
                        if (!Cars.HasComponent(car) || !Current.HasComponent(car) || Deleted.HasComponent(car) || Buses.HasComponent(car)) continue;
                        if ((Cars[car].m_Flags & CarFlags.Emergency) != 0) continue;
                        var cl = Current[car];
                        if (cl.m_Lane != lane || cl.m_ChangeLane != Entity.Null) continue;
                        float pos = cl.m_CurvePosition.x;
                        bool ramp = (s.RampStart && s.Length * pos < RampClear) || (s.RampEnd && s.Length * (1f - pos) < RampClear);
                        float vw = 2f;
                        if (Prefabs.HasComponent(car) && Geometry.HasComponent(Prefabs[car].m_Prefab)) { var b = Geometry[Prefabs[car].m_Prefab].m_Bounds; vw = b.max.x - b.min.x; }
                        float metres = s.Factor * (ramp ? s.RampShift + s.RampToEdge * ToEdge(vw) : s.Shift + s.ToEdge * ToEdge(vw));
                        float room = math.max(0.1f, s.Width - vw);
                        float dir = cl.m_CurvePosition.z >= cl.m_CurvePosition.x ? 1f : -1f;
                        count++;
                        if (((car.Index + (Frame >> 1)) & 7) == 0) Touched.Add(car);
                        if (!Transforms.HasComponent(car)) continue;
                        float speed = Moving.HasComponent(car) ? math.length(Moving[car].m_Velocity) : 0f;
                        var tr = Transforms[car];
                        MathUtils.Distance(bez, tr.m_Position, out float t);
                        float2 tangent = math.normalizesafe(MathUtils.Tangent(bez, t).xz);
                        float sign = math.dot(math.forward(tr.m_Rotation).xz, tangent) >= 0f ? 1f : -1f;
                        float lateral = math.dot(tr.m_Position.xz - MathUtils.Position(bez, t).xz, MathUtils.Right(tangent) * sign) * Side;
                        cl.m_LanePosition = (lateral + math.clamp(metres - lateral, -SteerReach(speed), SteerReach(speed))) * Side * dir / room;
                        Current[car] = cl;
                        // Standing or crawling: it cannot steer there, so it glides (transform, its interpolation frames, its trailers).
                        if (speed >= CrawlSpeed || math.abs(lateral - metres) <= 0.05f) continue;
                        // ponytail: stateless step (no 0.5 s run-up like SetLateral); the fading target starts it gently anyway.
                        float step = math.clamp((metres - lateral) * 0.05f, -0.03f, 0.03f);
                        float2 r = MathUtils.Right(tangent) * sign * (step * Side);
                        var move = new float3(r.x, 0f, r.y);
                        glided++;
                        Move(car, move);
                        if (!Layouts.HasBuffer(car)) continue;
                        var layout = Layouts[car];
                        for (int l = 0; l < layout.Length; l++) if (layout[l].m_Vehicle != car) Move(layout[l].m_Vehicle, move);
                    }
                }
                Count.Value = count; Glided.Value = glided;
            }

            /// <summary>One vehicle sideways, with its TransformFrame history (moving objects are drawn from it, else it snaps).</summary>
            private void Move(Entity v, float3 move)
            {
                if (!Transforms.HasComponent(v)) return;
                var tr = Transforms[v];
                tr.m_Position += move;
                Transforms[v] = tr;
                if (!Frames.HasBuffer(v)) return;
                var frames = Frames[v];
                for (int i = 0; i < frames.Length; i++) { var f = frames[i]; f.m_Position += move; frames[i] = f; }
            }
        }

        private int m_V2Cars, m_ShiftRun;
        private bool m_ShiftGliding;

        /// <summary>v2: fade every open highway carriageway and run the shift job over them. v1 (ApplyCorridors) skips them.</summary>
        private void ApplyCorridorsV2()
        {
            if (!UseV2) { m_V2Cars = 0; return; }
            // Driving cars read their target every 16th frame only; every frame is just for cars gliding sideways.
            if (!m_ShiftGliding && (m_Frame & 1) != 0) return;
            m_V2Cars = 0;
            int frames = math.clamp(m_Frame - m_ShiftRun, 1, 2);
            m_ShiftRun = m_Frame;
            m_ShiftGliding = false;
            var em = EntityManager;
            var lanes = new NativeList<Entity>(64, Allocator.TempJob);
            var info = new NativeParallelHashMap<Entity, LaneShift>(64, Allocator.TempJob);
            float step = frames / (float)ShiftFrames;
            for (int i = m_ActiveCws.Count - 1; i >= 0; i--)
            {
                var cw = m_ActiveCws[i];
                if (!cw.Highway) continue;
                cw.Progress = math.saturate(cw.Progress + (cw.Active(m_Frame) ? step : -step));
                if (cw.Progress <= 0f && !cw.Active(m_Frame)) { m_ActiveCws.RemoveAt(i); continue; }
                float f = math.smoothstep(0f, 1f, cw.Progress);
                for (int k = 0; k < cw.Lanes.Length; k++)
                {
                    if (!info.TryAdd(cw.Lanes[k], new LaneShift { Shift = cw.Shift[k], RampShift = cw.RampShift[k], Width = cw.Width[k], Length = cw.Length, Factor = f, ToEdge = cw.Tight ? cw.Side(k) : 0f, RampToEdge = cw.RampTight ? cw.Side(k) : 0f, RampStart = cw.RampStart, RampEnd = cw.RampEnd })) continue;
                    lanes.Add(cw.Lanes[k]);
                }
                // Between two pieces of a one-lane ramp the cars stay aside too, else those stand in the middle of the vehicle's way.
                if (cw.Feeds != null)
                    foreach (var l in cw.Feeds)
                    {
                        bool ramp = cw.RampZone(0f), tight = ramp ? cw.RampTight : cw.Tight;
                        float shift = cw.CarShift(0, 0f), edge = tight ? cw.Side(0) : 0f, width = math.max(2.5f, LaneWidth(l));
                        if (info.TryAdd(l, new LaneShift { Shift = shift, RampShift = shift, Width = width, Length = cw.Length, Factor = f, ToEdge = edge, RampToEdge = edge })) lanes.Add(l);
                    }
            }
            var touched = new NativeList<Entity>(64, Allocator.TempJob);
            var count = new NativeReference<int>(Allocator.TempJob);
            var glided = new NativeReference<int>(Allocator.TempJob);
            try
            {
                if (lanes.Length == 0) return;
                em.CompleteDependencyBeforeRW<CarCurrentLane>();
                em.CompleteDependencyBeforeRW<Transform>();
                em.CompleteDependencyBeforeRW<TransformFrame>();
                em.CompleteDependencyBeforeRO<Moving>();
                em.CompleteDependencyBeforeRO<LaneObject>();
                new ShiftJob
                {
                    Lanes = lanes, Info = info,
                    Objects = GetBufferLookup<LaneObject>(true), Cars = GetComponentLookup<Car>(true), Moving = GetComponentLookup<Moving>(true),
                    Transforms = GetComponentLookup<Transform>(false), Frames = GetBufferLookup<TransformFrame>(false), Layouts = GetBufferLookup<LayoutElement>(true), Curves = GetComponentLookup<Curve>(true),
                    Prefabs = GetComponentLookup<Game.Prefabs.PrefabRef>(true), Geometry = GetComponentLookup<Game.Prefabs.ObjectGeometryData>(true),
                    Buses = GetComponentLookup<PublicTransport>(true), Deleted = GetComponentLookup<Deleted>(true),
                    Current = GetComponentLookup<CarCurrentLane>(false),
                    Side = m_Side, Frame = m_Frame, Touched = touched, Count = count, Glided = glided,
                }.Run();
                m_V2Cars = count.Value;
                m_ShiftGliding = glided.Value > 0;
                foreach (var car in touched)
                {
                    m_ShiftedAt[car] = m_Frame;
                    m_Eased[car] = (em.GetComponentData<CarCurrentLane>(car).m_LanePosition, m_Frame);
                }
            }
            finally { lanes.Dispose(); info.Dispose(); touched.Dispose(); count.Dispose(); glided.Dispose(); }
        }

        private const float ProgressMetres = 8f; // less than this in StuckFrames during a manoeuvre: stuck
        private const int StuckFrames = 720;     // ~12 s, longer than the wait for an empty oncoming lane
        private const int VanillaFrames = 1200;  // ~20 s without any help afterwards

        /// <summary>
        /// A vehicle that gets nowhere in one of our manoeuvres is given back to vanilla for a while: everything we changed about
        /// it and the cars held for it is undone, it goes back to its lane and looks for its way anew. True: hands off this frame.
        /// </summary>
        private bool BackToVanilla(Entity e, EvState st, ref CarCurrentLane lane, float speed)
        {
            var em = EntityManager;
            float3 at = m_LkTransform[e].m_Position;
            if (m_Frame < st.VanillaUntil)
            {
                // Beside its lane vanilla cannot find its place on it (KeepProgress): in again first, that is all we still do.
                if (lane.m_ChangeLane == Entity.Null && (em.HasComponent<EdgeLane>(lane.m_Lane) || IsRoundabout(lane.m_Lane)) && LateralFrom(lane.m_Lane, e, out float off) && math.abs(off) > 0.5f)
                    SetLateral(e, ref lane, 0f, slide: speed < 1.5f);
                st.ProgressAt = at; st.ProgressFrame = m_Frame;
                return true;
            }
            bool ours = st.InGap || st.Changing || st.InSqueeze || st.Oncoming != null || st.Track != null || st.Tram != null || st.Exit != null && st.Exit.Out;
            if (!ours || st.ProgressFrame == 0 || math.distance(at, st.ProgressAt) > ProgressMetres) { st.ProgressAt = at; st.ProgressFrame = m_Frame; return false; }
            if (m_Frame - st.ProgressFrame < StuckFrames || speed > 2f) return false; // just got going again: not stuck any more

            m_LkNavigation.TryGetComponent(e, out var nav);
            LateralFrom(lane.m_Lane, e, out float side);
            em.TryGetComponent(e, out Game.Pathfind.PathOwner path);
            Log.Info($"vehicle={e.Index} stuck in {(st.Tram != null ? "tram pass" : st.Track != null ? "tram track" : st.Oncoming != null ? "oncoming overtake" : st.InSqueeze ? "squeeze" : "corridor")}, back to vanilla: " +
                $"lane={lane.m_Lane.Index} pos={lane.m_CurvePosition.x:F2} changing={st.Changing} change={lane.m_ChangeProgress:F2} highway={m_NoHide} roundabout={st.Roundabout} exit_queue={st.ExitQueued} blocker={em.GetComponentData<Blocker>(e).m_Blocker.Index} type={em.GetComponentData<Blocker>(e).m_Type} " +
                $"end={lane.m_CurvePosition.z:F2} speed={speed:F1} max={nav.m_MaxSpeed:F1} side={side:F1} target={math.distance(at, nav.m_TargetPosition):F1} convoy={st.ConvoyCar.Index} flags=[{lane.m_LaneFlags}] path=[{path.m_State}]");
            st.VanillaUntil = m_Frame + VanillaFrames;
            if (st.Changing && lane.m_ChangeLane != Entity.Null && lane.m_ChangeProgress < 0.5f)
            {
                VehicleOps.Unlist(em, lane.m_ChangeLane, e); // before the field goes: a stale entry crashes the game
                lane.m_ChangeLane = Entity.Null;
                lane.m_ChangeProgress = 0f;
            }
            st.Changing = st.ForceStep = st.InGap = st.Rolling = st.Over = st.Crosses = false;
            st.GapGrace = st.GapStill = st.StepWait = 0;
            st.LineLane = st.PinchCar = st.ConvoyCar = st.RouteLane = Entity.Null;
            st.Swap = null; st.Tram = null; st.Exit = null; st.MoveOn = default;
            st.Forced.Clear(); st.Near.Clear(); st.Buses.Clear(); st.Pull.Clear();
            ReleasePins(e, st, ref lane); EndSqueeze(st); EndOncoming(e, st); EndTrack(e, st);
            m_Keys.Clear();
            foreach (var kv in m_Held) if (kv.Value.ev == e) m_Keys.Add(kv.Key);
            foreach (var car in m_Keys) { m_Held.Remove(car); m_ParkAside.Remove(car); }
            // Far from its lane: vanilla looks for the nearest one and plans anew from there instead of driving back across country.
            if (math.abs(side) > 8f && lane.m_ChangeLane == Entity.Null) lane.m_LaneFlags |= Game.Vehicles.CarLaneFlags.Obsolete;
            else if (em.HasComponent<Game.Pathfind.PathOwner>(e))
            {
                var po = em.GetComponentData<Game.Pathfind.PathOwner>(e);
                po.m_State |= Game.Pathfind.PathFlags.Obsolete; // vanilla repaths from the current lane
                em.SetComponentData(e, po);
            }
            return true;
        }

        /// <summary>At the end of its path (OnSceneCareSystem asks the same way). While a new path is on its way it still counts: it cannot drive yet.</summary>
        private bool Arrived(Entity e, CarCurrentLane lane) =>
            VehicleUtils.PathEndReached(lane) || EntityManager.TryGetComponent(e, out Game.Pathfind.PathOwner path) && VehicleUtils.ParkingSpaceReached(lane, path);

        private const float TurnInDistance = 25f; // metres before a driveway from which the vehicle is back in its lane

        /// <summary>Leaves the road in the middle of this segment (driveway of a hospital or station), soon. Not while a new path is on its way: the lane is cut short then.</summary>
        private bool TurningIn(Entity e, CarCurrentLane lane)
        {
            float left = lane.m_CurvePosition.z - lane.m_CurvePosition.x;
            if (left < 0f || lane.m_CurvePosition.z > 0.99f || !m_LkEdgeLane.HasComponent(lane.m_Lane) || !m_LkCurve.TryGetComponent(lane.m_Lane, out var curve) || left * curve.m_Length > TurnInDistance) return false;
            return m_LkNav.TryGetBuffer(e, out var nav) && nav.Length > 0
                && EntityManager.TryGetComponent(e, out Game.Pathfind.PathOwner path) && (path.m_State & (Game.Pathfind.PathFlags.Pending | Game.Pathfind.PathFlags.Obsolete | Game.Pathfind.PathFlags.Updated)) == 0;
        }

        private const float EndReach = 5f;      // metres before the end of its path from which the vehicle is back in its lane
        private const int EndWaitFrames = 180;  // ~3 s standing there: it has arrived

        /// <summary>
        /// The path ends right here on the road, or the vehicle is already past that point. Vanilla counts it as arrived only within
        /// a metre of a point in its lane: beside the lane (corridor, tram track) it stood there for good. Past it: its place is the end.
        /// </summary>
        private bool AtPathEnd(Entity e, ref CarCurrentLane lane)
        {
            if ((lane.m_LaneFlags & (Game.Vehicles.CarLaneFlags.EndOfPath | Game.Vehicles.CarLaneFlags.ParkingSpace | Game.Vehicles.CarLaneFlags.Waypoint)) != Game.Vehicles.CarLaneFlags.EndOfPath
                || lane.m_ChangeLane != Entity.Null || !m_LkCarLane.HasComponent(lane.m_Lane) || !m_LkCurve.TryGetComponent(lane.m_Lane, out var curve) || !m_LkTransform.TryGetComponent(e, out var tr)
                || !EntityManager.TryGetComponent(e, out Game.Pathfind.PathOwner path) || (path.m_State & (Game.Pathfind.PathFlags.Pending | Game.Pathfind.PathFlags.Obsolete | Game.Pathfind.PathFlags.Updated)) != 0) return false;
            // In its own station's exit the drive only ended early (a stopped unit ahead): standing there it would block everyone behind it.
            if (OnSceneCareSystem.OnlyAtStation(EntityManager, e)) return false;
            // The flag may be left over from the trip before (AmbulanceStuckGuardSystem.DropLeftoverEnd): a road still to drive is no end.
            if (m_LkNav.TryGetBuffer(e, out var nav) && nav.Length > 0) return false;
            if (EntityManager.TryGetBuffer(e, true, out DynamicBuffer<Game.Pathfind.PathElement> rest))
                for (int i = math.max(0, path.m_ElementIndex); i < rest.Length; i++) if (m_LkCarLane.HasComponent(rest[i].m_Target)) return false;
            // Some drive their lane against its curve: there the end is at the smaller value.
            bool along = math.dot(math.forward(tr.m_Rotation).xz, MathUtils.Tangent(curve.m_Bezier, lane.m_CurvePosition.x).xz) >= 0f;
            float left = (lane.m_CurvePosition.z - lane.m_CurvePosition.x) * curve.m_Length * (along ? 1f : -1f);
            if (left > EndReach) return false;
            if (left < 0f) lane.m_CurvePosition.xy = lane.m_CurvePosition.z;
            return true;
        }

        /// <summary>Its path ends where it stands; vanilla then stops it as arrived.</summary>
        private void ArriveHere(Entity e, EvState st, ref CarCurrentLane lane)
        {
            Log.Info($"vehicle={e.Index} stands at the end of its path, counts as arrived now lane={lane.m_Lane.Index}");
            m_Sidewalk ??= World.GetOrCreateSystemManaged<SidewalkParkingSystem>();
            m_Sidewalk.EndPathHere(e);
            lane = EntityManager.GetComponentData<CarCurrentLane>(e); // the caller writes its copy back
            st.EndStill = 0;
        }

        /// <summary>A road that belongs to a building: the driveways of hospitals and stations. No corridor there, everyone just drives in and out.</summary>
        private bool OnGrounds(Entity lane) =>
            m_LkEdgeLane.HasComponent(lane) && m_LkOwner.TryGetComponent(lane, out var road) && m_LkOwner.TryGetComponent(road.m_Owner, out var owner)
            && (EntityManager.HasComponent<Game.Buildings.Building>(owner.m_Owner) || EntityManager.HasComponent<Game.Buildings.Extension>(owner.m_Owner));

        /// <summary>
        /// The vehicle is, or its line runs, over the edge of its own carriageway towards oncoming traffic. Only then that
        /// traffic has to stop or move aside. In a junction: as on the road before it.
        /// </summary>
        private bool OverCentre(Entity e, EvState st, CarCurrentLane lane, Cw cw)
        {
            if (st.Over || st.Oncoming != null) return true;
            int at = System.Array.IndexOf(cw.Lanes, lane.m_Lane);
            if (at < 0) return false;
            LateralFrom(lane.m_Lane, e, out float now);
            float line = st.LineLane == lane.m_Lane ? st.Line : cw.EvTarget(at, lane.m_CurvePosition.x);
            float edge = (cw.TwoWay ? 0f : cw.Ev[at] - cw.Ev[0]) - cw.Width[cw.TwoWay ? at : 0] * 0.5f;
            return math.min(now, line) - VehicleWidth(e) * 0.5f < edge - 0.1f;
        }

        /// <summary>The corridor is made for the widest fire engine this game has (mods and packs bring their own).</summary>
        private void MeasureFireEngines()
        {
            float widest = 0f;
            using var query = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Game.Prefabs.FireEngineData>(), ComponentType.ReadOnly<Game.Prefabs.CarData>(), ComponentType.ReadOnly<Game.Prefabs.ObjectGeometryData>());
            using var geometry = query.ToComponentDataArray<Game.Prefabs.ObjectGeometryData>(Allocator.Temp);
            foreach (var g in geometry) widest = math.max(widest, g.m_Bounds.max.x - g.m_Bounds.min.x);
            s_FireEngineWidth = math.clamp(widest, MinCorridorVehicle, MaxCorridorVehicle);
            m_Cw.Clear();
            LogTopSpeeds();
            Log.Info($"corridor sized for fire engines: widest={widest:F2} m used={s_FireEngineWidth:F2} m prefabs={geometry.Length}");
        }

        /// <summary>What the vehicles themselves can do: above that no speed limit of ours matters.</summary>
        private void LogTopSpeeds()
        {
            using var query = EntityManager.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Game.Prefabs.CarData>() },
                Any = new[] { ComponentType.ReadOnly<Game.Prefabs.AmbulanceData>(), ComponentType.ReadOnly<Game.Prefabs.PoliceCarData>(), ComponentType.ReadOnly<Game.Prefabs.FireEngineData>() },
            });
            using var prefabs = query.ToEntityArray(Allocator.Temp);
            var names = World.GetOrCreateSystemManaged<Game.Prefabs.PrefabSystem>();
            var text = new System.Text.StringBuilder();
            foreach (var p in prefabs)
            {
                var car = EntityManager.GetComponentData<Game.Prefabs.CarData>(p);
                text.Append($" {names.GetPrefabName(p)}={car.m_MaxSpeed * 3.6f:F0}km/h/{car.m_Acceleration:F1}m/s2");
            }
            Log.Info($"emergency vehicle top speeds:{text}");
        }

        /// <summary>Switched v1 &lt;-&gt; v2: v1's standing-car glide state would fight the job. Hidden cars come back on their own (RestoreHidden).</summary>
        private void CheckSwitch()
        {
            if (UseV2 == m_WasV2) return;
            m_WasV2 = UseV2;
            m_Sliding.Clear(); m_Settled.Clear();
            // Layouts differ (sidewalks): build them again. Vehicles reopen theirs within a few frames; cars already
            // shifted ease back until then (SteerBack).
            m_Cw.Clear(); m_ActiveCws.Clear();
            Log.Info($"corridor switched to {(UseV2 ? "v2" : "v1")}");
        }

        /// <summary>v2: an emergency vehicle within JamRadius of the edge (v1: always true).</summary>
        private bool NearEmergency(Entity edge)
        {
            if (!UseV2) return true;
            var em = EntityManager;
            return em.HasComponent<Curve>(edge) && EvWithin(MathUtils.Position(em.GetComponentData<Curve>(edge).m_Bezier, 0.5f).xz, JamRadius);
        }

        /// <summary>An emergency vehicle with lights on within <paramref name="radius"/> metres.</summary>
        private bool EvWithin(float2 at, float radius)
        {
            var em = EntityManager;
            if (m_EvPosFrame != m_Frame) // once per frame, not per edge
            {
                m_EvPosFrame = m_Frame;
                m_EvPos.Clear();
                foreach (var e in m_State.Keys) if (em.HasComponent<Transform>(e)) m_EvPos.Add(em.GetComponentData<Transform>(e).m_Position.xz);
            }
            foreach (var p in m_EvPos) if (math.distancesq(p, at) < radius * radius) return true;
            return false;
        }

        // ---- Debug numbers, ~once a second ----

        private double m_DbgMs;
        private int m_DbgFrames;

        private void DebugStats()
        {
            m_DbgMs += m_Watch.Elapsed.TotalMilliseconds;
            if (++m_DbgFrames < 60) return;
            int cws = 0;
            foreach (var cw in m_ActiveCws) if (cw.Highway) cws++;
            StatsText = $"{(UseV2 ? "v2" : "v1")}  {m_DbgMs / m_DbgFrames:F3} ms/frame  highway corridors {cws}/{m_ActiveCws.Count}  " +
                        $"cars {(UseV2 ? m_V2Cars : m_Visited)}  in gap {m_GapEvs.Count}  hidden {m_Hidden.Count}  held {m_Held.Count}";
            m_DbgMs = 0; m_DbgFrames = 0;
        }

        // ---- Overlay for the selected vehicle ----

        /// <summary>The corridor ahead of <paramref name="e"/>: each lane's car line (cyan), the vehicle's line (white), its window (dashed), car states.</summary>
        internal void DrawDebug(OverlayRenderSystem.Buffer buf, Entity e)
        {
            var em = EntityManager;
            RefreshLookups(); // called from another system
            if (!m_State.TryGetValue(e, out var st) || !em.HasComponent<CarCurrentLane>(e) || !em.HasComponent<Transform>(e)) return;
            var lane = em.GetComponentData<CarCurrentLane>(e);
            var cyan = new UnityEngine.Color(0.2f, 0.9f, 1f, 0.9f);
            var white = new UnityEngine.Color(1f, 1f, 1f, 0.95f);
            foreach (var (segment, _, _) in RouteAhead(e, lane))
            {
                var cw = GetCw(segment);
                if (cw == null) continue;
                bool open = cw.Active(m_Frame);
                float f = UseV2 && cw.Highway ? math.smoothstep(0f, 1f, cw.Progress) : 1f;
                for (int k = 0; k < cw.Lanes.Length; k++)
                {
                    if (!em.HasComponent<Curve>(cw.Lanes[k])) continue;
                    var bez = em.GetComponentData<Curve>(cw.Lanes[k]).m_Bezier;
                    var c = open ? cyan : new UnityEngine.Color(0.5f, 0.5f, 0.5f, 0.5f);
                    DrawOffset(buf, bez, k, cw, f, false, c);
                    if (cw.Lanes[k] == segment) DrawOffset(buf, bez, k, cw, 1f, true, white);
                    if (!em.HasBuffer<LaneObject>(cw.Lanes[k])) continue;
                    foreach (var o in em.GetBuffer<LaneObject>(cw.Lanes[k], true))
                    {
                        var car = o.m_LaneObject;
                        if (!em.HasComponent<Car>(car) || !em.HasComponent<Transform>(car) || car == e) continue;
                        var col = m_Hidden.ContainsKey(car) ? new UnityEngine.Color(0.7f, 0.3f, 1f, 1f)   // hidden (v1)
                            : m_Held.ContainsKey(car) ? new UnityEngine.Color(1f, 0.2f, 0.15f, 1f)          // held for the vehicle
                            : Speed(car) > 0.1f ? new UnityEngine.Color(1f, 0.85f, 0.1f, 1f)                // driving / shifting
                            : new UnityEngine.Color(0.2f, 0.9f, 0.3f, 1f);                                  // standing
                        buf.DrawCircle(col, col, 0f, 0, new float2(0f, 1f), em.GetComponentData<Transform>(car).m_Position, 1.6f);
                    }
                }
            }
            // Window: from Behind the tail to the reach DriveGap uses.
            var tr = em.GetComponentData<Transform>(e);
            float3 fwd = math.forward(tr.m_Rotation);
            float speed = Speed(e), reach = math.max(GapNear, speed * speed / (2f * Braking(e)) + 30f);
            var dash = st.InGap ? new UnityEngine.Color(1f, 0.3f, 0.2f, 0.9f) : new UnityEngine.Color(1f, 1f, 1f, 0.6f);
            buf.DrawDashedLine(dash, new Line3.Segment(tr.m_Position - fwd * (VehicleLength(e) + Behind), tr.m_Position + fwd * reach), 0.5f, 3f, 2f);
        }

        private void DrawOffset(OverlayRenderSystem.Buffer buf, Bezier4x3 bez, int k, Cw cw, float factor, bool ev, UnityEngine.Color c)
        {
            const int N = 12;
            float3 prev = default;
            for (int i = 0; i <= N; i++)
            {
                float t = i / (float)N;
                float metres = ev ? cw.EvTarget(k, t) : factor * cw.CarShift(k, t);
                float2 tan = math.normalizesafe(MathUtils.Tangent(bez, t).xz);
                float2 r = MathUtils.Right(tan) * metres * m_Side;
                float3 p = MathUtils.Position(bez, t) + new float3(r.x, 0.3f, r.y);
                if (i > 0) buf.DrawLine(c, c, 0f, 0, new Line3.Segment(prev, p), ev ? 0.35f : 0.25f, new float2(1f, 1f));
                prev = p;
            }
        }
    }

    /// <summary>Debug tab overlay: the selected emergency vehicle's corridor (EmergencyLaneSystem.DrawDebug).</summary>
    public partial class CorridorDebugOverlaySystem : GameSystemBase
    {
        private OverlayRenderSystem m_Overlay;
        private SelectedInfoUISystem m_Selected;
        private EmergencyLaneSystem m_Lanes;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Overlay = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            m_Selected = World.GetOrCreateSystemManaged<SelectedInfoUISystem>();
            m_Lanes = World.GetOrCreateSystemManaged<EmergencyLaneSystem>();
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (!EmergencyLaneSystem.DebugOverlay || !DispatchUISystem.DebugUnlocked) return;
            var sel = m_Selected.selectedEntity;
            if (sel == Entity.Null || !EntityManager.Exists(sel)) return;
            var buf = m_Overlay.GetBuffer(out var deps);
            deps.Complete();
            m_Lanes.DrawDebug(buf, sel);
            m_Overlay.AddBufferWriter(default);
        }
    }
}
