using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Vehicles;
using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using CarLaneFlags = Game.Vehicles.CarLaneFlags;
using SubLane = Game.Net.SubLane;

namespace RealisticEMS
{
    /// <summary>
    /// v2: overtaking a slow or standing tram that drives in our own car lane, on the oncoming lane beside it, also across
    /// a junction. The oncoming lanes are closed at their junctions; once they are empty the vehicle pulls out, the tram
    /// waits (TramYieldSystem) and the vehicle merges in front of it. The tram stays in the lane lists: RaiseSpeed drives past it.
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        private const float TramMerge = 12f;       // metres past the tram's nose needed to be back in the lane
        private const float TramPassSpeed = 11f;   // m/s (~40 km/h) beside the tram
        private const int TramWaitFrames = 45;     // behind a slow tram this long before it tries

        private class TramOvertake
        {
            public Entity Tram;
            public bool Out;
            public int Frames, Still;
            public float Side, Cap, Room;          // Side: metres to the oncoming lane's centre
            public float From, To;                 // the tram along our heading, from our centre
            public readonly Dictionary<Entity, OncomingPass> Lanes = new Dictionary<Entity, OncomingPass>(); // oncoming lanes on the way
        }

        /// <summary>Returns true while the vehicle waits for or drives past a tram (then nothing else is tried).</summary>
        private bool PassTram(Entity e, EvState st, ref CarCurrentLane lane, float speed, float limit, Entity blocker)
        {
            if (!UseV2) { st.Tram = null; return false; }
            var em = EntityManager;
            var tram = TramOf(blocker);
            if (st.Tram == null)
            {
                bool slow = tram != Entity.Null && speed < math.max(3f, 0.6f * limit) && Speed(tram) < 5f;
                st.TramWait = slow ? st.TramWait + m_Dt : 0;
                if (st.TramWait < TramWaitFrames || m_Frame < st.TramRetryFrame || lane.m_ChangeLane != Entity.Null || st.Oncoming != null
                    || !em.HasComponent<EdgeLane>(lane.m_Lane) || NearOwnBuilding(e)) return false;
                st.TramRetryFrame = m_Frame + 60;
                var start = new TramOvertake { Tram = tram };
                if (!ScanTram(e, start, lane, speed, out _)) return false;
                st.Tram = start;
                Log.Debug($"vehicle={e.Index} wants to pass tram={tram.Index}");
            }
            var p = st.Tram;
            p.Frames++;
            p.Still = p.Out && speed < 0.3f ? p.Still + 1 : 0;
            bool clear = false;
            bool ok = em.Exists(p.Tram) && !em.HasComponent<Deleted>(p.Tram) && lane.m_ChangeLane == Entity.Null
                && p.Frames < (p.Out ? OncomingMaxFrames : OncomingWaitFrames) && p.Still < StillGiveUp;
            bool scan = (p.Frames & 3) == 1;
            if (ok && scan) ok = ScanTram(e, p, lane, speed, out clear) || p.Out;
            if (!ok) return EndTram(e, st, RetryCooldown);
            foreach (var l in p.Lanes.Values) CloseOncoming(l);
            if (!p.Out)
            {
                if (tram != p.Tram && blocker != Entity.Null) return EndTram(e, st, 60); // it drove on, or something else is in front
                if (Speed(p.Tram) > 6f) return EndTram(e, st, 60);
                if (!clear) return true;
                p.Out = true; p.Frames = 0;
                Log.Debug($"vehicle={e.Index} passing tram={p.Tram.Index}");
            }

            float myHalf = VehicleLength(e) * 0.5f;
            bool passed = p.To < -(myHalf + 1f);
            if (!passed) TramYieldSystem.Hold(em, p.Tram);
            if (em.HasComponent<EdgeLane>(lane.m_Lane)) { lane.m_LaneFlags |= CarLaneFlags.FixedLane; st.Pinned.Add(lane.m_Lane); }
            float target = passed ? 0f : -p.Side;
            LateralFrom(lane.m_Lane, e, out float now);
            bool beside = math.abs(now) >= p.Side * 0.8f;
            // Not far enough over yet: never into the tram.
            float cap = p.Cap;
            if (!passed && !beside && p.From > myHalf) cap = math.min(cap, math.max(speed < 1.5f && p.From - myHalf < 1.5f ? 0f : 1f, StopWithin(p.From - myHalf - 1.5f, Braking(e))));
            if (tram == p.Tram && (beside || passed))
            {
                lane.m_LaneFlags |= CarLaneFlags.IgnoreBlocker;
                RaiseSpeed(e, lane, cap, p.Room, 0f, signals: false);
            }
            CapSpeed(e, cap);
            // After RaiseSpeed: a vehicle vanilla stopped has no steering point beside the tram before that.
            now = SetLateral(e, ref lane, target, slide: speed < 1.5f);
            if (em.HasComponent<EdgeLane>(lane.m_Lane)) YieldOncoming(e, lane);
            if (passed && math.abs(now) <= 0.3f) return EndTram(e, st, 60);
            return true;
        }

