using Colossal.Mathematics;
using Game;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Pathfind;
using Game.Prefabs;
using Game.Routes;
using Game.Tools;
using Game.Vehicles;
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using CarLane = Game.Net.CarLane;
using CarLaneFlags = Game.Vehicles.CarLaneFlags;
using Edge = Game.Net.Edge;
using PublicTransport = Game.Vehicles.PublicTransport;
using SubLane = Game.Net.SubLane;
using TrackLane = Game.Net.TrackLane;

namespace RealisticEMS
{
    /// <summary>
    /// Passing a queue on the dedicated tram track beside the lane (a track with no car lane on it), only the one in our
    /// own direction. The vehicle stays logically in its car lane and only moves sideways, like the oncoming overtake.
    /// Trams behind it stop with their hazard lights on (TramYieldSystem). A tram ahead: with the car lane beside it free
    /// it stops too and the vehicle swerves around it, otherwise it drives on and the vehicle follows until it is gone.
    /// With a tram stop ahead on the segment the track is not used: platform, passengers and boarding trams are there.
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        private const int TrackRetryFrames = 30;      // ~0.5 s between two checks whether the track can be used
        private const float TramBehind = 80f;         // trams this close behind the vehicle on the track stop
        private const float TramLook = 30f;           // plus braking distance: a tram this close ahead decides the side
        private const float TrackReach = 110f;        // cars this far ahead in our lane wait while we pass
        private const float SwerveRoom = 16f;         // free car lane needed past the tram to get back onto the track

        private class TrackPass
        {
            public Entity Own, Track;
            public float Offset;                                           // track centre from our lane centre
            public readonly List<Entity> Feeders = new List<Entity>();     // track lanes leading onto Track: trams there stop too
            public readonly HashSet<Entity> Queue = new HashSet<Entity>(); // cars being passed
            public bool OnTrack, Swerve, Out, Failed;                      // Swerve: around a tram ahead; Out: was on the track once
            public float Target, Cap, Lateral;
            public int Frames, Still;
        }

        private EntityQuery m_TramStops;
        private readonly List<(float from, float to)> m_Spans = new List<(float, float)>();

        /// <summary>Returns true while the vehicle passes on the track (then nothing else is tried).</summary>
        private bool TramTrack(Entity e, EvState st, ref CarCurrentLane lane, float speed, Entity blocker)
        {
            if (!Mod.Setting.TramTrackOvertake) { EndTrack(e, st); return false; }
            if (st.Track == null)
            {
                if (m_Frame < st.TrackRetryFrame || lane.m_ChangeLane != Entity.Null) return false;
                st.TrackRetryFrame = m_Frame + TrackRetryFrames;
                if (!StartTrack(e, st, lane, speed)) return false;
            }
            if (TrackOvertake(e, st.Track, ref lane, speed, blocker)) return true;
            EndTrack(e, st);
            return false;
        }

        private void EndTrack(Entity e, EvState st)
        {
            if (st.Track == null) return;
            st.TrackRetryFrame = m_Frame + (st.Track.Failed ? RetryCooldown : TrackRetryFrames);
            Log.Debug($"vehicle={e.Index} tram track {(st.Track.Failed ? "given up" : "left")}");
            st.Track = null; // cars and trams are no longer refreshed and drive on
        }

        private bool StartTrack(Entity e, EvState st, CarCurrentLane lane, float speed)
        {
            var em = EntityManager;
            if (!em.HasComponent<EdgeLane>(lane.m_Lane) || lane.m_CurvePosition.z < lane.m_CurvePosition.x) return false;
            var cw = GetCw(lane.m_Lane); // cached per lane: on roads without such a track it ends here
            if (cw == null || cw.Track == Entity.Null || cw.Lanes[0] != lane.m_Lane || !em.Exists(cw.Track) || BusOnTrack(cw.Track)) return false;
            if (RemainingDistance(lane) < MergeBackDistance + 5f) return false;

            float brake = speed * speed / (2f * Braking(e));
            bool slow = false;
            foreach (var car in QueueAhead(e, lane))
            {
                float along = Along(e, car);
                if (along > GapEnter + brake) continue;
                if (!IsCivilian(car)) return false; // an emergency vehicle: follow it
                slow |= Speed(car) < GapSlow;
            }
            if (!slow || NearOwnBuilding(e)) return false;

            var p = new TrackPass { Own = lane.m_Lane, Track = cw.Track, Offset = cw.TrackOffset };
            FindFeeders(p);
            if (!TrackFree(e, p, brake)) return false;
            if (StopAhead(e, p.Track)) { Log.Trace($"vehicle={e.Index} tram stop ahead, not using track={p.Track.Index}"); return false; }
            st.Track = p;
            Log.Debug($"vehicle={e.Index} passing the queue on tram track={p.Track.Index}");
            return true;
        }

