using Game;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Tools;
using Game.Vehicles;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using CarLaneFlags = Game.Vehicles.CarLaneFlags;

namespace RealisticEMS
{
    /// <summary>
    /// Emergency driving for every vehicle with lights (ambulance, NEF, police, fire engine), using only flags and
    /// fields vanilla already understands (no Burst patch). Runs after CarNavigationSystem.Actions every frame.
    /// The vehicle always stays on real lanes; cars on its way stop and are hidden from it (PassThrough, Yielding.cs).
    /// Per vehicle, in this order:
    ///  1. Push blockers immediately (vanilla waits 5 s).                                    PushBlockers
    ///  2. Roundabout: v1 vanilla behaviour from 50 m before it; v2 the corridor up to the entry, others wait
    ///     at the entries, the ring drives out (Roundabout.cs).                              DriveRing
    ///     Tram track beside the lane: pass the queue on it, trams stop (TramTrack.cs).     TramTrackOvertake
    ///     v2, two or more lanes and thin traffic: drive in the left lane, cars change to the right (LeftLane.cs).
    ///  3. Any road with lanes of 2.7 m or more: Rettungsgasse, every lane shifted as a block
    ///     (Corridor.cs; highways open it in every jam, other roads when the vehicle comes;
    ///     one lane each way: both directions to their kerb). The vehicle drives the
    ///     corridor line without changing lane (Highway.cs) to its end, then turns any way (HighwayExit.cs). EmergencyCorridor
    ///  4. Free lane in our direction: change there, merge back (NormalRoad.cs).
    ///  5. Narrow roads, or corridor off: overtake on the closed oncoming lane
    ///     or cars pull to the kerb and the vehicle passes over the centre line.             EmergencyCorridor
    ///  6. Few cars waiting at red ahead: their signal turns green.                          ClearRedLight
    /// Left-hand traffic is mirrored (m_Side).
    /// </summary>
    public partial class EmergencyLaneSystem : GameSystemBase
    {
        private EntityQuery m_Query;
        private Game.City.CityConfigurationSystem m_City;
        private Game.Simulation.SimulationSystem m_Simulation;

