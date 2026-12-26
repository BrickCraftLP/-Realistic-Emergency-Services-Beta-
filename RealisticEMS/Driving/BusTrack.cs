using Game.Common;
using Game.Net;
using Game.Routes;
using Game.Tools;
using Game.Vehicles;
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using CarLaneFlags = Game.Vehicles.CarLaneFlags;
using Moving = Game.Objects.Moving;
using PublicTransport = Game.Vehicles.PublicTransport;

namespace RealisticEMS
{
    /// <summary>
    /// v2: buses pass a queue on the dedicated tram track beside their lane, like emergency vehicles (TramTrack.cs) but
    /// with ordinary rights: only with no tram and no emergency vehicle near, they stop at red, and nobody is stopped for
    /// them except the first cars at the junction where they pull back in. Cars stay in the lane lists (RaiseSpeed).
    /// Taxis have no PublicTransport component and never get here.
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        private const float BusTrackSpeed = 10f;   // m/s (~36 km/h) beside a standing queue
        private const float BusTramBehind = 120f;  // no tram this close behind when a bus pulls out
        private const float BusEvClear = 150f;     // no emergency vehicle this close when a bus pulls out
        private const float BusMergeZone = 15f;    // before the junction: the cars beside the bus let it in
        private const int BusStuckFrames = 60;     // ~1 s behind a standing or crawling car
        private const int BusRetryFrames = 300;    // ~5 s between two tries

        private EntityQuery m_BusQuery;
        private readonly List<Entity> m_BusList = new List<Entity>();   // snapshot, renewed every 64 frames
        private readonly Dictionary<Entity, TrackPass> m_BusPass = new Dictionary<Entity, TrackPass>();
        private readonly Dictionary<Entity, int> m_BusStuck = new Dictionary<Entity, int>();   // bus -> first frame seen stuck; in the future: next try
        private readonly List<Entity> m_BusKeys = new List<Entity>();