        private bool TrackOvertake(Entity e, TrackPass p, ref CarCurrentLane lane, float speed, Entity blocker)
        {
            var em = EntityManager;
            if (lane.m_Lane != p.Own || lane.m_ChangeLane != Entity.Null || !em.Exists(p.Track)) return false; // into the junction: done
            p.Still = speed < 0.3f ? p.Still + 1 : 0;
            if (++p.Frames > OncomingMaxFrames || p.Still > StillGiveUp) { p.Failed = true; return false; }

            // Every 4th frame, like the corridor: cars and trams stay held and hidden longer than that.
            if ((p.Frames & 3) == 1 && !ScanTrack(e, p, lane, speed)) return false;

            bool back = p.Target == 0f;
            // Standing: slide sideways. Once halfway out the queue is hidden and the vehicle pulls out diagonally.
            p.Lateral = SetLateral(e, ref lane, p.Target, slide: speed < 0.5f && (back || !p.OnTrack));
            float share = math.abs(p.Lateral) / math.abs(p.Offset);
            p.OnTrack = share >= (p.OnTrack ? 0.3f : 0.5f);
            p.Out |= p.OnTrack;
            if (back && p.Queue.Count == 0 && math.abs(p.Lateral) <= 0.3f) return false; // back in its own lane: done
            // Vanilla re-plans only every 16 frames: do not brake until then for a car that is already being passed.
            if (p.OnTrack && blocker != Entity.Null && p.Queue.Contains(blocker)) lane.m_LaneFlags |= CarLaneFlags.IgnoreBlocker;
            CapSpeed(e, p.Cap);
            return true;
        }

        /// <summary>Holds the queue and the trams and decides the side and speed. False: nothing to pass any more, or no way.</summary>
        private bool ScanTrack(Entity e, TrackPass p, CarCurrentLane lane, float speed)
        {
            var em = EntityManager;
            float myHalf = VehicleLength(e) * 0.5f, braking = Braking(e), brake = speed * speed / (2f * braking);

            foreach (var car in QueueAhead(e, lane))
                if (IsCivilian(car) && Along(e, car) < TrackReach) p.Queue.Add(car);
            p.Queue.RemoveWhere(car => !em.Exists(car) || !IsCivilian(car) || Along(e, car) < -(myHalf + VehicleLength(car) * 0.5f + 2f));
            if (p.Queue.Count == 0 && !p.Out) return false;
            m_Spans.Clear();
            float nextCar = float.MaxValue;
            foreach (var car in p.Queue)
            {
                Hold(car, e);
                if (p.OnTrack) RemoveFromLanes(car);
                float along = Along(e, car), half = VehicleLength(car) * 0.5f;
                m_Spans.Add((along - half, along + half));
                nextCar = math.min(nextCar, along - half);
            }

            float tramFrom = float.MaxValue, tramTo = float.MinValue;
            foreach (var o in em.GetBuffer<LaneObject>(p.Track, true))
            {
                if (!em.HasComponent<Train>(o.m_LaneObject)) continue;
                float along = Along(e, o.m_LaneObject), half = VehicleLength(o.m_LaneObject) * 0.5f;
                if (along + half < -(myHalf + 1f)) { if (along > -TramBehind) TramYieldSystem.Hold(em, o.m_LaneObject); continue; }
                if (along - half > myHalf + brake + TramLook + 50f) continue; // far ahead: another tram
                tramFrom = math.min(tramFrom, along - half);
                tramTo = math.max(tramTo, along + half);
            }
            foreach (var feeder in p.Feeders)
            {
                if (!em.HasBuffer<LaneObject>(feeder)) continue;
                foreach (var o in em.GetBuffer<LaneObject>(feeder, true))
                    if (em.HasComponent<Train>(o.m_LaneObject) && Along(e, o.m_LaneObject) is float a && a < -myHalf && a > -TramBehind) TramYieldSystem.Hold(em, o.m_LaneObject);
            }

            var side = PickSide(myHalf, brake, tramFrom, tramTo, m_Spans, p.Swerve);
            if (side != TrackSide.Track && !p.Out) return false; // still in the queue: wait there, the tram drives on
            if (p.Swerve != (side == TrackSide.Swerve)) { p.Swerve = !p.Swerve; Log.Debug($"vehicle={e.Index} {(p.Swerve ? "swerving around a tram" : "past the tram")}"); }
            if (p.Swerve)
                foreach (var o in em.GetBuffer<LaneObject>(p.Track, true))
                    if (em.HasComponent<Train>(o.m_LaneObject) && Along(e, o.m_LaneObject) is float a && a > -myHalf && a <= tramTo) TramYieldSystem.Hold(em, o.m_LaneObject);

            p.Target = side == TrackSide.Swerve || (p.Queue.Count == 0 && side == TrackSide.Track) ? 0f : p.Offset;
            p.Cap = GapSpeedFormed;
            if (side == TrackSide.Follow) p.Cap = math.min(p.Cap, StopWithin(tramFrom - myHalf - 4f, braking));
            if (!p.OnTrack && nextCar < float.MaxValue) p.Cap = math.min(p.Cap, StopWithin(nextCar - myHalf - 2f, braking)); // not out yet: never into the next car
            if (p.Target == 0f && !p.Swerve && p.Lateral != 0f) p.Cap = math.min(p.Cap, GapSlow);
            if (RemainingDistance(lane) < JunctionHoldDistance && NextNodeLane(e) is var node && node != Entity.Null) HoldJunction(e, node);
            return true;
        }

