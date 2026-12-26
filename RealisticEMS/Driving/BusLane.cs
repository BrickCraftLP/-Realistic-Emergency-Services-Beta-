using Game.Vehicles;
using System;
using Unity.Entities;
using Unity.Mathematics;
using CarLaneFlags = Game.Vehicles.CarLaneFlags;

namespace RealisticEMS
{
    /// <summary>
    /// v2: a free bus lane beside the traffic is the vehicle's way: it changes into it, no Rettungsgasse forms and nobody
    /// moves. A bus lane with a standing or crawling vehicle ahead, one that ends, or a turn that cannot be reached from
    /// it: the normal Rettungsgasse (DriveGap) takes over.
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        private const float BusLaneSlow = 5f; // m/s: a vehicle in the bus lane slower than this blocks it

        /// <summary>Index of the bus lane in the carriageway, the one nearest the kerb; -1 if there is none.</summary>
        private int BusLane(Cw cw)
        {
            if (cw.TwoWay || cw.Lanes.Length < 2) return -1;
            for (int k = cw.Lanes.Length - 1; k >= 0; k--)
                if (m_LkCarLane.TryGetComponent(cw.Lanes[k], out var l) && (l.m_Flags & Game.Net.CarLaneFlags.PublicOnly) != 0) return k;
            return -1;
        }

        /// <summary>Nothing slow on <paramref name="lane"/>; with <paramref name="e"/>, only the next <paramref name="window"/> metres ahead of it count.</summary>
        private bool BusLaneClear(Entity lane, Entity e, float window)
        {
            if (!m_LkObjects.TryGetBuffer(lane, out var objects)) return true;
            for (int i = 0; i < objects.Length; i++)
            {
                var car = Tractor(objects[i].m_LaneObject);
                if (car == e || !m_LkCar.HasComponent(car) || Speed(car) >= BusLaneSlow) continue;
                if (e == Entity.Null || Along(e, car) is float along && along > 0f && along <= window) return false;
            }
            return true;
        }

        /// <summary>Every frame. True: driving in (or changing into) the bus lane, nothing else is tried.</summary>
        private bool DriveBusLane(Entity e, EvState st, ref CarCurrentLane lane, float speed)
        {
            if (!UseV2 || m_Frame < st.BusLaneRetry) return st.InBusLane = false;
            if (!m_LkEdgeLane.HasComponent(lane.m_Lane)) return st.InBusLane; // in a junction: as on the road before it
            var cw = GetCw(lane.m_Lane);
            int at = cw == null ? -1 : Array.IndexOf(cw.Lanes, lane.m_Lane), bus = at < 0 ? -1 : BusLane(cw);
            bool scan = m_Turn, was = st.InBusLane;
            if (bus < 0) st.InBusLane = false;
            else if (scan) st.InBusLane = BusLanePossible(e, st, lane, cw, at, bus, speed);
            if (st.InBusLane != was)
            {
                Log.Debug($"vehicle={e.Index} {(st.InBusLane ? "takes the bus lane" : "bus lane ended")} lane={lane.m_Lane.Index}");
                ReleasePins(e, st, ref lane); // of the left lane before, or of the bus lane now left
                if (was) st.BusLaneRetry = m_Frame + LeftRetryFrames;
            }
            if (!st.InBusLane) return false;
            st.Left = false;
            st.RouteLane = Entity.Null; // no merging back: this lane leads on
            if (KeepsChanging(e, st, ref lane)) return true;
            if (at != bus)
            {
                if (scan) StepTo(e, st, ref lane, cw.Lanes[at + (bus > at ? 1 : -1)], "bus lane");
                return true;
            }
            if (st.Pinned.Add(lane.m_Lane)) lane.m_LaneFlags |= CarLaneFlags.UpdateOptimalLane;
            lane.m_LaneFlags |= CarLaneFlags.FixedLane;
            if (RemainingDistance(lane) < RetargetDistance) RetargetJunction(e, st, lane);
            return true;
        }

        private bool BusLanePossible(Entity e, EvState st, CarCurrentLane lane, Cw cw, int at, int bus, float speed)
        {
            if (lane.m_CurvePosition.z < lane.m_CurvePosition.x || NearOwnBuilding(e) || !NextRoad(e, out _, out _, out _)) return false;
            if (at != bus && RemainingDistance(lane) < RetargetDistance) return false; // no change that close to the junction
            // Our turn has to leave from the bus lane, or there has to be room to get over to it.
            if (cw.Highway)
            {
                int exit = ExitAhead(e, st, lane, cw, bus);
                if (exit >= 0 && exit != bus) return false;
            }
            else
            {
                int exit = ExitLaneCached(e, st, lane, cw, bus);
                if (exit < 0 || exit != bus && RemainingDistance(lane) < LateExit(math.abs(exit - bus), speed) + RetargetDistance) return false;
            }

            float window = math.clamp(speed * 7f, 100f, GapScan), d = 0f;
            foreach (var (segment, from, to) in RouteAhead(e, lane))
            {
                if (d >= window) break;
                var on = GetCw(segment);
                int k = on == null ? -1 : BusLane(on);
                if (k < 0) return d >= LeftClose; // ends right ahead: not worth it
                if (!BusLaneClear(on.Lanes[k], e, window)) return false;
                d += m_LkCurve[segment].m_Length * (to - from);
            }
            return true;
        }
    }
}
