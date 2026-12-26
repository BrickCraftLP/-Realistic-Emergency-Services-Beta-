using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Tools;
using Game.Vehicles;
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using SubLane = Game.Net.SubLane;

namespace RealisticEMS
{
    /// <summary>
    /// v2, always, also without an emergency vehicle: a car only enters a roundabout when there is room for it at the exit it
    /// takes. Cars for a backed-up exit wait at the entry, so the ring keeps moving for everyone else.
    /// Ambulances, police and fire engines enter anyway.
    /// </summary>
    // ponytail: on a one-lane entry the waiting car also stops those behind it that go elsewhere; there is no way past it.
    public partial class EmergencyLaneSystem
    {
        private const float CarSpace = 7f;        // metres one waiting car takes, gap included
        private const int RingWaitFrames = 3600;  // ~60 s, then it enters: two full roundabouts must not wait for each other for good
        private const int NoQueue = 1000;         // places at an exit without a queue

        private EntityQuery m_RoundaboutQuery;
        private readonly List<Entity> m_Roundabouts = new List<Entity>();
        private int m_RoundaboutsAt = int.MinValue / 2;
        private readonly Dictionary<Entity, (int since, int seen)> m_RingWait = new Dictionary<Entity, (int, int)>(); // car waiting at an entry
        private readonly Dictionary<Entity, int> m_ExitPlaces = new Dictionary<Entity, int>(); // exit road -> cars it still takes, for the roundabout being looked at

        private void ClearRingFlow() { m_Roundabouts.Clear(); m_RingWait.Clear(); m_RoundaboutsAt = int.MinValue / 2; }

        private void KeepRingsFlowing()
        {
            if (!UseV2) { m_RingWait.Clear(); return; }
            if (m_Frame - m_RoundaboutsAt >= 512) // roads change rarely
            {
                m_RoundaboutsAt = m_Frame;
                using var nodes = m_RoundaboutQuery.ToEntityArray(Allocator.Temp);
                m_Roundabouts.Clear();
                foreach (var n in nodes) m_Roundabouts.Add(n);
            }
            for (int i = m_Frame & 7; i < m_Roundabouts.Count; i += 8) CheckRing(m_Roundabouts[i]);
            if (m_RingWait.Count == 0) return;
            if ((m_Frame & 63) == 0)
            {
                m_Keys.Clear();
                foreach (var kv in m_RingWait) if (m_Frame - kv.Value.seen > 60) m_Keys.Add(kv.Key);
                foreach (var k in m_Keys) m_RingWait.Remove(k);
            }
            foreach (var kv in m_RingWait)
                if (m_Frame - kv.Value.seen <= 8 && m_Frame - kv.Value.since < RingWaitFrames && IsCivilian(kv.Key)) Freeze(kv.Key);
        }

        private void CheckRing(Entity node)
        {
            var em = EntityManager;
            if (!em.HasBuffer<ConnectedEdge>(node) || !em.HasBuffer<SubLane>(node)) return;
            var edges = em.GetBuffer<ConnectedEdge>(node, true);
            m_ExitPlaces.Clear();
            bool queue = false;
            for (int i = 0; i < edges.Length; i++) queue |= CountPlaces(edges[i].m_Edge);
            if (!queue) return; // nearly always

            // Who is in the ring already takes a place first.
            var ring = em.GetBuffer<SubLane>(node, true);
            for (int i = 0; i < ring.Length; i++)
            {
                if (!m_LkCarLane.HasComponent(ring[i].m_SubLane) || !m_LkObjects.TryGetBuffer(ring[i].m_SubLane, out var objects)) continue;
                for (int j = 0; j < objects.Length; j++)
                {
                    var car = objects[j].m_LaneObject;
                    // Listed on two lanes while it changes from one to the next: counted on its own one only.
                    if (m_LkCurrent.TryGetComponent(car, out var cl) && cl.m_Lane == ring[i].m_SubLane) TakePlace(car, node);
                }
            }

            for (int i = 0; i < edges.Length; i++)
            {
                if (!em.HasBuffer<SubLane>(edges[i].m_Edge)) continue;
                var lanes = em.GetBuffer<SubLane>(edges[i].m_Edge, true);
                for (int k = 0; k < lanes.Length; k++) CheckEntry(lanes[k].m_SubLane, node);
            }
        }