        private static float StopWithin(float metres, float braking) => metres <= 0f ? 0f : math.sqrt(1.4f * braking * metres);

        private enum TrackSide { Track, Swerve, Follow }

        /// <summary>
        /// Metres along our heading from our centre. No tram close ahead: track. Tram ahead and the car lane free from our
        /// tail to SwerveRoom past it: around it on the car lane (kept until past it). Else: follow the tram.
        /// </summary>
        private static TrackSide PickSide(float myHalf, float brake, float tramFrom, float tramTo, List<(float from, float to)> cars, bool swerving)
        {
            if (tramFrom > myHalf + brake + TramLook) return TrackSide.Track;
            if (swerving) return TrackSide.Swerve;
            foreach (var (from, to) in cars)
                if (to > -myHalf - 1f && from < tramTo + 2f * myHalf + SwerveRoom) return TrackSide.Follow;
            return TrackSide.Swerve;
        }

        private static void TrackSelfCheck()
        {
            void Expect(TrackSide want, float tramFrom, float tramTo, bool swerving, params (float, float)[] cars)
            {
                var got = PickSide(3f, 10f, tramFrom, tramTo, new List<(float, float)>(cars), swerving);
                if (got != want) throw new Exception($"tram track: tram {tramFrom}..{tramTo}, {cars.Length} cars: {got} instead of {want}");
            }
            Expect(TrackSide.Track, float.MaxValue, float.MinValue, false, (8f, 12f));
            Expect(TrackSide.Track, 60f, 90f, false, (8f, 12f));
            Expect(TrackSide.Follow, 20f, 50f, false, (30f, 34f));  // car beside the tram
            Expect(TrackSide.Follow, 20f, 50f, false, (60f, 64f));  // no room to get back onto the track
            Expect(TrackSide.Swerve, 20f, 50f, false, (80f, 84f));
            Expect(TrackSide.Swerve, 20f, 50f, false, (-9f, -5f));  // already passed
            Expect(TrackSide.Swerve, -20f, 10f, true, (25f, 29f));  // beside the tram: no turning back into it
        }

        // ---- What the track looks like ----