        /// <summary>Everything this system remembers about one emergency vehicle.</summary>
        private class EvState
        {
            public int Blocked, Stuck;           // frames behind a slower car / standing behind one
            public int DrivenFrame; public bool Slides; // see m_Dt, EveryFrame
            public bool Changing;                // in a lane change we started
            public Entity RouteLane;             // lane we left to overtake, merge back before the junction
            public (Entity lane, Entity oldConnection, Entity newConnection)? Swap; // route lane change: connection to swap in
            public bool InGap;                   // driving in a Rettungsgasse
            public int GapGrace;                 // frames left forming the gap without a slow car close by
            public int GapStill;                 // frames standing in the gap (diagnostic)
            public bool InSqueeze;               // one-lane corridor: cars at the kerb, vehicle over the centre line
            public readonly HashSet<Entity> Kept = new HashSet<Entity>(); // squeeze cars that may be missing from the lane list
            public int Grace, Still, Cooldown, GreenIgnore;
            public float Offset;                 // squeeze offset kept between two gaps in the queue
            public OncomingPass Oncoming;
            public int OncomingRetryFrame;
            public TrackPass Track;              // passing the queue on the tram track (TramTrack.cs)
            public int TrackRetryFrame;
            public TramOvertake Tram;            // v2: overtaking a tram in our lane (TramPass.cs)
            public int TramWait, TramRetryFrame;
            public readonly HashSet<Entity> Forced = new HashSet<Entity>(); // vehicles it stood behind in the gap: driven through
            public readonly HashSet<Entity> Buses = new HashSet<Entity>(); // buses close by: they stop in their lane, the line goes around them
            public readonly HashSet<Entity> Pinned = new HashSet<Entity>(); // lanes given FixedLane in the gap (HighwayExit.cs)
            public bool Rolling;                 // v2: in the corridor of a highway with 2+ lanes, traffic keeps rolling (Highway.cs)
            public bool AheadFormed;             // v2: every corridor within reach on the route has opened
            public float GapCap;                 // speed limit in the corridor right now
            public readonly HashSet<Entity> Near = new HashSet<Entity>(); // v2, town: vehicles close by, the line keeps clear of where they really are
            public float SideCap = float.MaxValue; // v2, town: speed limit until it is far enough over for the next car
            public float Line; public Entity LineLane; // v2, town: that line, and the lane it is measured from
            public OncomingPass Beside;          // v2: the oncoming lane beside ours (one lane each way), kept while on this lane
            public bool OncomingFree;            // v2: nobody on it or about to turn into it: overtake there
            public bool Over;                    // v2: driving all the way over there, kept until the queue is passed
            public Entity PinchCar;              // v2: car ahead of us beside an oncoming bus: no gap there, it drives on (FindPinch)
            public Entity ConvoyCar;             // v2: emergency vehicle ahead of us in the corridor, followed at a distance
            public Entity Leader;                // v2: the ambulance or doctor car close ahead we belong to, its corridor is ours (FindLeader)
            public int PushUntil;                // v2: stood too long behind one of those two: ignores them until this frame
            public int JunctionPush;             // v2: a car in a junction does not get away: passed anyway until this frame (Clearing)
            public float EvRoom, EvSpeed;        // v2: metres to the next vehicle ahead that does not make room, and its speed
            public int StepWait;                 // v2: frames waiting for a slot to change lane
            public bool ForceStep;               // v2: no slot opened (jam): the cars there are unlisted until this change is done
            public int ExitFrame; public Cw ExitCw; public bool[] ExitOk; public float ExitDistance; // v2: see ExitAhead
            public bool CarsAhead, LineBlocked;  // v2: someone ahead in reach; one of them (close) still stands on our line
            public bool Crosses;                 // v2: it is or goes over the centre line; else oncoming traffic is left alone
            public float3 ProgressAt; public int ProgressFrame, VanillaUntil; // v2: see BackToVanilla
            public Entity ExitNode; public bool ExitQueued; // v2: that exit, and traffic queues for it: go there late (LateExit)
            public Cw NextExitCw; public int NextExitAt, NextExitFrame, NextExit; // see ExitLaneCached
            public bool Red;                     // red signal ahead (Siren.cs), looked up on the vehicle's turn
            public bool Roundabout; public Entity RoundaboutLane; // the same for InRoundabout, and at once on a new lane
            public RingExit Exit; public int ExitRetry; // v2: leaving a roundabout past the queue at its exit (RoundaboutExit.cs)
            public MoveOnTimer MoveOn;           // v2: the cars ahead drive on to where it fits past them (MoveOn.cs)
            public bool Arrived;                 // v2: at the end of its path, waiting at its call: nobody follows it
            public Entity GivesWay, Meets; public int GiveWaySince, GiveWayRetry; // v2: oncoming emergency vehicle we wait for / that waits for us (GiveWay.cs)
            public int EndStill;                 // v2: frames standing at the end of its path without counting as arrived (AtPathEnd)
            public int RingStill;                // v2: frames standing in a roundabout
            public int RingPush;                 // v2: until then it drives through whoever it stands behind in there
            public readonly List<(Entity car, Entity lane)> Pull = new List<(Entity, Entity)>(); // cars pulling into parking spaces (ParkAside.cs)
            public bool Left; public int LeftUntil, LeftBlocked, LeftRetry; // v2: thin traffic, driving in the left lane (LeftLane.cs)
            public bool InBusLane; public int BusLaneRetry; // v2: free bus lane taken instead of a corridor (BusLane.cs)
            public Entity Retargeted;            // junction lane already chosen at the corridor end
        }
        private readonly Dictionary<Entity, EvState> m_State = new Dictionary<Entity, EvState>();

        /// <summary>
        /// Every 4th or 8th frame per vehicle, spread over them: for looking around (crossings, signals, parking spaces).
        /// v2: always includes the frame in which vanilla plans and moves this vehicle (every 16th), so what it reads is fresh.
        /// </summary>
        private bool m_Turn;                 // of the vehicle being driven now
        private int m_TurnSteps = 4;         // frames between two turns of it
        private int m_Dt = 1;                // frames since it was driven last: every counter in EvState goes on by this
        private Entity m_Driving;
        private bool m_Slides;               // SetLateral is gliding it sideways

