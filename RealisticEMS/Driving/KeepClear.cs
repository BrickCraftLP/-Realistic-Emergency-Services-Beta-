using Colossal.Mathematics;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Vehicles;
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using SubLane = Game.Net.SubLane;
using SubNet = Game.Net.SubNet;

namespace RealisticEMS
{
    /// <summary>
    /// v2: hospital entrances stay free. A car only drives across one when it fits behind the queue on the far side,
    /// else it waits in front of it. Entrances is also read by SidewalkParkingSystem: nothing parks or pulls over there.
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        private const float EntranceHalf = 6f;           // metres kept free either side of the middle of a driveway
        private const int EntranceWaitFrames = 3600;     // ~60 s, then the car drives on: whatever stands ahead does not go away
        private const int EntranceRefresh = 1024;        // hospitals and roads are looked up again every ~17 s

        /// <summary>Middle of every hospital driveway where it meets the road.</summary>
        internal static readonly List<float3> Entrances = new List<float3>();

        private struct EntranceZone { public Entity Lane; public float At, Length; } // At: metres from the start of the lane
        private readonly List<EntranceZone> m_Zones = new List<EntranceZone>();
        private readonly Dictionary<Entity, (int since, int seen)> m_KeepClear = new Dictionary<Entity, (int, int)>(); // car waiting before an entrance
        private readonly List<(Entity car, float at, float length)> m_ZoneCars = new List<(Entity, float, float)>();
        private readonly HashSet<Entity> m_ZoneSeen = new HashSet<Entity>(); // cars in m_ZoneCars
        private EntityQuery m_Hospitals;
        private int m_ZonesBuilt = int.MinValue / 2;

        // The next lists while they are built, one hospital per frame: all at once was a hitch in a big city.
        private readonly List<float3> m_NewEntrances = new List<float3>();
        private readonly List<EntranceZone> m_NewZones = new List<EntranceZone>();
        private readonly HashSet<Entity> m_HospitalNets = new HashSet<Entity>();
        private Entity[] m_HospitalSnapshot; // null: nothing being built
        private int m_HospitalPos;

        private void ClearEntrances() { Entrances.Clear(); m_Zones.Clear(); m_HospitalSnapshot = null; m_KeepClear.Clear(); m_ZonesBuilt = int.MinValue / 2; }

        private void KeepEntrancesClear()
        {
            if (m_HospitalSnapshot != null) FindEntrances();
            else if (m_Frame - m_ZonesBuilt >= EntranceRefresh)
            {
                m_ZonesBuilt = m_Frame;
                using var hospitals = m_Hospitals.ToEntityArray(Allocator.Temp);
                m_HospitalSnapshot = hospitals.ToArray();
                m_HospitalPos = 0;
                m_NewEntrances.Clear(); m_NewZones.Clear();
            }
            if (!UseV2) { m_KeepClear.Clear(); return; }
            if ((m_Frame & 7) == 0) // a car covers ~2 m meanwhile, MustWait looks 4 m ahead
            {
                foreach (var z in m_Zones) CheckZone(z);
                m_Keys.Clear();
                foreach (var kv in m_KeepClear) if (m_Frame - kv.Value.seen > 60 || !EntityManager.Exists(kv.Key)) m_Keys.Add(kv.Key);
                foreach (var k in m_Keys) m_KeepClear.Remove(k);
            }
            foreach (var kv in m_KeepClear)
                if (m_Frame - kv.Value.seen < 8 && m_Frame - kv.Value.since < EntranceWaitFrames && IsCivilian(kv.Key)) Freeze(kv.Key);
        }

        /// <summary>The first car before the entrance waits if it would come to stand in it.</summary>
        private void CheckZone(EntranceZone z)
        {
            var em = EntityManager;
            if (!em.Exists(z.Lane) || !em.HasBuffer<LaneObject>(z.Lane)) return;
            var objects = em.GetBuffer<LaneObject>(z.Lane, true);
            if (objects.Length == 0) return;
            m_ZoneCars.Clear(); m_ZoneSeen.Clear();
            foreach (var o in objects)
            {
                var car = Tractor(o.m_LaneObject);
                if (!m_LkCurrent.TryGetComponent(car, out var cl) || cl.m_Lane != z.Lane || !m_ZoneSeen.Add(car)) continue;
                if (cl.m_CurvePosition.z < cl.m_CurvePosition.x) return; // driven against the curve: not handled
                Nearest(em.GetComponentData<Curve>(z.Lane).m_Bezier, m_LkTransform[car].m_Position, out float t);
                m_ZoneCars.Add((car, t * z.Length, VehicleLength(car)));
            }
            m_ZoneCars.Sort((a, b) => b.at.CompareTo(a.at)); // front of the queue first
            float room = float.MaxValue; // free metres behind the entrance
            for (int i = 0; i < m_ZoneCars.Count; i++)
            {
                var (car, at, length) = m_ZoneCars[i];
                float gap = z.At - EntranceHalf - (at + length * 0.5f); // its nose to the entrance
                if (gap < -1f)
                {
                    // Standing ahead: what is free behind it. Moving: it makes room.
                    if (Speed(car) < 2f) room = math.min(room, at - length * 0.5f - (z.At + EntranceHalf));
                    else room = float.MaxValue;
                    continue;
                }
                if (!IsCivilian(car) || em.HasComponent<Ambulance>(car)) return;
                var cl = m_LkCurrent[car];
                if (cl.m_CurvePosition.z * z.Length < z.At + EntranceHalf) return; // turns off here or stops before: its own business
                if (room == float.MaxValue && RedAhead(car)) room = z.Length - (z.At + EntranceHalf); // first at the red light behind it
                float speed = Speed(car);
                bool waiting = m_KeepClear.TryGetValue(car, out var w);
                if (!MustWait(gap, speed * speed / (2f * Braking(car)), length, room, waiting)) return;
                m_KeepClear[car] = (waiting ? w.since : m_Frame, m_Frame);
                return; // the others queue behind it
            }
        }