        /// <summary>
        /// The dedicated tram track right beside <paramref name="lane"/> on its centre-line side, in the same direction.
        /// Not one that trams use both ways, nor one in a car lane. Called once per carriageway (BuildCw).
        /// </summary>
        private (Entity track, float offset) TrackBeside(Entity lane)
        {
            var em = EntityManager;
            var owner = em.GetComponentData<Owner>(lane).m_Owner;
            if (!em.HasBuffer<SubLane>(owner)) return (Entity.Null, 0f);
            var bez = em.GetComponentData<Curve>(lane).m_Bezier;
            float3 here = MathUtils.Position(bez, 0.5f), dir = math.normalizesafe(MathUtils.Tangent(bez, 0.5f));
            float3 right = math.normalizesafe(math.cross(new float3(0f, 1f, 0f), dir)) * m_Side;
            var best = (track: Entity.Null, offset: -6.5f);
            var subLanes = em.GetBuffer<SubLane>(owner, true);
            foreach (var sl in subLanes)
            {
                var c = sl.m_SubLane;
                if (!em.HasComponent<TrackLane>(c) || em.HasComponent<CarLane>(c) || !em.HasComponent<EdgeLane>(c) || !em.HasBuffer<LaneObject>(c)) continue;
                if ((em.GetComponentData<TrackLane>(c).m_Flags & (TrackLaneFlags.Twoway | TrackLaneFlags.Station)) != 0) continue;
                var prefab = em.GetComponentData<PrefabRef>(c).m_Prefab;
                if (!em.HasComponent<TrackLaneData>(prefab) || (em.GetComponentData<TrackLaneData>(prefab).m_TrackTypes & TrackTypes.Tram) == 0) continue;
                // Closer than 2.6 m it would not clear the cars in our lane.
                if (Beside(c, out float dot) is float off && dot > 0.8f && off < -2.6f && off > best.offset) best = (c, off);
            }
            if (best.track == Entity.Null) return best;
            foreach (var sl in subLanes)
                if (em.HasComponent<CarLane>(sl.m_SubLane) && !em.HasComponent<MasterLane>(sl.m_SubLane) && math.abs(Beside(sl.m_SubLane, out _) - best.offset) < 1.8f)
                    return (Entity.Null, 0f); // cars drive on it
            return best;

            // Sideways distance (negative = centre-line side) and direction; far away when the lane does not exist here.
            float Beside(Entity c, out float dot)
            {
                dot = 0f;
                if (!em.HasComponent<Curve>(c)) return float.MinValue;
                var cb = em.GetComponentData<Curve>(c).m_Bezier;
                Nearest(cb, here, out float t);
                if (t <= 0f || t >= 1f) return float.MinValue;
                dot = math.dot(math.normalizesafe(MathUtils.Tangent(cb, t)), dir);
                return math.dot(MathUtils.Position(cb, t) - here, right);
            }
        }

        /// <summary>The junction tracks leading onto the track and the tracks of the segments before them.</summary>
        // ponytail: two steps back; a tram behind a segment shorter than its braking distance is seen late.
        private void FindFeeders(TrackPass p)
        {
            var em = EntityManager;
            var edge = em.GetComponentData<Owner>(p.Track).m_Owner;
            if (!em.HasComponent<Edge>(edge) || !em.HasComponent<Lane>(p.Track)) return;
            var start = em.GetComponentData<Lane>(p.Track).m_StartNode;
            var ends = em.GetComponentData<Edge>(edge);
            AddTracksInto(ends.m_Start, start, p.Feeders);
            AddTracksInto(ends.m_End, start, p.Feeders);
            for (int i = 0, n = p.Feeders.Count; i < n; i++)
            {
                var node = em.GetComponentData<Owner>(p.Feeders[i]).m_Owner;
                if (!em.HasBuffer<ConnectedEdge>(node)) continue;
                var from = em.GetComponentData<Lane>(p.Feeders[i]).m_StartNode;
                foreach (var ce in em.GetBuffer<ConnectedEdge>(node, true)) AddTracksInto(ce.m_Edge, from, p.Feeders);
            }
        }

        private void AddTracksInto(Entity owner, PathNode target, List<Entity> result)
        {
            var em = EntityManager;
            if (!em.HasBuffer<SubLane>(owner)) return;
            foreach (var sl in em.GetBuffer<SubLane>(owner, true))
                if (em.HasComponent<TrackLane>(sl.m_SubLane) && em.HasComponent<Lane>(sl.m_SubLane) && !result.Contains(sl.m_SubLane)
                    && em.GetComponentData<Lane>(sl.m_SubLane).m_EndNode.EqualsIgnoreCurvePos(target)) result.Add(sl.m_SubLane);
        }

        /// <summary>No tram beside us, close ahead, or so close behind that it could not stop in time and <paramref name="behind"/> metres before us.</summary>
        private bool TrackFree(Entity e, TrackPass p, float brake, float behind = 10f)
        {
            var em = EntityManager;
            float myHalf = VehicleLength(e) * 0.5f;
            if (!Free(p.Track)) return false;
            foreach (var feeder in p.Feeders) if (!Free(feeder)) return false;
            return true;

            bool Free(Entity track)
            {
                if (!em.HasBuffer<LaneObject>(track)) return true;
                foreach (var o in em.GetBuffer<LaneObject>(track, true))
                {
                    if (!em.HasComponent<Train>(o.m_LaneObject)) continue;
                    float along = Along(e, o.m_LaneObject), half = VehicleLength(o.m_LaneObject) * 0.5f, v = Speed(o.m_LaneObject);
                    if (along - half > myHalf + brake + TramLook) continue;
                    if (along + half < -(myHalf + v * v / (2f * TramYieldSystem.Braking(em, o.m_LaneObject)) + behind)) continue;
                    return false;
                }
                return true;
            }
        }