        /// <summary>Places left on the lanes of <paramref name="edge"/> that come out of a roundabout. True: a queue stands there.</summary>
        private bool CountPlaces(Entity edge)
        {
            if (!EntityManager.HasBuffer<SubLane>(edge)) return false;
            var lanes = EntityManager.GetBuffer<SubLane>(edge, true);
            int places = 0; bool any = false, queue = false;
            for (int i = 0; i < lanes.Length; i++)
            {
                var l = lanes[i].m_SubLane;
                if (!m_LkCarLane.HasComponent(l) || !m_LkObjects.TryGetBuffer(l, out var objects) || !LeavesRoundabout(l) || EntityManager.HasComponent<MasterLane>(l)) continue;
                any = true;
                float length = m_LkCurve[l].m_Length, room = float.MaxValue;
                for (int j = 0; j < objects.Length; j++)
                    if (Speed(objects[j].m_LaneObject) < 1.5f) room = math.min(room, math.min(objects[j].m_CurvePosition.x, objects[j].m_CurvePosition.y) * length - VehicleLength(objects[j].m_LaneObject) * 0.5f);
                queue |= room != float.MaxValue;
                places += Places(room);
            }
            if (any) m_ExitPlaces[edge] = places;
            return queue;
        }

        private static int Places(float room) => room >= 10000f ? NoQueue : math.max(0, (int)math.floor(room / CarSpace));

        /// <summary>False: the exit this car takes is full.</summary>
        private bool TakePlace(Entity car, Entity node)
        {
            var exit = RingExitOf(car, node);
            if (exit == Entity.Null || !m_ExitPlaces.TryGetValue(exit, out int places)) return true; // unknown: vanilla decides
            int need = math.max(1, (int)math.ceil(VehicleLength(car) / CarSpace));
            m_ExitPlaces[exit] = places - need;
            return places >= need;
        }

        /// <summary>The road the car leaves the roundabout on; Null if its route is not known that far.</summary>
        private Entity RingExitOf(Entity car, Entity node)
        {
            var em = EntityManager;
            bool inside = m_LkCurrent.TryGetComponent(car, out var cl) && m_LkOwner.TryGetComponent(cl.m_Lane, out var on) && on.m_Owner == node;
            if (m_LkNav.TryGetBuffer(car, out var nav))
                for (int i = 0; i < nav.Length; i++)
                {
                    if (!m_LkOwner.TryGetComponent(nav[i].m_Lane, out var o)) return Entity.Null;
                    if (o.m_Owner == node) inside = true;
                    else return inside ? o.m_Owner : Entity.Null;
                }
            if (!em.HasBuffer<PathElement>(car) || !em.HasComponent<PathOwner>(car)) return Entity.Null;
            var path = em.GetBuffer<PathElement>(car, true);
            for (int i = math.max(0, em.GetComponentData<PathOwner>(car).m_ElementIndex); i < path.Length; i++)
            {
                if (!m_LkOwner.TryGetComponent(path[i].m_Target, out var o)) return Entity.Null;
                if (o.m_Owner == node) inside = true;
                else return inside ? o.m_Owner : Entity.Null;
            }
            return Entity.Null;
        }

        /// <summary>The first car of an entry lane waits if its exit is full (one that can no longer stop drives on).</summary>
        private void CheckEntry(Entity lane, Entity node)
        {
            if (!m_LkCarLane.HasComponent(lane) || !m_LkEdgeLane.HasComponent(lane) || !m_LkObjects.TryGetBuffer(lane, out var objects) || objects.Length == 0) return;
            Entity first = Entity.Null; float left = float.MaxValue;
            for (int i = 0; i < objects.Length; i++)
            {
                var car = objects[i].m_LaneObject;
                if (!m_LkCurrent.TryGetComponent(car, out var cl) || cl.m_Lane != lane) continue;
                float d = RemainingDistance(cl);
                if (d < left) { first = car; left = d; }
            }
            if (first == Entity.Null || !m_LkNav.TryGetBuffer(first, out var nav) || nav.Length == 0
                || !m_LkOwner.TryGetComponent(nav[0].m_Lane, out var next) || next.m_Owner != node) return; // not (yet) going in there
            float speed = Speed(first), brake = speed * speed / (2f * Braking(first));
            if (left > brake + 6f) return;
            bool waiting = m_RingWait.TryGetValue(first, out var w);
            bool room = TakePlace(first, node);
            if (room || !waiting && left < brake || !IsCivilian(first) || IsRescue(first)) return;
            m_RingWait[first] = (waiting ? w.since : m_Frame, m_Frame);
        }

        private bool IsRescue(Entity car) =>
            EntityManager.HasComponent<Ambulance>(car) || EntityManager.HasComponent<Game.Vehicles.PoliceCar>(car) || EntityManager.HasComponent<Game.Vehicles.FireEngine>(car);

        private static void FlowSelfCheck()
        {
            if (Places(float.MaxValue) != NoQueue) throw new Exception("roundabout: empty exit counts as full");
            if (Places(-2f) != 0 || Places(CarSpace - 0.1f) != 0) throw new Exception("roundabout: car enters for a full exit");
            if (Places(CarSpace) != 1 || Places(3.5f * CarSpace) != 3) throw new Exception("roundabout: wrong number of places at the exit");
        }
    }
}