        private void CreateBusQuery() => m_BusQuery = GetEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<Car>(), ComponentType.ReadOnly<PublicTransport>(), ComponentType.ReadWrite<CarCurrentLane>(), ComponentType.ReadOnly<Blocker>(), ComponentType.ReadOnly<Moving>() },
            None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Game.Vehicles.PoliceCar>() }, // prisoner transport
        });

        private void ClearBuses() { m_BusPass.Clear(); m_BusStuck.Clear(); m_BusList.Clear(); }

        /// <summary>A bus passes on this track now: emergency vehicles stay off it.</summary>
        private bool BusOnTrack(Entity track)
        {
            foreach (var p in m_BusPass.Values) if (p.Track == track) return true;
            return false;
        }

        private void UpdateBuses()
        {
            if (!UseV2 || !Mod.Setting.BusTramTrack)
            {
                if (m_BusPass.Count > 0 || m_BusList.Count > 0) ClearBuses(); // vanilla steers them back into their lane
                return;
            }
            var em = EntityManager;
            if (m_BusPass.Count > 0)
            {
                m_BusKeys.Clear();
                m_BusKeys.AddRange(m_BusPass.Keys);
                foreach (var bus in m_BusKeys)
                {
                    if (em.Exists(bus) && IsCivilian(bus) && em.HasComponent<Blocker>(bus) && em.HasComponent<Moving>(bus) && DriveBus(bus, m_BusPass[bus])) continue;
                    m_BusPass.Remove(bus);
                    m_BusStuck[bus] = m_Frame + BusRetryFrames;
                    Log.Debug($"bus={bus.Index} off the tram track");
                }
            }
            if ((m_Frame & 63) == 0)
            {
                m_BusList.Clear();
                using (var buses = m_BusQuery.ToEntityArray(Allocator.Temp)) foreach (var b in buses) m_BusList.Add(b);
                m_BusKeys.Clear();
                foreach (var b in m_BusStuck.Keys) if (!em.Exists(b)) m_BusKeys.Add(b);
                foreach (var b in m_BusKeys) m_BusStuck.Remove(b);
            }
            foreach (var bus in m_BusList)
                if (((bus.Index + m_Frame) & 15) == 0 && !m_BusPass.ContainsKey(bus) && em.Exists(bus) && IsCivilian(bus) && em.HasComponent<Blocker>(bus) && em.HasComponent<Moving>(bus))
                    TryStartBus(bus);
        }

        /// <summary>Everything that does not need a look at the road: stuck long enough, on its way, no stop on this segment.</summary>
        private static bool BusMayStart(bool stuck, int stuckFrames, bool boarding, bool stopHere, float remaining) =>
            stuck && stuckFrames >= BusStuckFrames && !boarding && !stopHere && remaining >= MergeBackDistance + 5f;

        private void TryStartBus(Entity bus)
        {
            var em = EntityManager;
            var lane = em.GetComponentData<CarCurrentLane>(bus);
            float speed = Speed(bus);
            var blocker = em.GetComponentData<Blocker>(bus).m_Blocker;
            blocker = blocker == Entity.Null ? Entity.Null : Tractor(blocker);
            bool stuck = blocker != Entity.Null && speed < 3f && IsCivilian(blocker);
            bool known = m_BusStuck.TryGetValue(bus, out int since);
            if (known && since > m_Frame) return; // just tried
            if (!stuck) { if (known) m_BusStuck.Remove(bus); return; }
            if (!known) { m_BusStuck[bus] = since = m_Frame; }
            // Cheap checks first; the road's layout is cached.
            if (lane.m_ChangeLane != Entity.Null || !em.HasComponent<EdgeLane>(lane.m_Lane) || lane.m_CurvePosition.z < lane.m_CurvePosition.x) return;
            var cw = GetCw(lane.m_Lane);
            if (cw == null || cw.Track == Entity.Null || cw.Lanes[0] != lane.m_Lane || !em.Exists(cw.Track) || !em.HasBuffer<LaneObject>(cw.Track)) return;
            const PublicTransportFlags AtStop = PublicTransportFlags.Boarding | PublicTransportFlags.Arriving | PublicTransportFlags.Testing;
            bool boarding = (em.GetComponentData<PublicTransport>(bus).m_State & AtStop) != 0;
            if (!BusMayStart(stuck, m_Frame - since, boarding, StopsHere(bus, lane), RemainingDistance(lane))) return;

            m_BusStuck[bus] = m_Frame + BusRetryFrames; // the checks below are not free
            if (EvWithin(em.GetComponentData<Game.Objects.Transform>(bus).m_Position.xz, BusEvClear) || BusOnTrack(cw.Track)) return;
            var p = new TrackPass { Own = lane.m_Lane, Track = cw.Track, Offset = cw.TrackOffset };
            FindFeeders(p);
            if (!TrackFree(bus, p, speed * speed / (2f * Braking(bus)), BusTramBehind) || StopAhead(bus, p.Track)) return;
            m_BusPass[bus] = p;
            Log.Debug($"bus={bus.Index} passing the queue on tram track={p.Track.Index}");
        }

        /// <summary>The bus stops on this segment: its path ends here, or its next stop lies on the same road.</summary>
        private bool StopsHere(Entity bus, CarCurrentLane lane)
        {
            var em = EntityManager;
            if (lane.m_CurvePosition.z < 0.999f || (lane.m_LaneFlags & (CarLaneFlags.EndOfPath | CarLaneFlags.Waypoint)) != 0) return true;
            if (!em.HasComponent<Target>(bus)) return false;
            var target = em.GetComponentData<Target>(bus).m_Target;
            var road = em.GetComponentData<Owner>(lane.m_Lane).m_Owner;
            return OnRoad(target) || (em.HasComponent<Connected>(target) && OnRoad(em.GetComponentData<Connected>(target).m_Connected));

            bool OnRoad(Entity stop)
            {
                if (!em.HasComponent<RouteLane>(stop)) return false;
                var at = em.GetComponentData<RouteLane>(stop);
                return Same(at.m_StartLane) || Same(at.m_EndLane);
            }
            bool Same(Entity l) => em.HasComponent<Owner>(l) && em.GetComponentData<Owner>(l).m_Owner == road;
        }

        /// <summary>One frame of a pass; false when it is over (into the junction, back in its lane, or given up).</summary>
        private bool DriveBus(Entity bus, TrackPass p)
        {
            var em = EntityManager;
            var lane = em.GetComponentData<CarCurrentLane>(bus);
            if (lane.m_Lane != p.Own || lane.m_ChangeLane != Entity.Null || !em.Exists(p.Track) || !em.HasBuffer<LaneObject>(p.Track)) return false;
            if (++p.Frames > OncomingMaxFrames) return false;
            float speed = Speed(bus), braking = Braking(bus), half = VehicleLength(bus) * 0.5f, remaining = RemainingDistance(lane);

            if ((p.Frames & 3) == 1)
            {
                foreach (var car in QueueAhead(bus, lane)) if (IsCivilian(car) && Along(bus, car) < TrackReach) p.Queue.Add(car);
                p.Queue.RemoveWhere(car => !em.Exists(car) || !IsCivilian(car) || Along(bus, car) < -(half + VehicleLength(car) * 0.5f + 2f));
                // A tram coming up behind waits; one ahead (at its signal) is not passed, the bus queues behind it.
                p.Cap = BusTrackSpeed;
                foreach (var o in em.GetBuffer<LaneObject>(p.Track, true))
                {
                    if (!em.HasComponent<Train>(o.m_LaneObject)) continue;
                    float along = Along(bus, o.m_LaneObject), tram = VehicleLength(o.m_LaneObject) * 0.5f;
                    if (along < 0f) { if (along > -TramBehind) TramYieldSystem.Hold(em, o.m_LaneObject); }
                    else p.Cap = math.min(p.Cap, StopWithin(along - tram - half - 4f, braking));
                }
                foreach (var feeder in p.Feeders)
                {
                    if (!em.HasBuffer<LaneObject>(feeder)) continue;
                    foreach (var o in em.GetBuffer<LaneObject>(feeder, true))
                        if (em.HasComponent<Train>(o.m_LaneObject) && Along(bus, o.m_LaneObject) is float a && a < -half && a > -TramBehind) TramYieldSystem.Hold(em, o.m_LaneObject);
                }
                if (p.OnTrack && remaining < BusMergeZone + half)
                    foreach (var car in p.Queue) if (math.abs(Along(bus, car)) < BusMergeZone + half) Hold(car, bus);
            }
            if (p.Queue.Count == 0 && !p.Out) return false; // drove off before it pulled out

            p.Target = p.Queue.Count > 0 ? p.Offset : 0f;
            p.Lateral = SetLateral(bus, ref lane, p.Target, slide: speed < 0.5f && !p.OnTrack && p.Target != 0f);
            p.OnTrack = math.abs(p.Lateral) / math.abs(p.Offset) >= (p.OnTrack ? 0.6f : 0.8f); // clear of the cars, not just halfway out
            p.Out |= p.OnTrack;
            var blocker = em.GetComponentData<Blocker>(bus).m_Blocker;
            blocker = blocker == Entity.Null ? Entity.Null : Tractor(blocker);
            bool past = p.OnTrack && blocker != Entity.Null && p.Queue.Contains(blocker);
            if (past) lane.m_LaneFlags |= CarLaneFlags.IgnoreBlocker;
            em.SetComponentData(bus, lane);
            CapSpeed(bus, p.Cap);
            // The last metres at vanilla's own creeping speed: there it also watches pedestrians and crossing traffic.
            if (past && remaining > BusMergeZone + half) RaiseSpeed(bus, lane, p.Cap, float.MaxValue, 0f, signals: true);
            return p.Queue.Count > 0 || math.abs(p.Lateral) > 0.3f;
        }

        private static void BusSelfCheck()
        {
            if (!BusMayStart(true, BusStuckFrames, false, false, 100f)) throw new Exception("bus on track: does not start in a queue");
            if (BusMayStart(false, BusStuckFrames, false, false, 100f) || BusMayStart(true, 5, false, false, 100f)
                || BusMayStart(true, BusStuckFrames, true, false, 100f) || BusMayStart(true, BusStuckFrames, false, true, 100f)
                || BusMayStart(true, BusStuckFrames, false, false, 20f)) throw new Exception("bus on track: starts when it must not");
        }
    }
}