        private bool EndTram(Entity e, EvState st, int wait)
        {
            Log.Debug($"vehicle={e.Index} tram pass ended after={st.Tram.Frames} out={st.Tram.Out}");
            st.Tram = null; st.TramWait = 0;
            st.TramRetryFrame = m_Frame + wait;
            return false;
        }

        /// <summary>The leading unit of the tram <paramref name="part"/> belongs to; Null for anything else.</summary>
        private Entity TramOf(Entity part)
        {
            var em = EntityManager;
            if (part == Entity.Null || !em.HasComponent<Train>(part)) return Entity.Null;
            return m_LkController.TryGetComponent(part, out var c) && c.m_Controller != Entity.Null ? c.m_Controller : part;
        }

        /// <summary>
        /// Where the tram is and whether the oncoming side is free from our tail to TramMerge past its nose. False: no way
        /// past it here (no oncoming lane, our route turns off, no room to merge).
        /// </summary>
        private bool ScanTram(Entity e, TramOvertake p, CarCurrentLane lane, float speed, out bool clear)
        {
            var em = EntityManager;
            clear = true;
            float myHalf = VehicleLength(e) * 0.5f;
            p.From = float.MaxValue; p.To = float.MinValue;
            void Part(Entity v) { float a = Along(e, v), h = VehicleOps.Length(em, v, 10f) * 0.5f; p.From = math.min(p.From, a - h); p.To = math.max(p.To, a + h); }
            Part(p.Tram);
            if (em.HasBuffer<LayoutElement>(p.Tram)) foreach (var le in em.GetBuffer<LayoutElement>(p.Tram, true)) Part(le.m_Vehicle);
            float until = math.max(0f, p.To) + myHalf * 2f + TramMerge, time = until / (TramPassSpeed * 0.7f);
            p.Room = float.MaxValue; p.Cap = TramPassSpeed;
            m_TramLanes.Clear();
            m_TramLanes.Add((lane.m_Lane, lane.m_CurvePosition.xz));
            if (em.HasBuffer<CarNavigationLane>(e)) foreach (var n in em.GetBuffer<CarNavigationLane>(e, true)) m_TramLanes.Add((n.m_Lane, n.m_CurvePosition));

            float d = 0f; // metres from us to the start of the lane
            foreach (var (l, range) in m_TramLanes)
            {
                if (d > until) break;
                if (!em.HasComponent<Curve>(l) || range.y < range.x) return false;
                var curve = em.GetComponentData<Curve>(l);
                if (em.HasComponent<EdgeLane>(l))
                {
                    var (other, distance) = OncomingPartner(l, single: false);
                    if (other == Entity.Null || distance < 2.6f) return false;
                    if (l == lane.m_Lane || p.Side == 0f) p.Side = distance;
                    if (!p.Lanes.TryGetValue(other, out var on)) p.Lanes[other] = on = new OncomingPass { Own = l, Oncoming = other, Entries = OncomingEntries(other) };
                    clear &= OncomingFree(e, p, other, myHalf, until, time);
                    // In our lane past the tram: there has to be room to merge.
                    if (em.HasBuffer<LaneObject>(l))
                        foreach (var o in em.GetBuffer<LaneObject>(l, true))
                        {
                            if (o.m_LaneObject == e || TramOf(o.m_LaneObject) == p.Tram) continue;
                            var other2 = Tractor(o.m_LaneObject);
                            float a = Along(e, other2) - VehicleLength(other2) * 0.5f;
                            if (a < p.To) continue;
                            if (a < until) { clear = false; p.Room = math.min(p.Room, a - myHalf - 2f); }
                        }
                }
                else
                {
                    float3 a = math.normalizesafe(MathUtils.Tangent(curve.m_Bezier, 0f)), b = math.normalizesafe(MathUtils.Tangent(curve.m_Bezier, 1f));
                    if (IsRoundabout(l) || math.dot(a, b) < 0.9f) return false; // we turn off: no overtaking in the turn
                    HoldJunction(e, l);
                    clear &= JunctionFree(e, p, l, myHalf, until);
                }
                d += curve.m_Length * (range.y - range.x);
            }
            if (d < until) return false; // the route ends or is unknown before we are past it
            p.Cap = math.min(p.Cap, StopWithin(p.Room, Braking(e)));
            return true;
        }

