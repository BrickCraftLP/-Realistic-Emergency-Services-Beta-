using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Vehicles;
using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;

namespace RealisticEMS
{
    /// <summary>
    /// v2 at roundabouts built as a node upgrade (Game.Net.Roundabout): the corridor runs up to the entry, nobody else enters
    /// while the vehicle comes and drives through, cars inside drive out, and nobody is stopped where they leave the ring.
    /// </summary>
    // ponytail: a ring built from one-way roads counts as normal road.
    public partial class EmergencyLaneSystem
    {
        private const int RingHoldFrames = 900;  // ~15 s: the entries stay closed at most this long
        private const int RingOpenFrames = 600;  // ~10 s: then open, whatever still waits there
        private const int RingFresh = 60;        // nobody asked for ~1 s: the next vehicle starts anew
        private const float RingExitClear = 40f; // metres behind the ring on which oncoming and following cars are never stopped

        private readonly Dictionary<Entity, (int start, int last, bool held)> m_Rings = new Dictionary<Entity, (int, int, bool)>();

        /// <summary>On a roundabout or about to enter one (v1: vanilla behaviour there).</summary>
        private bool InRoundabout(Entity e, CarCurrentLane lane)
        {
            if (IsRoundabout(lane.m_Lane)) return true;
            return RemainingDistance(lane) < 50f && IsRoundabout(NextNodeLane(e));
        }

        private bool IsRoundabout(Entity lane) => m_LkOwner.TryGetComponent(lane, out var o) && IsRoundaboutNode(o.m_Owner);

        private bool IsRoundaboutNode(Entity node) => EntityManager.HasComponent<Game.Net.Roundabout>(node);

        /// <summary>The car or its trailer is on a lane of a roundabout.</summary>
        private bool InRing(Entity car)
        {
            if (m_LkCurrent.TryGetComponent(car, out var cl) && IsRoundabout(cl.m_Lane)) return true;
            if (!m_LkLayout.TryGetBuffer(car, out var layout)) return false;
            for (int i = 0; i < layout.Length; i++)
                if (m_LkTrailerLane.TryGetComponent(layout[i].m_Vehicle, out var trailer) && IsRoundabout(trailer.m_Lane)) return true;
            return false;
        }

        /// <summary>Segment lane that starts at a roundabout.</summary>
        private bool LeavesRoundabout(Entity lane)
        {
            if (!m_LkEdgeLane.TryGetComponent(lane, out var part) || !m_LkOwner.TryGetComponent(lane, out var owner)
                || !EntityManager.HasComponent<Edge>(owner.m_Owner)) return false;
            float from = part.m_EdgeDelta.x;
            if (from > 0.01f && from < 0.99f) return false; // starts somewhere along the road
            var edge = EntityManager.GetComponentData<Edge>(owner.m_Owner);
            return IsRoundaboutNode(from < 0.5f ? edge.m_Start : edge.m_End);
        }

        /// <summary>
        /// v2: the car just left a roundabout and comes towards the vehicle or follows it. Stopped there it blocks the exit,
        /// and with it the ring the vehicle has to drive through (or everyone behind it).
        /// </summary>
        private bool KeepsExitClear(Entity car, Entity ev)
        {
            if (!UseV2 || !m_LkCurrent.TryGetComponent(car, out var cl) || !m_LkCurve.TryGetComponent(cl.m_Lane, out var curve)) return false;
            return curve.m_Length * cl.m_CurvePosition.x < RingExitClear && LeavesRoundabout(cl.m_Lane) && (Along(ev, car) < 0f || !SameWay(ev, car));
        }

        /// <summary>Cars about to enter the roundabout of <paramref name="lane"/> wait, for RingHoldFrames at most.</summary>
        private void HoldRing(Entity e, Entity lane)
        {
            var node = m_LkOwner[lane].m_Owner;
            if (!m_Rings.TryGetValue(node, out var ring)) ring = (m_Frame, m_Frame, false);
            bool hold = RingClosed(ref ring.start, ref ring.last, m_Frame);
            if (ring.held && !hold)
            {
                Log.Info($"roundabout={node.Index} entries closed for {RingHoldFrames} frames, opened again: vehicle={e.Index} speed={Speed(e):F1}");
                ReleaseEntries(node);
            }
            ring.held = hold;
            m_Rings[node] = ring;
            if (hold) HoldJunction(e, lane);
        }

