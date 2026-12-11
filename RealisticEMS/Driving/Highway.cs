using Game.Common;
using Game.Net;
using Game.Vehicles;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using CarLaneFlags = Game.Vehicles.CarLaneFlags;

namespace RealisticEMS
{
    /// <summary>
    /// The emergency vehicle in the Rettungsgasse, on highways and normal roads (any lane count, also one lane each
    /// way: both directions to their kerb, the vehicle on the centre line). The corridor
    /// layout and opening live in Corridor.cs; here the vehicle opens it along its route, drives its line, stops the
    /// cars around it and passes through them.
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        private const float JunctionHoldDistance = 40f; // junction traffic stops once a vehicle in the gap is this close

        private readonly List<(Entity car, float along, bool ramp)> m_GapCars = new List<(Entity, float, bool)>();
        private readonly HashSet<Entity> m_GapDone = new HashSet<Entity>();

        /// <summary>
        /// Slow traffic on the route ahead opens its carriageways (whole carriageway, not single cars). With slow cars
        /// within braking distance the vehicle goes into gap mode: it drives the corridor line on its real lane
        /// (KeepGapLane, HighwayExit.cs), cars around it stop (except at highway exits and entries), cars on its way
        /// leave its lane lists (PassThrough), junction traffic waits. ~50 km/h once the corridor has formed, ~30 before.
        /// Returns true while in gap mode (then nothing else is tried).
        /// </summary>
        // ponytail: the route scan runs every 4th frame per vehicle (vanilla re-plans each car only every 16th); hidden
        // cars are kept out in between by CorridorPreNavSystem.
        private bool DriveGap(Entity e, EvState st, ref CarCurrentLane lane)
        {
            bool scan = ((e.Index + m_Frame) & 3) == 0;
            if (!scan && !st.InGap) return false;
            var em = EntityManager;
            float tail = VehicleLength(e), speed = Speed(e);
            float brake = speed * speed / (2f * Braking(e));
            float reach = math.max(GapNear, brake + 30f), enter = math.max(GapEnter, brake + 30f);
            // Fire engines use the same Rettungsgasse as everyone (it is sized for a truck, CorridorVehicleWidth).
            // ponytail: the old kerb layout (Corridor.KerbLayout, OpenKerb) is no longer started; delete it if nobody misses it.
            const bool kerb = false;
            if (scan)
            {
                ScanRoute(e, st, lane, tail, reach, enter, kerb);
                foreach (var c in m_GapCars) if (IsBus(c.car)) st.Buses.Add(c.car);
            }
            // Kept here, not read from the lane lists: a bus being passed is hidden from those.
            st.Buses.RemoveWhere(b => !IsCivilian(b) || Along(e, b) > BusAhead || Along(e, b) < -((tail + VehicleLength(b)) * 0.5f + 2f));
            if (st.GapGrace <= 0) return false;
            bool onEdge = em.HasComponent<EdgeLane>(lane.m_Lane);
            if (!st.InGap && (!onEdge || NearOwnBuilding(e))) return false; // a gap starts on a segment, never at the own station

            bool formed = false;
            Entity junction = Entity.Null;
            if (onEdge)
            {
                var cw = GetCw(lane.m_Lane);
                if (cw == null) return false;
                if (PassBusOncoming(e, st, lane, cw)) return false;
                // Stays open behind the vehicle for the rest of a convoy.
                if (kerb && !cw.Highway) OpenKerb(cw); else Activate(cw, JamHoldFrames);
                formed = m_Frame - cw.Since(m_Frame) >= FormedFrames;
                KeepGapLane(e, st, ref lane, cw);
                var node = NextNodeLane(e);
                if (node != Entity.Null && RemainingDistance(lane) < JunctionHoldDistance) junction = node;
                // One lane in town without its own oncoming partner (one-way, or 1 + 2 lanes): oncoming traffic still stops.
                if (scan && !cw.Highway && !cw.TwoWay && cw.Lanes.Length == 1 && cw.Opposite == Entity.Null) YieldOncoming(e, lane);
            }
            else junction = lane.m_Lane; // in the junction between two jammed segments

            if (scan)
            {
                if (junction != Entity.Null) HoldJunction(e, junction);
                foreach (var c in m_GapCars)
                    if (!c.ramp && c.along >= -(tail + Behind) && c.along <= reach) Hold(c.car, e); // a stopped car at a ramp blocks it
                PassThrough(e, lane, reach);
            }
            ForceThrough(e, st, ref lane);
            CapSpeed(e, formed ? GapSpeedFormed : GapSpeed);
            return true;
        }