        /// <summary>Does not fit behind the entrance and has reached the point where it has to brake (one that can no longer stop drives on).</summary>
        private static bool MustWait(float gap, float brake, float length, float room, bool waiting) =>
            room < length + 1f && (waiting || gap >= brake && gap <= brake + 4f);

        private bool RedAhead(Entity car)
        {
            var em = EntityManager;
            if (!em.HasBuffer<CarNavigationLane>(car)) return false;
            foreach (var n in em.GetBuffer<CarNavigationLane>(car, true))
                if (IsNodeLane(n.m_Lane)) return em.HasComponent<LaneSignal>(n.m_Lane) && em.GetComponentData<LaneSignal>(n.m_Lane).m_Signal == LaneSignalType.Stop;
            return false;
        }

        /// <summary>Driveways of the next hospital (after the last one the new lists are used): a node of the building's own roads that lies on a road outside it; none: the front of the building.</summary>
        private void FindEntrances()
        {
            var em = EntityManager;
            if (m_HospitalPos >= m_HospitalSnapshot.Length)
            {
                Entrances.Clear(); Entrances.AddRange(m_NewEntrances);
                m_Zones.Clear(); m_Zones.AddRange(m_NewZones);
                Log.Debug($"hospital entrances={Entrances.Count} lanes={m_Zones.Count} hospitals={m_HospitalSnapshot.Length}");
                m_HospitalSnapshot = null;
                return;
            }
            var h = m_HospitalSnapshot[m_HospitalPos++];
            if (em.Exists(h) && !em.HasComponent<Deleted>(h) && em.HasComponent<Building>(h))
            {
                var nets = m_HospitalNets;
                nets.Clear();
                AddNets(h, nets);
                if (em.HasBuffer<InstalledUpgrade>(h))
                    foreach (var u in em.GetBuffer<InstalledUpgrade>(h, true)) AddNets(u.m_Upgrade, nets);
                bool any = false;
                foreach (var node in nets)
                {
                    if (!em.HasComponent<Node>(node) || !em.HasBuffer<ConnectedEdge>(node)) continue;
                    bool drive = false; Entity road = Entity.Null;
                    foreach (var ce in em.GetBuffer<ConnectedEdge>(node, true))
                    {
                        if (nets.Contains(ce.m_Edge)) drive |= HasCarLane(ce.m_Edge);
                        else if (em.HasComponent<Road>(ce.m_Edge)) road = ce.m_Edge;
                    }
                    if (!drive || road == Entity.Null) continue;
                    any = true;
                    AddZones(road, em.GetComponentData<Node>(node).m_Position);
                }
                var b = em.GetComponentData<Building>(h);
                if (!any && em.HasComponent<Curve>(b.m_RoadEdge)) AddZones(b.m_RoadEdge, MathUtils.Position(em.GetComponentData<Curve>(b.m_RoadEdge).m_Bezier, b.m_CurvePosition));
            }
        }

        private void AddNets(Entity building, HashSet<Entity> nets)
        {
            if (EntityManager.HasBuffer<SubNet>(building)) foreach (var n in EntityManager.GetBuffer<SubNet>(building, true)) nets.Add(n.m_SubNet);
        }

        private bool HasCarLane(Entity edge)
        {
            if (EntityManager.HasBuffer<SubLane>(edge))
                foreach (var sl in EntityManager.GetBuffer<SubLane>(edge, true)) if (EntityManager.HasComponent<CarLane>(sl.m_SubLane)) return true;
            return false;
        }

        private void AddZones(Entity road, float3 at)
        {
            var em = EntityManager;
            if (m_NewEntrances.Exists(p => math.distance(p.xz, at.xz) < 2f)) return;
            m_NewEntrances.Add(at);
            if (!em.HasBuffer<SubLane>(road)) return;
            foreach (var sl in em.GetBuffer<SubLane>(road, true))
            {
                var l = sl.m_SubLane;
                if (!em.HasComponent<CarLane>(l) || !em.HasComponent<EdgeLane>(l) || em.HasComponent<MasterLane>(l) || !em.HasComponent<Curve>(l)) continue;
                var curve = em.GetComponentData<Curve>(l);
                Nearest(curve.m_Bezier, at, out float t);
                float metres = t * curve.m_Length;
                if (metres < EntranceHalf + 2f || metres > curve.m_Length - 2f) continue; // at the junction itself: vanilla keeps that free
                m_NewZones.Add(new EntranceZone { Lane = l, At = metres, Length = curve.m_Length });
            }
        }

        private static void KeepClearSelfCheck()
        {
            if (!MustWait(6f, 5f, 4.5f, 2f, false)) throw new Exception("entrance: car stops in it");
            if (MustWait(6f, 5f, 4.5f, 8f, false)) throw new Exception("entrance: waits although it fits behind");
            if (MustWait(3f, 5f, 4.5f, 2f, false)) throw new Exception("entrance: brakes too late");
            if (MustWait(20f, 5f, 4.5f, 2f, false)) throw new Exception("entrance: brakes too early");
            if (!MustWait(0f, 0f, 4.5f, 2f, true) || MustWait(0f, 0f, 4.5f, 6f, true)) throw new Exception("entrance: waiting car");
        }
    }
}