        /// <summary>Asked for again and again while a vehicle is there: closed, open, closed again; from the start after a pause.</summary>
        private static bool RingClosed(ref int start, ref int last, int frame)
        {
            if (frame - last > RingFresh || frame - start >= RingHoldFrames + RingOpenFrames) start = frame;
            last = frame;
            return frame - start < RingHoldFrames;
        }

        private void ReleaseEntries(Entity node)
        {
            m_Keys.Clear();
            foreach (var car in m_Held.Keys)
                if (m_LkNav.TryGetBuffer(car, out var nav) && nav.Length > 0 && m_LkOwner.TryGetComponent(nav[0].m_Lane, out var o) && o.m_Owner == node) m_Keys.Add(car);
            foreach (var car in m_Keys) { m_Held.Remove(car); m_ParkAside.Remove(car); }
        }

        /// <summary>
        /// v2, in the ring: vanilla drives. It is only brought back from the corridor's line to its lane, clear of the cars
        /// beside it at the entry: beside its lane vanilla never gets on (KeepProgress).
        /// </summary>
        private void DriveRing(Entity e, EvState st, ref CarCurrentLane lane, float speed)
        {
            float tail = VehicleLength(e);
            if (m_Turn)
            {
                HoldRing(e, lane.m_Lane);
                DropPassed(e, st.Near, tail);
                m_Keys.Clear();
                foreach (var car in st.Near) if (InRing(car)) m_Keys.Add(car); // drives along with us: vanilla keeps us apart
                foreach (var car in m_Keys) st.Near.Remove(car);
            }
            bool exiting = ExitRing(e, st, ref lane, speed);
            LateralFrom(lane.m_Lane, e, out float off);
            if (!exiting && (st.Near.Count > 0 || math.abs(off) > 0.5f)) KeepJunctionLine(e, st, ref lane, tail);
            if (st.Exit != null && lane.m_Lane == st.Exit.Lane) return; // just left it
            st.RingStill = speed < 0.3f ? st.RingStill + m_Dt : 0;
            if (st.RingStill == 0 && m_Frame >= st.RingPush || !EntityManager.TryGetComponent(e, out Blocker b)) return;
            bool stuck = st.RingStill >= StuckFrames && st.RingStill - m_Dt < StuckFrames; // once
            // Nothing else gets it out of a full ring: past the car it stands behind, and the next ones, at vanilla's crawl.
            if (stuck) st.RingPush = m_Frame + StillGiveUp;
            if (m_Frame < st.RingPush && b.m_Blocker != Entity.Null && Tractor(b.m_Blocker) is Entity front && (IsCivilian(front) || Speed(front) < 0.5f))
                lane.m_LaneFlags |= Game.Vehicles.CarLaneFlags.IgnoreBlocker;
            if (!stuck) return;
            Log.Info($"vehicle={e.Index} stands in roundabout={m_LkOwner[lane.m_Lane].m_Owner.Index} lane={lane.m_Lane.Index} pos={lane.m_CurvePosition.x:F2} side={off:F1} " +
                $"blocker={b.m_Blocker.Index} type={b.m_Type} flags=[{lane.m_LaneFlags}] queue: {Queue(b.m_Blocker)}");
        }

        /// <summary>Diagnostics: who waits for whom, from <paramref name="car"/> to the one at the front.</summary>
        private string Queue(Entity car)
        {
            var s = new System.Text.StringBuilder();
            for (int i = 0; i < 12 && EntityManager.Exists(car); i++)
            {
                car = Tractor(car);
                var at = m_LkCurrent.TryGetComponent(car, out var cl) ? cl.m_Lane : Entity.Null;
                s.Append($"{car.Index}(lane={at.Index} ring={IsRoundabout(at)} v={Speed(car):F1} held={m_Held.ContainsKey(car)}) ");
                car = EntityManager.TryGetComponent(car, out Blocker b) ? b.m_Blocker : Entity.Null;
            }
            return s.ToString();
        }

        private static void RingSelfCheck()
        {
            int start = 0, last = 0;
            for (int f = 0; f <= 3000; f += 4)
            {
                bool closed = f % (RingHoldFrames + RingOpenFrames) < RingHoldFrames;
                if (RingClosed(ref start, ref last, f) != closed) throw new Exception($"roundabout: entries {(closed ? "open" : "closed")} at frame {f}");
            }
            start = 0; last = 1000; // gave up, everyone gone; the next vehicle comes
            if (!RingClosed(ref start, ref last, 1100) || start != 1100) throw new Exception("roundabout: next vehicle does not start anew");
        }
    }
}