        private void SetTurn(Entity e, EvState st)
        {
            m_TurnSteps = UseV2 && !(st != null && st.Rolling && st.Leader == Entity.Null) ? 8 : 4; // at motorway speed twice as often, unless a leader opens the corridor
            if (!UseV2) { m_Turn = ((e.Index + m_Frame) & 3) == 0; return; }
            int group = EntityManager.HasComponent<Game.Simulation.UpdateFrame>(e) ? (int)EntityManager.GetSharedComponent<Game.Simulation.UpdateFrame>(e).m_Index : e.Index;
            m_Turn = (((int)m_Simulation.frameIndex - group) & (m_TurnSteps - 1)) == 0;
        }

        /// <summary>
        /// v2: has to be driven in every frame, not only on its turn: it glides sideways (else it stutters), or it steers or stops
        /// other cars, which vanilla plans in other frames. Nothing vanilla does to the vehicle itself happens between two turns.
        /// </summary>
        private static bool EveryFrame(EvState st) =>
            st.Slides || st.InSqueeze || st.Oncoming != null || st.Track != null || st.Tram != null || st.Exit != null || st.StepWait > 0 || st.Pull.Count > 0 || st.Forced.Count > 0;

        protected override void OnCreate()
        {
            base.OnCreate();
            CreateLookups();
            CreateBusQuery();
            m_City = World.GetOrCreateSystemManaged<Game.City.CityConfigurationSystem>();
            m_Simulation = World.GetOrCreateSystemManaged<Game.Simulation.SimulationSystem>();
            m_Query = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Car>(), ComponentType.ReadWrite<CarCurrentLane>(), ComponentType.ReadOnly<Blocker>(), ComponentType.ReadOnly<Moving>() },
                Any = new[] { ComponentType.ReadOnly<Ambulance>(), ComponentType.ReadOnly<Game.Vehicles.PoliceCar>(), ComponentType.ReadOnly<Game.Vehicles.FireEngine>() },
                // TripSource: still inside its station or held by us. Vanilla does not move it, so neither do we.
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Game.Objects.TripSource>() },
            });
            m_Hospitals = GetEntityQuery(ComponentType.ReadOnly<Game.Buildings.Hospital>(), ComponentType.ReadOnly<Game.Buildings.Building>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_RoadEdges = GetEntityQuery(ComponentType.ReadOnly<Game.Net.Edge>(), ComponentType.ReadOnly<Game.Net.Road>(), ComponentType.ReadOnly<Game.Net.SubLane>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_RoundaboutQuery = GetEntityQuery(ComponentType.ReadOnly<Game.Net.Roundabout>(), ComponentType.ReadOnly<ConnectedEdge>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_TramStops = GetEntityQuery(ComponentType.ReadOnly<Game.Routes.TramStop>(), ComponentType.ReadOnly<Game.Routes.RouteLane>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_ChangedEdges = GetEntityQuery(ComponentType.ReadOnly<Game.Net.Edge>(), ComponentType.ReadOnly<Updated>(), ComponentType.Exclude<Temp>()); // Temp: the preview while the player drags a road
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            m_StepJams = m_StepDrive = m_StepRest = m_StepWait = m_StepBuild = m_StepEntrances = m_StepVehicle = 0;
            int collections = System.GC.CollectionCount(0);
            m_Watch.Restart();
            UpdateAll();
            m_Watch.Stop();
            m_StepGc = System.GC.CollectionCount(0) - collections;
            Stats();
            if (DebugOverlay) DebugStats();
        }

        private readonly List<(Entity e, CarCurrentLane lane)> m_ChangedLanes = new List<(Entity, CarCurrentLane)>();
        private readonly List<Entity> m_SirenChanged = new List<Entity>();
        private readonly HashSet<Entity> m_SirenSeen = new HashSet<Entity>();

        private void UpdateAll()
        {
            m_Frame++;
            long wait = Lap();
            RefreshLookups();
            m_MsWait += m_StepWait = Since(wait);
            CheckSwitch();
            var s = Mod.Setting;
            long lap = Lap();
            PassOnRoadObstacles();
            m_MsObstacles += Since(lap);
            var sirenChanged = m_SirenChanged;
            sirenChanged.Clear();
            if (!s.SirenOnlyWhenNeeded && Quiet.Count > 0) { ReleaseSirens(null, sirenChanged); RefreshEffects(sirenChanged); sirenChanged.Clear(); RefreshLookups(); }
            if (!s.PushBlockers && !s.EmergencyCorridor && !s.TramTrackOvertake && !s.ClearRedLight && !s.SirenOnlyWhenNeeded && !(UseV2 && s.BusTramTrack) && m_BusPass.Count == 0
                && m_Held.Count == 0 && m_Hidden.Count == 0 && m_ShiftedAt.Count == 0) return;
            m_Side = m_City.leftHandTraffic ? -1f : 1f;
            var em = EntityManager;
            m_GapEvs.Clear();
            double t0 = m_Watch.Elapsed.TotalMilliseconds;
            if (s.EmergencyCorridor) ScanJams();
            else
            {
                if (m_ActiveCws.Count > 0 || m_HighwayEdges.Count > 0) ClearCorridors();
                if (s.TramTrackOvertake || (UseV2 && s.BusTramTrack)) InvalidateCw(); // the tram track reads the carriageway cache too
            }
            double t1 = m_Watch.Elapsed.TotalMilliseconds;
            using var entities = m_Query.ToEntityArray(Allocator.Temp);
            using var lanes = m_Query.ToComponentDataArray<CarCurrentLane>(Allocator.Temp);
            using var cars = m_Query.ToComponentDataArray<Car>(Allocator.Temp);
            using var blockers = m_Query.ToComponentDataArray<Blocker>(Allocator.Temp);
            double t2 = m_Watch.Elapsed.TotalMilliseconds; // the copies wait for vanilla's car navigation job
            m_ChangedLanes.Clear();
            m_SirenSeen.Clear();
            var sirenSeen = s.SirenOnlyWhenNeeded ? m_SirenSeen : null;

            for (int i = 0; i < entities.Length; i++)
            {
                var e = entities[i];
                var lane = lanes[i];
                bool known = m_State.TryGetValue(e, out var st);
                SetTurn(e, st);
                if (UseV2 && known && !m_Turn && (cars[i].m_Flags & CarFlags.Emergency) != 0 && !EveryFrame(st))
                {
                    if (st.InGap && m_LkTransform.TryGetComponent(e, out var at)) m_GapEvs.Add((at.m_Position, math.forward(at.m_Rotation)));
                    sirenSeen?.Add(e);
                    continue;
                }
                if ((cars[i].m_Flags & CarFlags.Emergency) != 0) { long lapY = Lap(); YieldPedestrians(e, ref lane, blockers[i]); m_MsCrossings += Since(lapY); } // also on pedestrian streets
                if ((cars[i].m_Flags & CarFlags.Emergency) == 0 || PedestrianStreet(lane.m_Lane))
                {
                    // Lights off (returning) or on a pedestrian street: give back the lanes it pinned in the corridor.
                    if (known) ReleasePins(e, st, ref lane);
                    if (!Same(lane, lanes[i])) m_ChangedLanes.Add((e, lane));
                    m_State.Remove(e);
                    continue;
                }
                if (!known) m_State[e] = st = new EvState { DrivenFrame = m_Frame - 1 };
                m_Dt = math.clamp(m_Frame - st.DrivenFrame, 1, 8);
                st.DrivenFrame = m_Frame;
                m_Driving = e; m_Slides = false;
                var before = lanes[i];
                m_NoHide = UseV2 && IsHighway(lane.m_Lane);
                long lapD = Lap();
                double gap0 = m_MsGap, lanes0 = m_MsLanes, tram0 = m_MsTram, pull0 = m_MsPull, scan0 = m_MsScan, near0 = m_MsNear, cars0 = m_MsCars, pass0 = m_MsPass, keep0 = m_MsKeep, junction0 = m_MsJunction;
                Drive(e, st, ref lane, blockers[i]);
                if (st.GivesWay != Entity.Null) CapSpeed(e, 0f); // last: whatever it was doing may have raised it
                double took = Since(lapD);
                st.Slides = m_Slides; m_Driving = Entity.Null;
                m_Driven++;
                if (took > m_StepVehicle)
                {
                    m_StepVehicle = took;
                    if (took > 5.0) m_StepVehicleText = $"{e.Index} gap:{m_MsGap - gap0:F1} scan:{m_MsScan - scan0:F1} near:{m_MsNear - near0:F1} cars:{m_MsCars - cars0:F1} junction:{m_MsJunction - junction0:F1} pass:{m_MsPass - pass0:F1} keep:{m_MsKeep - keep0:F1} lanes:{m_MsLanes - lanes0:F1} tram:{m_MsTram - tram0:F1} pull:{m_MsPull - pull0:F1}";
                }
                m_NoHide = m_Roll = false; m_PinchCar = Entity.Null;
                if (!Same(lane, before)) m_ChangedLanes.Add((e, lane));
                if (sirenSeen != null) { long lapS = Lap(); sirenSeen.Add(e); if (UpdateSiren(e, st, lane)) sirenChanged.Add(e); m_MsSiren += Since(lapS); }
            }
            double t3 = m_Watch.Elapsed.TotalMilliseconds;
            // Only the changed ones: writing the whole snapshot back undid what the manoeuvres above did to ambulances without lights.
            foreach (var (e, lane) in m_ChangedLanes) em.SetComponentData(e, lane);
            if (sirenSeen != null) ReleaseSirens(sirenSeen, sirenChanged); // lights off, parked, gone: vanilla siren again
            if (sirenChanged.Count > 0) { RefreshEffects(sirenChanged); RefreshLookups(); }

            UpdateBuses();
            lap = Lap();
            ApplyCorridors();
            m_MsShift += Since(lap); lap = Lap();
            ReleaseHeld();
            m_MsHeld += Since(lap); lap = Lap();
            KeepEntrancesClear();
            KeepRingsFlowing();
            m_MsEntrances += m_StepEntrances = Since(lap);
            RestoreHidden();
            UpdateRerouted();
            CleanupEased();
            if ((m_Frame & 255) == 0) { CleanupParkAside(); m_LetGo.Clear(); } // refreshed every 4 frames while needed
            if ((m_Frame & 255) == 0)
                foreach (var e in new List<Entity>(m_State.Keys)) if (!em.Exists(e) || em.HasComponent<Deleted>(e)) m_State.Remove(e);
            m_StepJams = t1 - t0; m_StepDrive = t3 - t2; m_StepRest = m_Watch.Elapsed.TotalMilliseconds - t3;
            m_MsJams += t1 - t0; m_MsCopy += t2 - t1; m_MsDrive += t3 - t2; m_MsRest += m_Watch.Elapsed.TotalMilliseconds - t3;
            m_EvSum += m_State.Count;
        }

        /// <summary>Field by field: the struct has no Equals of its own, and the inherited one copies both to the heap, for every vehicle in every step.</summary>
        private static bool Same(in CarCurrentLane a, in CarCurrentLane b) =>
            a.m_Lane == b.m_Lane && a.m_ChangeLane == b.m_ChangeLane && a.m_CurvePosition.Equals(b.m_CurvePosition) && a.m_LaneFlags == b.m_LaneFlags
            && a.m_ChangeProgress == b.m_ChangeProgress && a.m_Duration == b.m_Duration && a.m_Distance == b.m_Distance && a.m_LanePosition == b.m_LanePosition;

        private void Drive(Entity e, EvState st, ref CarCurrentLane lane, Blocker blocker)
        {
            var em = EntityManager;
            var s = Mod.Setting;
            float speed = Speed(e);
            float limit = m_LkCarLane.TryGetComponent(lane.m_Lane, out var onLane) ? onLane.m_SpeedLimit : 14f;
            // Queue = a car limits us and we are clearly below the limit (creeping counts). A trailer counts as its truck.
            var blockerCar = blocker.m_Blocker == Entity.Null ? Entity.Null : Tractor(blocker.m_Blocker);
            bool blockedByCar = blockerCar != Entity.Null && m_LkCar.HasComponent(blockerCar) && speed < math.max(3f, 0.6f * limit);
            st.Blocked = blockedByCar ? st.Blocked + m_Dt : math.min(st.Blocked, 0); // negative = wait after a lane change
            st.Stuck = blockedByCar && speed < 0.5f ? st.Stuck + m_Dt : 0;
            st.Cooldown = math.max(0, st.Cooldown - m_Dt);
            st.GreenIgnore = math.max(0, st.GreenIgnore - m_Dt);
            FinishRouteLaneSwap(e, st, lane);
            // Arrived, waiting at its call with lights on: it needs no way any more. It kept its corridor open, held the traffic
            // around it, and counted as stuck.
            bool arrived = st.Arrived = UseV2 && Arrived(e, lane);
            if (m_Turn) st.Leader = arrived ? Entity.Null : FindLeader(e, st);
            bool grounds = UseV2 && OnGrounds(lane.m_Lane), atEnd = UseV2 && !arrived && !grounds && AtPathEnd(e, ref lane);
            bool turningIn = UseV2 && !arrived && (atEnd || TurningIn(e, lane));
            grounds |= turningIn;
            st.EndStill = atEnd && speed < 0.3f ? st.EndStill + m_Dt : 0;
            if (st.EndStill > EndWaitFrames) { ArriveHere(e, st, ref lane); return; }
            if (arrived || grounds) st.GivesWay = st.Meets = Entity.Null;
            else if (m_Turn) GiveWay(e, st, lane);
            bool waits = st.GivesWay != Entity.Null;
            if (arrived || grounds || waits) st.ProgressFrame = 0;
            else if (UseV2 && BackToVanilla(e, st, ref lane, speed)) return;

            if (s.PushBlockers && blockedByCar) lane.m_LaneFlags |= CarLaneFlags.PushBlockers;

            // During our lane change vanilla still sees the car ahead in the old lane as blocker, and a standing vehicle
            // cannot steer over. Ignore that blocker until the change is done.
            if (lane.m_ChangeLane != Entity.Null && st.Changing) lane.m_LaneFlags |= CarLaneFlags.IgnoreBlocker;
            else if (st.Changing) { st.Changing = st.ForceStep = false; ReprojectAfterChange(e, ref lane); }

            if (m_Turn || st.RoundaboutLane != lane.m_Lane) { st.RoundaboutLane = lane.m_Lane; st.Roundabout = InRoundabout(e, lane); }
            bool ring = UseV2 && st.Roundabout && IsRoundabout(lane.m_Lane);
            if (arrived || grounds || ring || st.Roundabout && !UseV2)
            {
                st.InGap = false; ReleasePins(e, st, ref lane); EndSqueeze(st); EndOncoming(e, st); EndTrack(e, st); st.Tram = null;
                if (ring && !arrived && !grounds) DriveRing(e, st, ref lane, speed);
                // Back into its lane before the driveway: from beside it vanilla never gets there.
                if (turningIn && lane.m_ChangeLane == Entity.Null && LateralFrom(lane.m_Lane, e, out float off) && math.abs(off) > 0.5f) SetLateral(e, ref lane, 0f, slide: speed < 1.5f);
                return;
            }
            st.RingStill = 0;
            // v2, just before a roundabout: only the corridor. Changing lane or using the oncoming one would block the ring's exit.
            bool entering = st.Roundabout;
            if (entering)
            {
                EndSqueeze(st); EndOncoming(e, st); EndTrack(e, st); st.Tram = null;
                if (m_Turn && RemainingDistance(lane) < JunctionHoldDistance) HoldRing(e, NextNodeLane(e));
            }

            if (st.Exit != null)
            {
                if (st.Exit.Split != null && st.Exit.Out && lane.m_Lane == st.Exit.Lane && lane.m_ChangeLane == Entity.Null) { DriveSplit(e, st, ref lane); return; }
                st.Exit = null;
            }

            long lapT = Lap();
            bool passTram = !entering && st.Track == null && PassTram(e, st, ref lane, speed, limit, blocker.m_Blocker);
            bool onTrack = !entering && !passTram && TramTrack(e, st, ref lane, speed, blockerCar);
            m_MsTram += Since(lapT);
            if (passTram)
            {
                st.InGap = false; st.GapGrace = st.GapStill = 0; st.Forced.Clear();
                EndSqueeze(st); EndOncoming(e, st);
                return;
            }

            if (onTrack)
            {
                st.InGap = false; st.GapGrace = st.GapStill = 0; st.Forced.Clear();
                ReleasePins(e, st, ref lane); EndSqueeze(st); EndOncoming(e, st);
                return;
            }

            long lapG = Lap();
            // v2, two or more lanes and thin traffic: we drive left, the cars change to the right. Else the corridor.
            // Before that: a free bus lane, then neither is needed.
            bool shared = st.Leader != Entity.Null && LeaderInGap(st); // the same corridor, no lane of its own beside it
            if (shared) st.InBusLane = st.Left = false;
            if (!shared && !entering && s.EmergencyCorridor && (DriveBusLane(e, st, ref lane, speed) || DriveLeft(e, st, ref lane, speed)))
            {
                m_MsGap += Since(lapG);
                st.GapGrace = st.GapStill = 0; st.MoveOn = default; st.Forced.Clear(); st.Pull.Clear();
                EndSqueeze(st); EndOncoming(e, st);
                return;
            }
            bool gap = s.EmergencyCorridor && DriveGap(e, st, ref lane);
            m_MsGap += Since(lapG);
            if (gap != st.InGap) Log.Debug($"vehicle={e.Index} corridor {(gap ? "formed" : "ended")}");
            st.InGap = gap;
            st.GapStill = gap && speed < 0.3f && !waits ? st.GapStill + m_Dt : 0;
            if (!gap) { st.MoveOn = default; st.StepWait = 0; st.Forced.Clear(); ReleasePins(e, st, ref lane); }
            if (!gap && !entering && !st.InSqueeze && st.Oncoming == null && speed > 3f) { long lap = Lap(); PullAside(e, st, lane); m_MsPull += Since(lap); }
            else st.Pull.Clear();
            if (gap)
            {
                // Vanilla re-plans this vehicle only every 16 frames and then brakes for the first listed car until the
                // next time; a civilian (or a standing vehicle) it braked for is ignored from then on. A moving emergency
                // vehicle ahead stays a blocker: the convoy follows it.
                if (blockerCar != Entity.Null && blockerCar != e && em.HasComponent<Car>(blockerCar) && (IsCivilian(blockerCar) ? !Pinched(e, blockerCar) && !Clearing(st, blockerCar) : Speed(blockerCar) < 0.5f && !InConvoy(e, st, blockerCar)))
                    lane.m_LaneFlags |= CarLaneFlags.IgnoreBlocker;
                // One-lane ramp: only once it really is out of our line, and no faster than we get over ourselves (SideCap).
                if (m_NoHide && blockerCar != Entity.Null && blockerCar != e && MadeRoom(blockerCar) && !(st.LineBlocked && st.LineLane == lane.m_Lane))
                    RaiseSpeed(e, lane, math.min(st.GapCap, st.SideCap), st.EvRoom, st.EvSpeed, signals: false);
                // Town: the one it brakes for stands clear beside our way. Not close to the junction: there vanilla looks out for others.
                else if (UseV2 && !m_NoHide && blockerCar != Entity.Null && blockerCar != e && !st.LineBlocked && RemainingDistance(lane) > 20f && ClearBeside(e, st, lane, blockerCar))
                    RaiseSpeed(e, lane, math.min(st.GapCap, st.SideCap), st.EvRoom, st.EvSpeed, signals: true);
                if (UseV2 && st.GapStill >= PushAfter && st.GapStill % PushAfter < m_Dt && !st.MoveOn.Active) st.PushUntil = m_Frame + StillGiveUp; // the one ahead does not get away either
                // Standing ~1 s for a car in a junction that stands too (or ~3 s for any): it cannot clear it, drive past.
                if (UseV2 && st.GapStill >= JunctionWait && blockerCar != Entity.Null && Clearing(st, blockerCar) && (Speed(blockerCar) < 0.5f || st.GapStill >= PushAfter)) st.JunctionPush = m_Frame + StillGiveUp;
                if (st.GapStill >= 60) Unblock(e, st, ref lane, blocker); // ~1 s standing: drive through what it brakes for
                var tr = em.GetComponentData<Game.Objects.Transform>(e);
                m_GapEvs.Add((tr.m_Position, math.forward(tr.m_Rotation)));
                EndSqueeze(st); st.Oncoming = null; return;
            }

            if (entering) return;
            if (waits)
            {
                if (st.InSqueeze || lane.m_ChangeLane != Entity.Null) return; // stays where it is
                EndOncoming(e, st);
                SetLateral(e, ref lane, 0f, slide: speed < 1.5f);
                return;
            }
            long lapL = Lap();
            if (lane.m_ChangeLane == Entity.Null) LaneChange(e, st, ref lane, blockedByCar);
            SingleLane(e, st, ref lane, blockerCar, speed, blockedByCar);
            m_MsLanes += Since(lapL);
            if (st.Meets != Entity.Null && !st.InSqueeze && st.Oncoming == null && lane.m_ChangeLane == Entity.Null && m_LkEdgeLane.HasComponent(lane.m_Lane))
            {
                SetLateral(e, ref lane, KerbLine(e, lane), slide: false);
                if (Along(e, st.Meets) < BusAhead) CapSpeed(e, GapSpeed);
            }

            if (s.ClearRedLight && m_Turn && blockedByCar && !st.InSqueeze && st.Oncoming == null && RemainingDistance(lane) < 60f) ClearCarsAtRedLight(e, lane);
        }

        private void LogStanding(Entity e, CarCurrentLane lane, Blocker blocker)
        {
            var em = EntityManager;
            var b = blocker.m_Blocker;
            string on = b != Entity.Null && em.HasComponent<CarCurrentLane>(b) ? $"auf Spur {em.GetComponentData<CarCurrentLane>(b).m_Lane.Index}" : "ohne Spur";
            bool listed = false;
            if (em.HasBuffer<LaneObject>(lane.m_Lane)) foreach (var o in em.GetBuffer<LaneObject>(lane.m_Lane, true)) listed |= o.m_LaneObject == b;
            Log.Debug($"vehicle={e.Index} stopped in corridor for 1s, driving through lane={lane.m_Lane.Index} change_lane={lane.m_ChangeLane.Index} " +
                $"blocker={b.Index} blocker_type={blocker.m_Type} {on} held={m_Held.ContainsKey(b)} hidden={m_Hidden.ContainsKey(Tractor(b))} " +
                $"in_own_lane_list={listed}");
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            // A new world: entities from the old one are gone.
            m_State.Clear(); m_Held.Clear(); m_LetGo.Clear(); m_ParkAside.Clear(); m_Rerouted.Clear(); m_Eased.Clear(); m_Slide.Clear(); m_ObstaclePass.Clear(); m_Queues.Clear(); m_Rings.Clear(); ClearRingFlow(); ClearBuses(); ClearEntrances();
            m_Cw.Clear(); ClearCorridors(); m_ShiftedAt.Clear(); m_Settled.Clear(); m_Sliding.Clear(); m_Hidden.Clear(); m_GapEvs.Clear();
            ForcedGreen.Clear(); TramYieldSystem.Clear();
            Quiet.Clear(); m_SirenHold.Clear(); SirenMuteSystem.Masked.Clear();
        }

        protected override void OnGameLoadingComplete(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            if (mode == GameMode.Game) { SweepOrphanLanes(); MeasureFireEngines(); }
        }
    }
}
