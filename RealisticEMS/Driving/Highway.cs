using Colossal.Mathematics;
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

        // v2 on a highway with 2+ lanes: traffic keeps rolling beside the vehicle, which passes at motorway speed.
        private const float RollFormed = 39f;      // m/s (~140 km/h): vehicle speed in a formed rolling corridor
        private const float RollForming = 25f;     // m/s (~90 km/h): while it forms
        private const float RollTraffic = 12f;     // m/s (~43 km/h): cars beside the vehicle slow down to this, nobody stops
        private const float FlowShare = 0.8f;      // a car ahead in our lane below this share of the limit opens the corridor
        private const float RoomMade = 0.7f;       // Cw.Progress from which cars count as out of the way
        private const float TownFormedMax = 25f;   // m/s (~90 km/h): v2 in town past a queue at most
        private const float BlueLight = 1.4f;      // v2 in town past a queue: times the road's limit (free road: vanilla allows 2 times)
        private const float TownJunction = 11f;    // m/s (~40 km/h): v2 through a junction with cars ahead
        private bool m_Roll;                       // the vehicle being driven now is in such a corridor

        private static bool RollingCw(Cw cw) => UseV2 && cw != null && cw.Highway && cw.Lanes.Length > 1;

        /// <summary>Cars beside a vehicle in a rolling corridor ease down to RollTraffic (~4 m/s per second), never an emergency stop.</summary>
        private void SlowBeside(Entity car) => CapSpeed(car, math.max(RollTraffic, Speed(car) - 1f));

        /// <summary>
        /// v2: the civilian car our vehicle brakes for has moved aside: its corridor is open and it is not changing lane.
        /// Buses never move aside, but the vehicle's line goes around them. On a junction lane only between two segments of
        /// one road: merging traffic keeps vanilla's right of way.
        /// </summary>
        private bool MadeRoom(Entity car)
        {
            var em = EntityManager;
            if (!IsCivilian(car)) return false;
            var cl = em.GetComponentData<CarCurrentLane>(car);
            if (cl.m_ChangeLane != Entity.Null) return false;
            if (em.HasComponent<EdgeLane>(cl.m_Lane)) return GetCw(cl.m_Lane) is Cw cw && cw.Highway && cw.Progress >= RoomMade;
            return IsHighway(cl.m_Lane) && !IsRampNode(em.GetComponentData<Owner>(cl.m_Lane).m_Owner);
        }

        private readonly List<(Entity car, float along, bool ramp)> m_GapCars = new List<(Entity, float, bool)>();
        private readonly HashSet<Entity> m_GapDone = new HashSet<Entity>();

        /// <summary>
        /// Slow traffic on the route ahead opens its carriageways (whole carriageway, not single cars). With slow cars
        /// within braking distance the vehicle goes into gap mode: it drives the corridor line on its real lane
        /// (KeepGapLane, HighwayExit.cs), cars around it stop (except at highway exits and entries), cars on its way
        /// leave its lane lists (PassThrough), junction traffic waits. ~50 km/h once the corridor has formed, ~30 before.
        /// Returns true while in gap mode (then nothing else is tried).
        /// </summary>
        // ponytail: the route scan runs on the vehicle's turn (SetTurn; vanilla re-plans each car only every 16th frame); hidden
        // cars are kept out in between by CorridorPreNavSystem.
        private bool DriveGap(Entity e, EvState st, ref CarCurrentLane lane)
        {
            bool scan = m_Turn;
            if (!scan && !st.InGap) return false;
            m_Roll = UseV2 && st.Rolling;
            m_PinchCar = Pushing(st) ? Entity.Null : st.PinchCar;
            var em = EntityManager;
            float tail = VehicleLength(e), speed = Speed(e);
            float brake = speed * speed / (2f * Braking(e));
            float reach = math.max(GapNear, brake + 30f), enter = math.max(GapEnter, brake + 30f);
            // Fire engines use the same Rettungsgasse as everyone (it is sized for a truck, CorridorVehicleWidth).
            if (scan)
            {
                long lap = Lap();
                st.OncomingFree = UseV2 && OncomingFree(e, st, lane);
                m_MsNear += Since(lap); lap = Lap();
                ScanRoute(e, st, lane, tail, reach, enter);
                m_MsScan += Since(lap);
                st.CarsAhead = AnyAhead(e, 0f);
                foreach (var c in m_GapCars) if (IsBus(c.car)) st.Buses.Add(c.car);
            }
            // Kept here, not read from the lane lists: a bus being passed is hidden from those.
            DropPassed(e, st.Buses, tail);
            if (st.GapGrace <= 0) { st.Rolling = st.Over = false; st.Near.Clear(); st.PinchCar = m_PinchCar = Entity.Null; return false; }
            bool onEdge = em.HasComponent<EdgeLane>(lane.m_Lane);
            bool waits = st.GivesWay != Entity.Null; // for an oncoming emergency vehicle: its road stays free, also of the cars before it
            if (!st.InGap && (!onEdge || NearOwnBuilding(e))) return false; // a gap starts on a segment, never at the own station

            bool formed = false;
            Entity junction = Entity.Null;
            if (onEdge)
            {
                var cw = GetCw(lane.m_Lane);
                if (cw == null) return false;
                m_Roll = st.Rolling = RollingCw(cw);
                if (!(st.OncomingFree && st.Oncoming == null) && PassBusOncoming(e, st, lane, cw)) return false;
                // Stays open behind the vehicle for the rest of a convoy.
                Activate(cw, JamHoldFrames);
                NeedSide(cw, lane.m_Lane, own: true, JamHoldFrames);
                formed = m_NoHide ? cw.Progress >= RoomMade && st.AheadFormed : m_Frame - cw.ActiveSince >= FormedFrames;
                if (scan && UseV2) { long lapN = Lap(); UpdateNear(e, st, lane, cw, tail); MoveOn(e, st, lane, cw, tail); m_MsNear += Since(lapN); }
                long lapK = Lap();
                KeepGapLane(e, st, ref lane, cw);
                m_MsKeep += Since(lapK);
                if (scan)
                {
                    st.Crosses = !UseV2 || OverCentre(e, st, lane, cw);
                    if (st.Crosses || waits) NeedSide(cw, lane.m_Lane, own: false, SideFrames);
                }
                // v2: slower only for someone who is really still in the way, not for time since the corridor opened.
                if (UseV2 && (!st.CarsAhead || (!m_NoHide && st.LineLane == lane.m_Lane && !st.LineBlocked))) formed = true;
                // On the free oncoming lane nobody has to make room first.
                if (st.OncomingFree && st.LineLane == lane.m_Lane && LateralFrom(lane.m_Lane, e, out float x) && math.abs(x - st.Line) < 0.7f) formed = true;
                var node = NextNodeLane(e);
                if (node != Entity.Null && RemainingDistance(lane) < JunctionHoldDistance) junction = node;
                // One lane in town without its own oncoming partner (one-way, or 1 + 2 lanes): oncoming traffic still stops.
                if (scan && st.Crosses && !waits && !cw.Highway && !cw.TwoWay && cw.Lanes.Length == 1 && cw.Opposite == Entity.Null) YieldOncoming(e, lane);
            }
            else
            {
                junction = lane.m_Lane; formed = m_Roll && st.AheadFormed || UseV2 && !st.CarsAhead; // in the junction between two jammed segments
                if (UseV2 && !IsHighway(lane.m_Lane)) KeepJunctionLine(e, st, ref lane, tail);
                else if (UseV2 && RampAhead(e) is Cw ramp && (!st.Rolling || ramp.Active(m_Frame)))
                {
                    // Into or along a one-lane ramp: stays on the ramp's line, else it swung to the middle and out again at every joint.
                    if (scan) foreach (var c in m_GapCars) if (c.along <= LineAhead(e)) st.Near.Add(c.car);
                    KeepJunctionLine(e, st, ref lane, tail, ramp.EvTarget(0, 0f));
                }
                // Two buses side by side right behind the junction: the one ahead of us has to drive on here too.
                if (scan)
                {
                    st.PinchCar = m_PinchCar = Entity.Null;
                    if (UseV2 && !Pushing(st) && m_Route.Count > 0 && GetCw(m_Route[0].lane) is Cw next && next.TwoWay)
                    {
                        m_PinchNear.Clear();
                        foreach (var c in m_GapCars) if (c.along <= BusAhead) m_PinchNear.Add(c.car);
                        FindPinch(e, st, m_Route[0].lane, m_PinchNear);
                    }
                }
            }

            // v2 on a highway: no junction to clear, only ramps joining; stopping everyone before them made new jams.
            if (m_Roll && junction != Entity.Null && IsHighway(junction)) junction = Entity.Null;
            if (UseV2 && junction != Entity.Null && IsRoundabout(junction)) junction = Entity.Null; // HoldRing
            if (scan)
            {
                long lap = Lap();
                if (junction != Entity.Null && !waits) HoldJunction(e, junction, all: !UseV2 || st.Crosses);
                m_MsJunction += Since(lap); lap = Lap();
                m_CarsSum += m_GapCars.Count;
                foreach (var c in m_GapCars)
                {
                    if (c.ramp || c.along < -(tail + Behind) || c.along > reach) continue; // a stopped car at a ramp blocks it
                    if (UseV2 && !st.Crosses && !SameWay(e, c.car)) continue; // we stay on our side: none of their business
                    if (waits && !SameWay(e, c.car)) { m_LetGo[c.car] = m_Frame; m_Held.Remove(c.car); m_ParkAside.Remove(c.car); continue; } // drives on past us, the other vehicle behind it
                    if (Pinched(e, c.car)) { m_LetGo[c.car] = m_Frame; m_Held.Remove(c.car); m_ParkAside.Remove(c.car); continue; } // has to get past the bus first
                    if (Clearing(st, c.car)) { m_Held.Remove(c.car); m_ParkAside.Remove(c.car); continue; } // its trailer still stands in the junction
                    if (m_Roll && c.along > 0f) SettleLaneChange(c.car);
                    if (!m_Roll) Hold(c.car, e);
                    else if (c.along > 0f) SlowBeside(c.car); // rolls on; behind us nobody has to wait
                }
                m_MsCars += Since(lap); lap = Lap();
                PassThrough(e, lane, reach);
                m_MsPass += Since(lap);
            }
            if (st.Forced.Count > 0) ForceThrough(e, st, ref lane); // asked here: its lambda costs memory on every call
            float formedCap = GapSpeedFormed, formingCap = GapSpeed;
            if (UseV2 && !m_Roll)
            {
                if (!st.Over && m_LkCarLane.TryGetComponent(lane.m_Lane, out var road)) formedCap = TownSpeed(road.m_SpeedLimit);
                if (!onEdge) formingCap = TownJunction;
            }
            st.GapCap = m_Roll ? (formed ? RollFormed : RollForming) : formed ? formedCap : formingCap;
            CapSpeed(e, st.GapCap);
            if (!m_Roll) CapSpeed(e, st.SideCap);
            if (st.ConvoyCar != Entity.Null && InConvoy(e, st, st.ConvoyCar)) CapSpeed(e, ApproachSpeed(ConvoyRoom(e, st.ConvoyCar), Speed(st.ConvoyCar), Braking(e)));
            return true;
        }

        private static float TownSpeed(float limit) => math.clamp(limit * BlueLight, GapSpeedFormed, TownFormedMax);

        // Loops, no lambdas: those run for every vehicle in every step, and the memory they leave behind is cleaned up in ~20 ms hitches.
        /// <summary>A scanned car going our way, more than <paramref name="from"/> metres ahead.</summary>
        private bool AnyAhead(Entity e, float from)
        {
            foreach (var c in m_GapCars) if (c.along > from && SameWay(e, c.car)) return true;
            return false;
        }

        /// <summary>Forgets the cars that are passed, far ahead or gone.</summary>
        private void DropPassed(Entity e, HashSet<Entity> cars, float tail)
        {
            if (cars.Count == 0) return;
            m_Keys.Clear();
            foreach (var c in cars) if (!IsCivilian(c) || Along(e, c) > LineAhead(e) || Along(e, c) < -((tail + VehicleLength(c)) * 0.5f + 2f)) m_Keys.Add(c);
            foreach (var c in m_Keys) cars.Remove(c);
        }

        private const int SideFrames = 60; // ~1 s, asked for again every 4 frames

        /// <summary>Two-way road: the cars of the lane <paramref name="lane"/> (or, not <paramref name="own"/>, of the oncoming one) have to move aside.</summary>
        private void NeedSide(Cw cw, Entity lane, bool own, int frames)
        {
            if (!cw.TwoWay) return;
            int k = (cw.Lanes[0] == lane) == own ? 0 : 1;
            cw.LaneUntil[k] = math.max(cw.LaneUntil[k], m_Frame + frames);
        }

        // ---- v2: other emergency vehicles, buses and lane changers in the corridor ----

        private Entity m_PinchCar; // EvState.PinchCar of the vehicle being driven now

        private const int PushAfter = 180; // ~3 s standing behind another emergency vehicle or a car beside a bus

        private bool Pushing(EvState st) => m_Frame < st.PushUntil;

        private bool SameWay(Entity a, Entity b) =>
            m_LkTransform.TryGetComponent(a, out var x) && m_LkTransform.TryGetComponent(b, out var y) && math.dot(math.forward(x.m_Rotation), math.forward(y.m_Rotation)) > 0f;

        /// <summary>Metres <paramref name="other"/> is ahead of <paramref name="e"/>, seen the same by both: of two side by side at an angle exactly one is ahead.</summary>
        private float Lead(Entity e, Entity other) => (Along(e, other) - Along(other, e)) * 0.5f;

        /// <summary>Free metres to a vehicle ahead, less a standstill distance; negative while they overlap lengthwise.</summary>
        private float ConvoyRoom(Entity e, Entity other) => Lead(e, other) - (VehicleLength(e) + VehicleLength(other)) * 0.5f - 3f;

        /// <summary>
        /// v2: <paramref name="other"/> drives with lights our way, ahead of us, onto the same line: we follow it, also when
        /// it stands. Everyone in a corridor heads for one line, so passing it means driving into it. Not one that has arrived at its call.
        /// </summary>
        private bool InConvoy(Entity e, EvState st, Entity other) =>
            UseV2 && !Pushing(st) && m_State.TryGetValue(other, out var ahead) && !ahead.Arrived && m_LkMoving.HasComponent(other) && m_LkCurrent.HasComponent(other)
            && !IsCivilian(other) && SameWay(e, other) && Lead(e, other) > 0f;

        private const float FollowRange = 60f; // free metres to the leader; further behind the cars may have closed the corridor again

        /// <summary>
        /// v2: the ambulance a doctor car escorts (or the other way round, whoever is ahead), close ahead of us. Both have one
        /// route, so everything beyond it is its work: RouteAhead ends there, and we look around less often (SetTurn).
        /// </summary>
        private Entity FindLeader(Entity e, EvState st) =>
            UseV2 && NefDispatchSystem.Partner.TryGetValue(e, out var other) && InConvoy(e, st, other) && ConvoyRoom(e, other) < FollowRange ? other : Entity.Null;

        private bool LeaderInGap(EvState st) => m_State.TryGetValue(st.Leader, out var leader) && leader.InGap;

        /// <summary>
        /// v2: the car that has to drive on (EvState.PinchCar: beside an oncoming bus, or in our line) or one ahead that keeps it
        /// from doing so. Not everyone ahead: cars standing aside in other lanes drove off too, back into our way.
        /// </summary>
        private bool Pinched(Entity e, Entity car) =>
            m_PinchCar != Entity.Null && IsCivilian(m_PinchCar) && !StandsForGood(car) && SameWay(e, car) && Along(e, car) >= Along(e, m_PinchCar) - 0.5f
            && (car == m_PinchCar || InWayOf(m_PinchCar, car));

        /// <summary><paramref name="car"/> is on the lanes <paramref name="behind"/> drives next, or is what it brakes for.</summary>
        private bool InWayOf(Entity behind, Entity car)
        {
            if (!m_LkCurrent.TryGetComponent(behind, out var from) || !m_LkCurrent.TryGetComponent(car, out var on)) return false;
            bool On(Entity lane) => lane != Entity.Null && (on.m_Lane == lane || on.m_ChangeLane == lane);
            if (On(from.m_Lane) || On(from.m_ChangeLane)) return true;
            if (m_LkNav.TryGetBuffer(behind, out var nav))
                for (int i = 0; i < nav.Length; i++) if (On(nav[i].m_Lane)) return true;
            return EntityManager.HasComponent<Blocker>(behind) && EntityManager.GetComponentData<Blocker>(behind).m_Blocker is Entity b && b != Entity.Null && Tractor(b) == car;
        }

        /// <summary>
        /// Stopped by its own work, a unit at its call for example: it does not drive on however long we wait for it. Vehicles in
        /// traffic keep Moving, also at a standstill. Buses drive on after their stop.
        /// </summary>
        private bool StandsForGood(Entity car) => !m_LkMoving.HasComponent(car) && !IsBus(car);

        private const int JunctionWait = 60; // ~1 s

        /// <summary>
        /// v2, town: a car with its front or its trailer inside a real junction drives on until it is out, and we brake for it
        /// like for any car. Stopped there it stood across our way, and we drove into it.
        /// </summary>
        private bool Clearing(EvState st, Entity car)
        {
            if (!UseV2 || !IsCivilian(car) || StandsForGood(car)) return false;
            if (InRing(car)) return true; // always: a car stopped in a roundabout stops all of it
            if (m_NoHide || m_Frame < st.JunctionPush) return false;
            if (InJunction(m_LkCurrent[car].m_Lane)) return true;
            if (!m_LkLayout.TryGetBuffer(car, out var layout)) return false;
            for (int i = 0; i < layout.Length; i++)
                if (m_LkTrailerLane.TryGetComponent(layout[i].m_Vehicle, out var trailer) && InJunction(trailer.m_Lane)) return true;
            return false;
        }

        private bool IsUTurn(Entity lane) =>
            m_LkCarLane.TryGetComponent(lane, out var cl)
            && (cl.m_Flags & (Game.Net.CarLaneFlags.UTurnLeft | Game.Net.CarLaneFlags.UTurnRight)) != 0;

        /// <summary>v2: the vehicle or its trailer (articulated bus) is in a U-turn or a roundabout. Never stopped there: it stands across the whole road, or stops the whole ring.</summary>
        private bool Turning(Entity car)
        {
            if (!UseV2 || !m_LkCurrent.TryGetComponent(car, out var cl)) return false;
            if (IsUTurn(cl.m_Lane) || InRing(car)) return true;
            if (!m_LkLayout.TryGetBuffer(car, out var layout)) return false;
            for (int i = 0; i < layout.Length; i++)
                if (m_LkTrailerLane.TryGetComponent(layout[i].m_Vehicle, out var trailer) && IsUTurn(trailer.m_Lane)) return true;
            return false;
        }

        /// <summary>Lane of a node where three or more roads meet, or a U-turn; two segments of one road joining is no junction.</summary>
        private bool InJunction(Entity lane)
        {
            var em = EntityManager;
            if (lane == Entity.Null || m_LkEdgeLane.HasComponent(lane) || !m_LkOwner.TryGetComponent(lane, out var owner)) return false;
            if (IsUTurn(lane)) return true;
            var node = owner.m_Owner;
            return em.HasBuffer<ConnectedEdge>(node) && em.GetBuffer<ConnectedEdge>(node, true).Length > 2;
        }

        /// <summary>Lateral position (traffic frame, metres) of a vehicle from the centre of <paramref name="lane"/>; false beyond its ends.</summary>
        private bool LateralFrom(Entity lane, Entity car, out float lateral)
        {
            lateral = 0f;
            if (!m_LkTransform.TryGetComponent(car, out var tr) || !m_LkCurve.TryGetComponent(lane, out var curve)) return false;
            var bez = curve.m_Bezier;
            Nearest(bez, tr.m_Position, out float t);
            lateral = math.dot(tr.m_Position.xz - MathUtils.Position(bez, t).xz, MathUtils.Right(math.normalizesafe(MathUtils.Tangent(bez, t).xz))) * m_Side;
            return t > 0f && t < 1f;
        }

        /// <summary>Town and one-lane highway ramps: remembers the vehicles close by (passed ones leave the lane lists), then the line between them and a bus blocking the gap.</summary>
        private void UpdateNear(Entity e, EvState st, CarCurrentLane lane, Cw cw, float tail)
        {
            st.LineLane = Entity.Null;
            bool wasOver = st.Over;
            st.Over = false;
            st.SideCap = float.MaxValue;
            st.LineBlocked = false;
            st.PinchCar = m_PinchCar = Entity.Null;
            int at = System.Array.IndexOf(cw.Lanes, lane.m_Lane);
            if (cw.Highway && cw.Lanes.Length > 1 || at < 0 || lane.m_CurvePosition.z < lane.m_CurvePosition.x) { st.Near.Clear(); return; }
            foreach (var c in m_GapCars) if (c.along <= LineAhead(e)) st.Near.Add(c.car);
            // The car in front may stand in the junction already; the scan only sees segments.
            var front = Tractor(EntityManager.GetComponentData<Blocker>(e).m_Blocker);
            if (front != Entity.Null && IsCivilian(front) && SameWay(e, front) && Along(e, front) > 0f) st.Near.Add(front);
            DropPassed(e, st.Near, tail);
            bool waits = st.GivesWay != Entity.Null;
            if (st.Meets != Entity.Null) st.Near.Add(st.Meets); // stands at the centre line for us: the line keeps clear of it as of a bus

            float own = VehicleWidth(e);
            m_Beside.Clear();
            foreach (var c in st.Near)
                if (Along(e, c) < (waits ? (tail + VehicleLength(c)) * 0.5f + 1f : LineAhead(e) * 0.625f) && BesideAt(e, lane.m_Lane, c, out float x)) m_Beside.Add((x, (own + VehicleWidth(c)) * 0.5f + 0.2f));
            float min = float.MaxValue, max = float.MinValue; // the carriageway, on a two-way road with the oncoming lane
            for (int k = 0; k < cw.Lanes.Length; k++)
            {
                float centre = k == at ? 0f : cw.TwoWay ? cw.Ev[at] + cw.Ev[k] : cw.Ev[at] - cw.Ev[k], half = math.max(0f, (cw.Width[k] - own) * 0.5f);
                min = math.min(min, centre - half); max = math.max(max, centre + half);
            }
            min -= cw.RoomLeft;
            if (st.Meets != Entity.Null) max = math.max(max, KerbLine(e, lane));
            float target = AroundBuses(e, st, cw, at, cw.EvTarget(at, lane.m_CurvePosition.x));
            // All the way over: the oncoming lane's centre. Once there it stays until nobody is ahead in reach, or it swung
            // back in and out again between two cars of the queue.
            bool over = false;
            if (st.OncomingFree && !waits && cw.TwoWay && RemainingDistance(lane) > OvertakeEnd)
            {
                foreach (var c in st.Near) over |= SameWay(e, c);
                if (wasOver && !over) over = AnyAhead(e, 0f);
            }
            st.Over = over;
            if (over) target = cw.Ev[at] + cw.Ev[1 - at];
            // Nobody left to pass: back to our own side, oncoming traffic is free again.
            else if (waits || cw.TwoWay && !AnyAhead(e, -tail)) target = 0f; // waiting: in as far as the cars beside us allow
            st.Line = BestLine(target, m_Beside, min, max);
            st.LineLane = lane.m_Lane;
            // Not far enough over yet for a car the line does clear: walking pace (it then slides over) before reaching it.
            LateralFrom(lane.m_Lane, e, out float me);
            foreach (var c in st.Near)
            {
                if (!BesideAt(e, lane.m_Lane, c, out float x)) continue;
                float touch = (own + VehicleWidth(c)) * 0.5f, along = Along(e, c), lengths = (tail + VehicleLength(c)) * 0.5f;
                st.LineBlocked |= along > -lengths && math.abs(x - st.Line) < touch - 0.1f;
                if (along > -lengths && math.abs(x - st.Line) >= touch) st.SideCap = math.min(st.SideCap, SideSpeed(touch - math.abs(x - me), along - lengths, Speed(e), Braking(e)));
            }

            if (cw.TwoWay && !Pushing(st)) FindPinch(e, st, lane.m_Lane, st.Near);
        }

        /// <summary>
        /// Speed limit towards a car the line clears but the vehicle does not yet: <paramref name="missing"/> metres sideways,
        /// <paramref name="room"/> metres until it is beside it. None when it gets over in time on the way; else the less is
        /// missing, the faster it may still go.
        /// </summary>
        private static float SideSpeed(float missing, float room, float speed, float braking)
        {
            if (missing <= 0f || room > 0f && missing <= SideRate * room / math.max(1f, speed)) return float.MaxValue;
            float beside = missing < 0.3f ? 5f : missing < 0.8f ? 3f : 1.2f;
            return math.max(beside, ApproachSpeed(room - 1f, beside, braking));
        }

        private const float SideRate = 1f; // m/s sideways while driving, on average (LateralStep is ~2)

        /// <summary>v2: <paramref name="car"/> goes our way on this road and neither we nor our line touch it.</summary>
        private bool ClearBeside(Entity e, EvState st, CarCurrentLane lane, Entity car)
        {
            if (st.LineLane != lane.m_Lane || !IsCivilian(car) || !SameWay(e, car) || !m_LkEdgeLane.HasComponent(m_LkCurrent[car].m_Lane)) return false;
            if (!LateralFrom(lane.m_Lane, car, out float x) || !LateralFrom(lane.m_Lane, e, out float me)) return false;
            float touch = (VehicleWidth(e) + VehicleWidth(car)) * 0.5f;
            return math.abs(x - me) >= touch && math.abs(x - st.Line) >= touch;
        }

        private readonly HashSet<Entity> m_PinchNear = new HashSet<Entity>();

        /// <summary>The nearest vehicle ahead on <paramref name="lane"/> beside an oncoming bus (or emergency vehicle waiting for us) with no room for us between them (PinchCar).</summary>
        private void FindPinch(Entity e, EvState st, Entity lane, HashSet<Entity> near)
        {
            float own = VehicleWidth(e);
            foreach (var bus in near)
            {
                if (!IsBus(bus) && IsCivilian(bus) || SameWay(e, bus) || !LateralFrom(lane, bus, out float bx)) continue;
                foreach (var c in near)
                {
                    float along = Along(e, c);
                    if (along <= 0f || StandsForGood(c) || !SameWay(e, c) || (st.PinchCar != Entity.Null && along >= Along(e, st.PinchCar))) continue;
                    if (math.abs(along - Along(e, bus)) > (VehicleLength(c) + VehicleLength(bus)) * 0.5f + 1f || !LateralFrom(lane, c, out float cx)) continue;
                    if (cx - bx - (VehicleWidth(c) + VehicleWidth(bus)) * 0.5f < own + 0.2f) st.PinchCar = c;
                }
            }
            m_PinchCar = st.PinchCar;
        }

        /// <summary>LateralFrom, also for a car just past the end of <paramref name="lane"/> or before its start that points our way.</summary>
        private bool BesideAt(Entity e, Entity lane, Entity car, out float lateral) =>
            LateralFrom(lane, car, out lateral) || (math.abs(Along(e, car)) < 20f && m_LkTransform.TryGetComponent(car, out var c) && m_LkTransform.TryGetComponent(e, out var v)
                && math.dot(math.forward(c.m_Rotation), math.forward(v.m_Rotation)) > 0.85f);

        /// <summary>
        /// v2, town: vanilla counts the vehicle as in the junction once its nose is there. It stays out beside the queue until
        /// its tail is past the first cars, instead of cutting in through them, then goes back to its lane.
        /// </summary>
        private void KeepJunctionLine(Entity e, EvState st, ref CarCurrentLane lane, float tail, float target = 0f)
        {
            if (lane.m_ChangeLane != Entity.Null || lane.m_CurvePosition.z < lane.m_CurvePosition.x) return;
            st.SideCap = float.MaxValue;
            float own = VehicleWidth(e);
            m_Beside.Clear();
            foreach (var c in st.Near)
                if (IsCivilian(c) && math.abs(Along(e, c)) < (tail + VehicleLength(c)) * 0.5f + 2f && BesideAt(e, lane.m_Lane, c, out float x)) m_Beside.Add((x, (own + VehicleWidth(c)) * 0.5f + 0.2f));
            float width = math.max(3f, LaneWidth(lane.m_Lane));
            SetLateral(e, ref lane, BestLine(target, m_Beside, -width, 0.5f), slide: Speed(e) < 1.5f);
        }

        /// <summary>The next segment on the route if it is a one-lane highway ramp, else Null.</summary>
        private Cw RampAhead(Entity e)
        {
            if (!m_LkNav.TryGetBuffer(e, out var nav)) return null;
            for (int i = 0; i < nav.Length; i++)
                if (m_LkEdgeLane.HasComponent(nav[i].m_Lane)) return GetCw(nav[i].m_Lane) is Cw cw && cw.Highway && cw.Lanes.Length == 1 ? cw : null;
            return null;
        }

        private const float OvertakeView = 120f; // metres of the oncoming lane that have to be free
        private const float OverView = 80f;      // the same once it is over there: no turning back for a car that just came into view
        private const float OvertakeEnd = 30f;   // back to the centre line this far before the junction

        /// <summary>v2, one lane each way: the oncoming lane beside us is free for OvertakeView metres (OverView once out there), its junction too when that is closer.</summary>
        private bool OncomingFree(Entity e, EvState st, CarCurrentLane lane)
        {
            var em = EntityManager;
            if (!em.HasComponent<EdgeLane>(lane.m_Lane) || lane.m_CurvePosition.z < lane.m_CurvePosition.x || !(GetCw(lane.m_Lane) is Cw cw) || !cw.TwoWay) return false;
            var other = cw.Lanes[cw.Lanes[0] == lane.m_Lane ? 1 : 0];
            if (st.Beside == null || st.Beside.Oncoming != other) st.Beside = new OncomingPass { Own = lane.m_Lane, Oncoming = other, Entries = OncomingEntries(other) };
            if (!em.HasBuffer<LaneObject>(other)) return false;
            float view = st.Over ? OverView : OvertakeView;
            if (RemainingDistance(lane) < view)
                foreach (var (_, feeder) in st.Beside.Entries)
                    if (em.HasBuffer<LaneObject>(feeder) && em.GetBuffer<LaneObject>(feeder, true).Length > 0) return false;
            float length = VehicleLength(e);
            foreach (var o in em.GetBuffer<LaneObject>(other, true))
                if (Along(e, o.m_LaneObject) is float along && along > -length && along < view) return false;
            return true;
        }

        private readonly List<(float at, float need)> m_Beside = new List<(float, float)>();

        /// <summary>The line within min..max that keeps its distance (need) from every vehicle, nearest to <paramref name="target"/>; where none does, the one with the smallest overlap.</summary>
        private static float BestLine(float target, List<(float at, float need)> beside, float min, float max)
        {
            float best = target, bestScore = Score(target);
            for (float x = min; x <= max + 0.01f; x += 0.1f)
            {
                float score = Score(x);
                if (score < bestScore - 0.001f) { best = x; bestScore = score; }
            }
            return best;

            float Score(float x)
            {
                float overlap = 0f;
                foreach (var (at, need) in beside) overlap = math.max(overlap, need - math.abs(x - at));
                return overlap * 100f + math.abs(x - target);
            }
        }

        /// <summary>
        /// v2, highway: a car changing lane in front of us ends up across the corridor when the queue stops. Less than half
        /// over it stays in its lane; further over and slow, the change counts as done. The shift job then moves it aside.
        /// </summary>
        // ponytail: not for vehicles with trailers (each trailer has its own lane entries).
        private void SettleLaneChange(Entity car)
        {
            var em = EntityManager;
            var cl = em.GetComponentData<CarCurrentLane>(car);
            if (cl.m_ChangeLane == Entity.Null || HasTrailer(car) || !em.HasComponent<EdgeLane>(cl.m_Lane) || !em.HasComponent<EdgeLane>(cl.m_ChangeLane)) return;
            if (cl.m_ChangeProgress < 0.5f) VehicleOps.Unlist(em, cl.m_ChangeLane, car); // before the field goes: a stale entry crashes the game
            else if (Speed(car) < 2f)
            {
                VehicleOps.Unlist(em, cl.m_Lane, car);
                cl.m_Lane = cl.m_ChangeLane;
                ReprojectAfterChange(car, ref cl);
                VehicleOps.Relist(em, cl.m_Lane, car, cl.m_CurvePosition.xy);
            }
            else return;
            cl.m_ChangeLane = Entity.Null;
            cl.m_ChangeProgress = 0f;
            em.SetComponentData(car, cl);
        }

        private const float BusAhead = 40f; // a bus this close ahead moves the vehicle's line

        /// <summary>Vehicles this close ahead move the vehicle's line: the faster, the earlier it pulls out. Getting over takes ~3 s; at a fixed distance it had to brake behind the car first.</summary>
        private float LineAhead(Entity e) => UseV2 ? math.clamp(Speed(e) * 3.5f, BusAhead, OverView) : BusAhead;

        /// <summary>One lane in our direction and a bus in it: no gap past it, the oncoming overtake (SingleLane) takes over. If that fails: gap mode again.</summary>
        private bool PassBusOncoming(Entity e, EvState st, CarCurrentLane lane, Cw cw)
        {
            if (!cw.TwoWay && cw.Lanes.Length > 1) return false;
            if (UseV2 && st.Buses.Count > 0 && (st.Roundabout || LeavesRoundabout(OncomingLane(e, lane)))) return false; // no overtake there (StartOncoming)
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
        private void ScanRoute(Entity e, EvState st, CarCurrentLane lane, float tail, float reach, float enter)
        {
            m_GapCars.Clear();
            m_GapDone.Clear();
            bool near = false;
            st.AheadFormed = true;
            st.EvRoom = float.MaxValue; st.EvSpeed = 0f;
            st.ConvoyCar = Entity.Null;
            foreach (var (segment, from, to) in RouteAhead(e, lane))
            {
                var cw = GetCw(segment);
                if (cw == null) continue; // pedestrian street, alley: old squeeze (NormalRoad.cs)
                bool inReach = false;
                bool slow = ScanCw(e, st, cw, segment, from, to, tail, reach, enter, ref near, ref inReach);
                if (slow)
                {
                    Activate(cw, JamHoldFrames);
                    NeedSide(cw, segment, own: true, JamHoldFrames);
                    if (inReach) NeedSide(cw, segment, own: false, SideFrames); // we pass this queue on the centre line soon
                }
                if (slow && inReach && cw.Highway && cw.Progress < RoomMade) // flowing traffic opens nothing and must not slow us
                    st.AheadFormed = false;
            }
            near |= st.Leader != Entity.Null && LeaderInGap(st); // stays in the corridor as long as the one ahead
            st.GapGrace = near ? GapGraceFrames : st.GapGrace - m_TurnSteps;
        }

        /// <summary>
        /// Cars of one carriageway in the vehicle's window go to m_GapCars. Returns true when a slow one in its own
        /// direction is ahead; oncoming ones (the other lane of a two-way road)
        /// are only stopped while the vehicle passes, never open anything.
        /// </summary>
        private bool ScanCw(Entity e, EvState st, Cw cw, Entity segment, float from, float to, float tail, float reach, float enter, ref bool near, ref bool inReach)
        {
            var em = EntityManager;
            bool slow = false, roll = RollingCw(cw);
            int lanes = cw.Lanes.Length, feeds = cw.Feeds?.Length ?? 0;
            for (int n = 0; n < lanes + feeds; n++)
            {
                bool feed = n >= lanes; // junction lane into a one-lane ramp: counts as the ramp itself
                var l = feed ? cw.Feeds[n - lanes] : cw.Lanes[n];
                if (!m_LkObjects.TryGetBuffer(l, out var objects) || objects.Length == 0) continue;
                bool oncoming = cw.TwoWay && l != segment;
                // v2: flowing traffic makes room too, but only for cars in our own lane; a slow truck beside us is just passed.
                float slowBelow = roll && l == segment && em.HasComponent<CarLane>(l) ? math.max(GapSlow, FlowShare * em.GetComponentData<CarLane>(l).m_SpeedLimit) : GapSlow;
                // One lane each way with the oncoming one free: overtake whoever is ahead, also at normal speed.
                if (st.OncomingFree && cw.TwoWay && l == segment && em.HasComponent<CarLane>(l)) slowBelow = math.max(GapSlow, em.GetComponentData<CarLane>(l).m_SpeedLimit * 1.1f);
                for (int i = 0; i < objects.Length; i++)
                {
                    var o = objects[i];
                    // ponytail: parallel lanes share the curve parameter only roughly; the from..to window is approximate.
                    if (!oncoming && !feed && (o.m_CurvePosition.y < from || o.m_CurvePosition.x > to)) continue;
                    var car = Tractor(o.m_LaneObject);
                    if (car == e || m_GapDone.Contains(car)) continue;
                    if (!IsCivilian(car))
                    {
                        // Also from the other lanes: they steer onto the same line.
                        if (InConvoy(e, st, car) && (l == segment || feed || m_State[car].InGap) && (st.ConvoyCar == Entity.Null || Lead(e, car) < Lead(e, st.ConvoyCar))) st.ConvoyCar = car;
                        // v2 passes cars that stay listed, so what it must not pass has to be known: emergency vehicles, wrecks.
                        if (UseV2 && (l == segment || feed) && Along(e, car) is float ahead && ahead > 0f && ahead - (VehicleLength(e) + VehicleLength(car)) * 0.5f - 4f is float free && free < st.EvRoom) { st.EvRoom = free; st.EvSpeed = Speed(car); }
                        continue;
                    }
                    var cl = m_LkCurrent[car];
                    if (cl.m_Lane != l && cl.m_ChangeLane != l) continue;
                    float v = Speed(car), along = Along(e, car);
                    bool window = along >= -(tail + Behind) && along <= reach;
                    if (!window && (oncoming || v > slowBelow || along < -tail)) continue; // free-flowing traffic further ahead keeps driving
                    m_GapDone.Add(car);
                    if (!oncoming && v <= slowBelow && along >= -tail) { slow = true; near |= along <= enter; }
                    inReach |= along > 0f && along <= reach;
                    m_GapCars.Add((car, along, cw.RampZone(feed ? 0f : o.m_CurvePosition.x)));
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
            if (IsCivilian(b) ? Pinched(e, b) || Clearing(st, b) : Speed(b) > 0.5f || InConvoy(e, st, b)) return;
            if (st.Forced.Add(b)) LogStanding(e, lane, blocker);
            ForceThrough(e, st, ref lane);
        }

        /// <summary>Keeps the vehicles in st.Forced out of the lane lists until the emergency vehicle is past them.</summary>
        private void ForceThrough(Entity e, EvState st, ref CarCurrentLane lane)
        {
            if (st.Forced.Count == 0) return;
            var em = EntityManager;
            float past = VehicleLength(e) * 0.5f + 4f;
            st.Forced.RemoveWhere(b => !em.Exists(b) || em.HasComponent<Deleted>(b) || !em.HasComponent<CarCurrentLane>(b) || Along(e, b) < -past
                || UseV2 && InRing(b) && !StandsForGood(b) || Pinched(e, b)); // has to drive on: kept here it stayed frozen in front of us for good
            foreach (var b in st.Forced)
            {
                if (IsCivilian(b)) Hold(b, e);
                // Also on highways: IgnoreBlocker skips one car only, in a jam the vehicle never got out to its exit.
                RemoveFromLanes(b);
                VehicleOps.Unlist(em, lane.m_Lane, b);
                lane.m_LaneFlags |= CarLaneFlags.IgnoreBlocker;
            }
        }
    }
}