        private readonly List<(Entity lane, float2 range)> m_TramLanes = new List<(Entity, float2)>();

        private bool OncomingFree(Entity e, TramOvertake p, Entity lane, float myHalf, float until, float time)
        {
            var em = EntityManager;
            bool free = true;
            if (!em.HasBuffer<LaneObject>(lane)) return false;
            foreach (var o in em.GetBuffer<LaneObject>(lane, true))
            {
                float along = Along(e, o.m_LaneObject), half = VehicleOps.Length(em, o.m_LaneObject, 4.5f) * 0.5f;
                if (!InTheWay(along - half, along + half, Speed(o.m_LaneObject), myHalf, until, time)) continue;
                free = false;
                if (along > 0f) p.Room = math.min(p.Room, along - half - myHalf - 3f);
            }
            return free;
        }

        /// <summary>An oncoming vehicle that is beside our way past the tram, or gets there before we are done.</summary>
        private static bool InTheWay(float from, float to, float speed, float myHalf, float until, float time) =>
            to > -(myHalf + 1f) && from - speed * time < until;

        /// <summary>Nobody else inside the junction on our way (cars about to enter it wait: HoldJunction).</summary>
        private bool JunctionFree(Entity e, TramOvertake p, Entity nodeLane, float myHalf, float until)
        {
            var em = EntityManager;
            var node = em.GetComponentData<Owner>(nodeLane).m_Owner;
            if (!em.HasBuffer<SubLane>(node)) return true;
            foreach (var sl in em.GetBuffer<SubLane>(node, true))
            {
                if (!em.HasBuffer<LaneObject>(sl.m_SubLane) || em.HasComponent<PedestrianLane>(sl.m_SubLane)) continue;
                foreach (var o in em.GetBuffer<LaneObject>(sl.m_SubLane, true))
                {
                    if (o.m_LaneObject == e || TramOf(o.m_LaneObject) == p.Tram) continue;
                    float along = Along(e, o.m_LaneObject);
                    if (along > -myHalf && along < until) return false;
                }
            }
            return true;
        }

        private static void TramPassSelfCheck()
        {
            // Tram 35 m long right ahead: 55 m to be past it, ~7 s.
            if (!InTheWay(100f, 105f, 14f, 3f, 55f, 7f)) throw new Exception("tram: pulls out in front of oncoming traffic");
            if (InTheWay(160f, 165f, 14f, 3f, 55f, 7f)) throw new Exception("tram: waits for a car far away");
            if (InTheWay(70f, 75f, 0f, 3f, 55f, 7f)) throw new Exception("tram: waits for a standing car past the end");
            if (!InTheWay(20f, 25f, 0f, 3f, 55f, 7f)) throw new Exception("tram: drives into a standing car");
            if (InTheWay(-20f, -15f, 14f, 3f, 55f, 7f)) throw new Exception("tram: waits for a car already past");
        }
    }
}