        private const float BusAhead = 40f; // a bus this close ahead moves the vehicle's line

        /// <summary>One lane in our direction and a bus in it: no gap past it, the oncoming overtake (SingleLane) takes over. If that fails: gap mode again.</summary>
        private bool PassBusOncoming(Entity e, EvState st, CarCurrentLane lane, Cw cw)
        {
            if (!Mod.Setting.OncomingOvertake || (!cw.TwoWay && cw.Lanes.Length > 1)) return false;
            foreach (var b in st.Buses)
                if (EntityManager.GetComponentData<CarCurrentLane>(b).m_Lane == lane.m_Lane
                    && (st.Oncoming != null || (m_Frame >= st.OncomingRetryFrame && Along(e, b) > 0f))) return true;
            return false;
        }

        /// <summary>The vehicle's line (from the centre of lane <paramref name="at"/>) moved onto the lane beside a stopped bus.</summary>
        // ponytail: never leaves the carriageway; buses side by side in all lanes are driven through as before.
        private float AroundBuses(Entity e, EvState st, Cw cw, int at, float target)
        {
            if (st.Buses.Count == 0) return target;
            // Lane k's centre seen from lane at; the two lanes of a two-way road have mirrored frames.
            float Centre(int k) => k == at ? 0f : cw.TwoWay ? cw.Ev[at] + cw.Ev[k] : cw.Ev[at] - cw.Ev[k];
            var centres = new List<float>();
            float width = 0f;
            foreach (var b in st.Buses)
            {
                var l = EntityManager.GetComponentData<CarCurrentLane>(b).m_Lane;
                var on = GetCw(l);
                // On the next segment: the same lane number, when the road continues alike.
                if (on == null || (on != cw && (cw.TwoWay || on.TwoWay || on.Lanes.Length != cw.Lanes.Length))) continue;
                int k = System.Array.IndexOf(on.Lanes, l);
                if (k < 0) continue;
                centres.Add(Centre(k));
                width = math.max(width, VehicleWidth(b));
            }
            float min = 0f, max = 0f;
            for (int k = 0; k < cw.Lanes.Length; k++) { min = math.min(min, Centre(k)); max = math.max(max, Centre(k)); }
            return ClearLine(target, centres, (width + VehicleWidth(e)) * 0.5f + Gap, min - 0.75f, max + 0.75f);
        }

        /// <summary>The line nearest <paramref name="target"/> within min..max at least <paramref name="need"/> from every bus; the target itself if there is none.</summary>
        private static float ClearLine(float target, List<float> buses, float need, float min, float max)
        {
            bool Clear(float x) => !buses.Exists(b => math.abs(x - b) < need - 0.01f);
            if (Clear(target)) return target;
            float best = float.MaxValue;
            foreach (var b in buses)
                foreach (var x in new[] { b - need, b + need })
                    if (x >= min && x <= max && Clear(x) && math.abs(x - target) < math.abs(best - target)) best = x;
            return best == float.MaxValue ? target : best;
        }

        /// <summary>
        /// Slow cars on the route ahead: their carriageways open, cars in the window go to m_GapCars, and a slow one
        /// within <paramref name="enter"/> metres keeps the vehicle in gap mode (GapGrace).
        /// </summary>
        private void ScanRoute(Entity e, EvState st, CarCurrentLane lane, float tail, float reach, float enter, bool kerb)
        {
            m_GapCars.Clear();
            m_GapDone.Clear();
            bool near = false;
            foreach (var (segment, from, to) in RouteAhead(e, lane))
            {
                var cw = GetCw(segment);
                if (cw == null) continue; // pedestrian street, alley: old squeeze (NormalRoad.cs)
                bool fire = kerb && !cw.Highway;
                bool slow = ScanCw(e, cw, segment, false, from, to, tail, reach, enter, ref near);
                // Fire engine over the centre line: the oncoming carriageway beside it stops while it passes.
                if (fire && cw.Opposite != Entity.Null && GetCw(cw.Opposite) is Cw opposite && opposite != cw)
                    ScanCw(e, opposite, segment, true, from, to, tail, reach, enter, ref near);
                if (slow) { if (fire) OpenKerb(cw); else Activate(cw, JamHoldFrames); }
            }
            st.GapGrace = near ? GapGraceFrames : st.GapGrace - 4;
        }