        /// <summary>A tram stop on the track from 20 m behind us (its platform) to the end of the segment.</summary>
        private bool StopAhead(Entity e, Entity track)
        {
            var curve = EntityManager.GetComponentData<Curve>(track);
            Nearest(curve.m_Bezier, EntityManager.GetComponentData<Game.Objects.Transform>(e).m_Position, out float t);
            float from = t - 20f / math.max(1f, curve.m_Length);
            using var stops = m_TramStops.ToComponentDataArray<RouteLane>(Allocator.Temp);
            foreach (var s in stops)
                if ((s.m_StartLane == track && s.m_StartCurvePos >= from) || (s.m_EndLane == track && s.m_EndCurvePos >= from)) return true;
            return false;
        }
    }

    /// <summary>
    /// Trams waiting for an emergency vehicle on their track: they brake to a stop with both indicators blinking.
    /// Runs right before TrainNavigationSystem, on its tick (every 16 frames). Vanilla starts from the tram's current
    /// speed and adds at most one step of acceleration, so a lowered current speed makes vanilla itself brake it.
    /// </summary>
    public partial class TramYieldSystem : GameSystemBase
    {
        private const float Step = 4f / 15f;    // seconds per vanilla train update
        private const TrainLaneFlags Hazard = TrainLaneFlags.TurnLeft | TrainLaneFlags.TurnRight; // trains have no warning light flag
        private static readonly Dictionary<Entity, int> s_Held = new Dictionary<Entity, int>();   // tram -> ticks left
        private static readonly List<Entity> s_Keys = new List<Entity>();

        public override int GetUpdateInterval(SystemUpdatePhase phase) => 16;
        public override int GetUpdateOffset(SystemUpdatePhase phase) => 3;

        /// <summary>Stops the tram <paramref name="unit"/> belongs to; refreshed every few frames, it drives on ~0.5 s after the last call.</summary>
        public static void Hold(EntityManager em, Entity unit)
        {
            var tram = em.HasComponent<Controller>(unit) ? em.GetComponentData<Controller>(unit).m_Controller : unit;
            if (!s_Held.ContainsKey(tram)) Log.Debug($"tram={tram.Index} stops for an emergency vehicle");
            s_Held[tram] = 2;
        }

        public static void Clear() => s_Held.Clear();

        public static float Braking(EntityManager em, Entity unit)
        {
            var prefab = em.GetComponentData<PrefabRef>(unit).m_Prefab;
            return em.HasComponent<TrainData>(prefab) ? math.max(1f, em.GetComponentData<TrainData>(prefab).m_Braking) : 3f;
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (s_Held.Count == 0) return;
            var em = EntityManager;
            s_Keys.Clear();
            s_Keys.AddRange(s_Held.Keys);
            foreach (var tram in s_Keys)
            {
                int left = s_Held[tram];
                if (!em.Exists(tram) || em.HasComponent<Deleted>(tram) || !em.HasBuffer<LayoutElement>(tram) || em.GetBuffer<LayoutElement>(tram, true).Length == 0) { s_Held.Remove(tram); continue; }
                var front = em.GetBuffer<LayoutElement>(tram, true)[0].m_Vehicle;
                if (!em.HasComponent<TrainNavigation>(front) || !em.HasComponent<TrainCurrentLane>(front)) { s_Held.Remove(tram); continue; }
                var lane = em.GetComponentData<TrainCurrentLane>(front);
                if (left <= 0)
                {
                    s_Held.Remove(tram);
                    lane.m_Front.m_LaneFlags &= ~Hazard; // vanilla sets the one for its next turn again on this tick
                    em.SetComponentData(front, lane);
                    continue;
                }
                s_Held[tram] = left - 1;
                // At a stop it stands anyway, and passengers get on and off: no hazard lights.
                if (em.HasComponent<PublicTransport>(tram) && (em.GetComponentData<PublicTransport>(tram).m_State & PublicTransportFlags.Boarding) != 0) continue;
                var prefab = em.GetComponentData<PrefabRef>(front).m_Prefab;
                if (!em.HasComponent<TrainData>(prefab)) continue;
                float accel = em.GetComponentData<TrainData>(prefab).m_Acceleration;
                var nav = em.GetComponentData<TrainNavigation>(front);
                nav.m_Speed = math.max(0f, nav.m_Speed - Braking(em, front) * Step) - accel * Step;
                em.SetComponentData(front, nav);
                lane.m_Front.m_LaneFlags |= Hazard;
                lane.m_Distance += accel * Step * Step; // vanilla books the lowered speed as distance driven
                em.SetComponentData(front, lane);
            }
        }
    }
}