        /// <summary>
        /// Cars of one carriageway in the vehicle's window go to m_GapCars. Returns true when a slow one in its own
        /// direction is ahead; oncoming ones (the other lane of a two-way road, or the whole <paramref name="oncomingCw"/>)
        /// are only stopped while the vehicle passes, never open anything.
        /// </summary>
        private bool ScanCw(Entity e, Cw cw, Entity segment, bool oncomingCw, float from, float to, float tail, float reach, float enter, ref bool near)
        {
            var em = EntityManager;
            bool slow = false;
            foreach (var l in cw.Lanes)
            {
                if (!em.HasBuffer<LaneObject>(l)) continue;
                bool oncoming = oncomingCw || (cw.TwoWay && l != segment);
                var objects = em.GetBuffer<LaneObject>(l, true);
                for (int i = 0; i < objects.Length; i++)
                {
                    var o = objects[i];
                    // ponytail: parallel lanes share the curve parameter only roughly; the from..to window is approximate.
                    if (!oncoming && (o.m_CurvePosition.y < from || o.m_CurvePosition.x > to)) continue;
                    var car = Tractor(o.m_LaneObject);
                    if (car == e || m_GapDone.Contains(car) || !IsCivilian(car)) continue;
                    var cl = em.GetComponentData<CarCurrentLane>(car);
                    if (cl.m_Lane != l && cl.m_ChangeLane != l) continue;
                    float v = Speed(car), along = Along(e, car);
                    bool window = along >= -(tail + Behind) && along <= reach;
                    if (!window && (oncoming || v > GapSlow || along < -tail)) continue; // free-flowing traffic further ahead keeps driving
                    m_GapDone.Add(car);
                    if (!oncoming && v <= GapSlow && along >= -tail) { slow = true; near |= along <= enter; }
                    m_GapCars.Add((car, along, cw.RampZone(o.m_CurvePosition.x)));
                }
            }
            return slow;
        }

        /// <summary>
        /// Standing ~1 s in the gap: the vehicle it brakes for leaves its lane lists for the rest of the pass (a
        /// moving emergency vehicle ahead is followed, that is a convoy). Logs once what it was.
        /// </summary>
        private void Unblock(Entity e, EvState st, ref CarCurrentLane lane, Blocker blocker)
        {
            var em = EntityManager;
            var b = blocker.m_Blocker == Entity.Null ? Entity.Null : Tractor(blocker.m_Blocker);
            if (b == Entity.Null || b == e || !em.HasComponent<Car>(b) || !em.HasComponent<CarCurrentLane>(b)) return;
            if (!IsCivilian(b) && Speed(b) > 0.5f) return;
            if (st.Forced.Add(b)) LogStanding(e, lane, blocker);
            ForceThrough(e, st, ref lane);
        }

        /// <summary>Keeps the vehicles in st.Forced out of the lane lists until the emergency vehicle is past them.</summary>
        private void ForceThrough(Entity e, EvState st, ref CarCurrentLane lane)
        {
            if (st.Forced.Count == 0) return;
            var em = EntityManager;
            float past = VehicleLength(e) * 0.5f + 4f;
            st.Forced.RemoveWhere(b => !em.Exists(b) || em.HasComponent<Deleted>(b) || !em.HasComponent<CarCurrentLane>(b) || Along(e, b) < -past);
            foreach (var b in st.Forced)
            {
                if (IsCivilian(b)) Hold(b, e);
                RemoveFromLanes(b);
                if (em.HasBuffer<LaneObject>(lane.m_Lane)) NetUtils.RemoveLaneObject(em.GetBuffer<LaneObject>(lane.m_Lane), b);
                lane.m_LaneFlags |= CarLaneFlags.IgnoreBlocker;
            }
        }
    }
}
