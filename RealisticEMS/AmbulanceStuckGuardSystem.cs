using Colossal.Entities;
using Game;
using Game.Common;
using Game.Pathfind;
using Game.Tools;
using Game.Vehicles;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using CarLaneFlags = Game.Vehicles.CarLaneFlags;

namespace RealisticEMS
{
    /// <summary>
    /// Vanilla StuckMovingObjectSystem flags a vehicle Stuck when its blocker chain loops back to itself (two vehicles
    /// waiting for each other, e.g. halfway through a lane change or in a corridor), and AmbulanceAISystem then deletes
    /// the ambulance, patient and all. Runs before AmbulanceAISystem: clears the flag and lets the ambulance drive
    /// through its blocker instead (vanilla IgnoreBlocker), which breaks the loop. Only when it keeps getting stuck for
    /// ~2 minutes is vanilla allowed to delete it, so a truly trapped ambulance cannot block a road forever.
    /// </summary>
    public partial class AmbulanceStuckGuardSystem : GameSystemBase
    {
        private static int s_StuckLogs;
        private const int StandingFrames = 1200; // ~20 s standing on the road outside a call
        private readonly Dictionary<Entity, int> m_Standing = new Dictionary<Entity, int>();

        /// <summary>
        /// Diagnostic: logs once why an ambulance/NEF stands still on the road while it is not on scene
        /// (blocker, lane, path state). Vehicles at a call or parked by SidewalkParkingSystem are skipped.
        /// </summary>
        private void LogStanding(Unity.Collections.NativeArray<Entity> entities)
        {
            var em = EntityManager;
            bool sweep = (m_Frame & 1023) == 0;
            var alive = sweep ? new HashSet<Entity>() : null;
            foreach (var e in entities)
            {
                alive?.Add(e);
                float speed = em.HasComponent<Game.Objects.Moving>(e) ? Unity.Mathematics.math.length(em.GetComponentData<Game.Objects.Moving>(e).m_Velocity) : 0f;
                var a = em.GetComponentData<Ambulance>(e);
                // Held also covers every unit still on its way (its crew must not load yet): those can be stuck like any other.
                bool atCall = CrewHoldSystem.Held.Contains(e) && OnSceneCareSystem.OnScene(em, e) || em.HasComponent<Game.Objects.TripSource>(e) || (a.m_State & (AmbulanceFlags.AtTarget | AmbulanceFlags.Disembarking)) != 0
                              || m_Parking.IsParked(e);
                var target = em.HasComponent<Target>(e) ? em.GetComponentData<Target>(e).m_Target : Entity.Null;
                // Idle at its depot (no job, e.g. just after a load): waiting, not stuck.
                if (speed > 0.5f || atCall || a.m_State == 0 && target == Entity.Null) { m_Standing.Remove(e); continue; }
                int n = m_Standing.TryGetValue(e, out var f) ? f + 1 : 1;
                m_Standing[e] = n;
                if (n % StandingFrames != 0) continue;
                var lane = em.GetComponentData<CarCurrentLane>(e);
                var po = em.GetComponentData<PathOwner>(e);
                var blocker = em.HasComponent<Blocker>(e) ? em.GetComponentData<Blocker>(e) : default;
                int pathLen = em.HasBuffer<PathElement>(e) ? em.GetBuffer<PathElement>(e).Length : -1;
                int nav = em.HasBuffer<CarNavigationLane>(e) ? em.GetBuffer<CarNavigationLane>(e).Length : -1;
                var owner = em.HasComponent<Owner>(e) ? em.GetComponentData<Owner>(e).m_Owner : Entity.Null;
                // ponytail: first 5 per session at Warn, then Debug (71 in 3 h was noise); raise if a report needs more.
                string msg = $"ambulance stuck ambulance={e.Index} state={a.m_State} target={target.Index} depot={owner.Index} lane={lane.m_Lane.Index} pos={lane.m_CurvePosition} " +
                             $"change_lane={lane.m_ChangeLane.Index} lane_flags={lane.m_LaneFlags} blocker={blocker.m_Blocker.Index} blocker_type={blocker.m_Type} " +
                             $"path={po.m_State} path_pos={po.m_ElementIndex}/{pathLen} nav={nav} stopped={em.HasComponent<Game.Objects.Stopped>(e)} " +
                             $"is_nef={NefDispatchSystem.NefByPatient.ContainsValue(e)} on_road={SidewalkParkingSystem.OnRoad.Contains(e)}";
                if (++s_StuckLogs <= 5) Log.Warn(msg); else Log.Debug(msg);
                // Driving through did not help either, and the call is right here: the crew walks the rest.
                if (n >= 2 * StandingFrames && EndsHere(e, a, target, lane, po, pathLen))
                {
                    m_Parking.EndPathHere(e);
                    m_Standing.Remove(e);
                    Log.Info($"ambulance={e.Index} cannot get closer to its call, counts as arrived lane={lane.m_Lane.Index} blocker={blocker.m_Blocker.Index}");
                    continue;
                }
                // On the way to a call and held up by a vehicle for ~20 s (a jam at the depot exit, a queue of our own units):
                // drive through the blocker like the deadlock fix above. ponytail: every ~20 s; overlaps cars for a moment.
                if (target != Entity.Null && blocker.m_Blocker != Entity.Null && (lane.m_LaneFlags & CarLaneFlags.IgnoreBlocker) == 0)
                {
                    lane.m_LaneFlags |= CarLaneFlags.IgnoreBlocker;
                    em.SetComponentData(e, lane);
                    if ((a.m_State & Trip) == AmbulanceFlags.Dispatched) Log.Info($"ambulance={e.Index} stood too long on its way, drives through blocker={blocker.m_Blocker.Index} lane={lane.m_Lane.Index}");
                }
            }
            if (sweep)
                foreach (var e in new List<Entity>(m_Standing.Keys)) if (!alive.Contains(e)) m_Standing.Remove(e);
        }

        /// <summary>On its way to a call, on the last lanes of its route, on a road (not in a junction) within the call's radius.</summary>
        private bool EndsHere(Entity e, Ambulance a, Entity target, CarCurrentLane lane, PathOwner po, int pathLen)
        {
            var em = EntityManager;
            return (a.m_State & Trip) == AmbulanceFlags.Dispatched && !em.HasComponent<Game.Objects.Stopped>(e)
                && (po.m_State & (PathFlags.Pending | PathFlags.Obsolete | PathFlags.Updated | PathFlags.Failed)) == 0 && pathLen > 0 && po.m_ElementIndex >= pathLen
                && lane.m_ChangeLane == Entity.Null && em.HasComponent<Game.Net.EdgeLane>(lane.m_Lane) && !OnSceneCareSystem.OnlyAtStation(em, e)
                && OnSceneCareSystem.Distance(em, e, target) < OnSceneCareSystem.SceneRadius(em, target);
        }

        private const AmbulanceFlags Trip = AmbulanceFlags.Dispatched | AmbulanceFlags.Transporting | AmbulanceFlags.Returning;
        private SidewalkParkingSystem m_Parking;

        private const int GiveUpFrames = 7200; // ~2 min
        private const int EpisodeGapFrames = 600; // not stuck for ~10 s: the next time is a new episode
        private EntityQuery m_Query;
        private readonly Dictionary<Entity, (int first, int last)> m_Stuck = new Dictionary<Entity, (int, int)>();
        private int m_Frame;
        private uint m_LastFrame;
        private Game.Simulation.SimulationSystem m_Sim;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Parking = World.GetOrCreateSystemManaged<SidewalkParkingSystem>();
            m_Sim = World.GetOrCreateSystemManaged<Game.Simulation.SimulationSystem>();
            m_Query = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Ambulance>(), ComponentType.ReadWrite<PathOwner>(), ComponentType.ReadWrite<CarCurrentLane>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() },
            });
            m_Trams = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Train>(), ComponentType.ReadOnly<PublicTransport>(), ComponentType.ReadWrite<PathOwner>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() },
            });
        }
        private EntityQuery m_Trams;
        private readonly Dictionary<Entity, (int first, int last)> m_TramStuck = new Dictionary<Entity, (int, int)>();
        private const int TramGiveUpFrames = 36000; // ~10 min: a road block or fire scene on the tracks lasts that long

        /// <summary>
        /// A tram held up by a fire scene / road block on its tracks gets flagged Stuck and vanilla despawns it, passengers
        /// and all. Clear the flag so it waits on its track instead (no IgnoreBlocker: a tram never drives through).
        /// </summary>
        private void KeepTramsWaiting()
        {
            var em = EntityManager;
            using var trams = m_Trams.ToEntityArray(Allocator.Temp);
            foreach (var e in trams)
            {
                var po = em.GetComponentData<PathOwner>(e);
                if ((po.m_State & PathFlags.Stuck) == 0) continue;
                bool same = m_TramStuck.TryGetValue(e, out var s) && m_Frame - s.last < EpisodeGapFrames * 6;
                if (same && m_Frame - s.first > TramGiveUpFrames && !BehindUnit(e)) continue; // truly trapped: vanilla removes it
                if (!same) Log.Debug($"tram={e.Index} blocked, waiting instead of despawning");
                m_TramStuck[e] = (same ? s.first : m_Frame, m_Frame);
                po.m_State &= ~PathFlags.Stuck;
                em.SetComponentData(e, po);
            }
            if ((m_Frame & 4095) == 0)
                foreach (var e in new List<Entity>(m_TramStuck.Keys))
                    if (m_Frame - m_TramStuck[e].last > EpisodeGapFrames * 6) m_TramStuck.Remove(e);
        }

        /// <summary>The queue the tram stands in ends at a unit working at its call: that one leaves again, the tram waits however long it takes.</summary>
        private bool BehindUnit(Entity tram)
        {
            var em = EntityManager;
            var at = tram;
            for (int i = 0; i < 20 && em.HasComponent<Blocker>(at); i++)
            {
                at = em.GetComponentData<Blocker>(at).m_Blocker;
                if (!em.Exists(at)) return false;
                if (em.HasComponent<Controller>(at)) at = em.GetComponentData<Controller>(at).m_Controller;
                if (em.HasComponent<Game.Objects.Stopped>(at) && (em.HasComponent<Ambulance>(at) || em.HasComponent<Game.Vehicles.FireEngine>(at) || em.HasComponent<Game.Vehicles.PoliceCar>(at))) return true;
            }
            return false;
        }

        /// <summary>
        /// "End of path" left over from the trip before, with a new route to drive: vanilla only reads the route while that flag
        /// is off, so the ambulance stood at its depot or hospital for good. Vanilla itself sets it once no lane is left to
        /// drive (a walk may remain: the patient comes to it).
        /// </summary>
        private void DropLeftoverEnd(Entity e, PathOwner po)
        {
            var em = EntityManager;
            var lane = em.GetComponentData<CarCurrentLane>(e);
            if ((lane.m_LaneFlags & CarLaneFlags.EndOfPath) == 0 || (lane.m_LaneFlags & (CarLaneFlags.ParkingSpace | CarLaneFlags.Waypoint)) != 0) return;
            if ((po.m_State & (PathFlags.Pending | PathFlags.Obsolete | PathFlags.Updated | PathFlags.Failed)) != 0 || !em.HasBuffer<PathElement>(e)) return;
            if ((em.GetComponentData<Ambulance>(e).m_State & (AmbulanceFlags.AtTarget | AmbulanceFlags.Disembarking)) != 0 || em.HasComponent<Game.Objects.TripSource>(e)) return;
            var path = em.GetBuffer<PathElement>(e, true);
            bool drives = false;
            for (int i = Unity.Mathematics.math.max(0, po.m_ElementIndex); i < path.Length && !drives; i++) drives = em.HasComponent<Game.Net.CarLane>(path[i].m_Target);
            if (!drives) return;
            lane.m_LaneFlags &= ~(CarLaneFlags.EndOfPath | CarLaneFlags.EndReached);
            em.SetComponentData(e, lane);
            Log.Info($"ambulance={e.Index} had a new route but still counted as at its end, driving on lane={lane.m_Lane.Index} path_pos={po.m_ElementIndex}/{path.Length}");
        }

        /// <summary>Ambulances whose routes to the call are planned by road only: the drive ended far from it (OnSceneCareSystem.Replan).</summary>
        internal static readonly HashSet<Entity> ByRoad = new HashSet<Entity>();
        private Game.Simulation.PathfindSetupSystem m_Setup;

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            ByRoad.Clear();
        }

        /// <summary>
        /// Vanilla plans the way to a call as "drive, stop at the kerb, the rest on foot", and a stopped vehicle blocks its lane for
        /// the pathfinder: at a one-lane station exit every ambulance behind the first one got a walk, stopped, and blocked the next.
        /// Here the same request as AmbulanceAISystem.FindNewPath without the walk, and through standing vehicles: it queues behind them.
        /// No such route: vanilla plans it, walk included.
        /// </summary>
        private void PlanByRoad(Entity e, ref PathOwner po)
        {
            var em = EntityManager;
            if ((em.GetComponentData<Ambulance>(e).m_State & Trip) != AmbulanceFlags.Dispatched) { ByRoad.Remove(e); return; } // this call is over
            if ((po.m_State & PathFlags.Failed) != 0)
            {
                ByRoad.Remove(e);
                po.m_State = (po.m_State & ~PathFlags.Failed) | PathFlags.Obsolete; // vanilla would send it home
                em.SetComponentData(e, po);
                Log.Info($"ambulance={e.Index} no route by road, vanilla plans it");
                return;
            }
            var lane = em.GetComponentData<CarCurrentLane>(e);
            // Vanilla throws a route away when a standing vehicle blocks a lane on it, so it planned again and again instead of
            // waiting its turn or driving through (LogStanding).
            if ((lane.m_LaneFlags & CarLaneFlags.IsBlocked) != 0) { lane.m_LaneFlags &= ~CarLaneFlags.IsBlocked; em.SetComponentData(e, lane); }
            if (!VehicleUtils.RequireNewPath(po) || em.HasComponent<Game.Objects.TripSource>(e)
                || !em.TryGetComponent(e, out Target target) || !em.Exists(target.m_Target)) return;
            RequestByRoad(e, target.m_Target, CarTypes.Ambulance);
        }

        /// <summary>Asks for a route by road only, through standing vehicles, to <paramref name="to"/>: a call location, or another
        /// vehicle (the place on its lane). The vehicle's own Target stays.</summary>
        internal void RequestByRoad(Entity e, Entity to, CarTypes type)
        {
            var em = EntityManager;
            var lane = em.GetComponentData<CarCurrentLane>(e);
            var po = em.GetComponentData<PathOwner>(e);
            if (!em.TryGetComponent(e, out Game.Prefabs.PrefabRef prefab) || !em.TryGetComponent(prefab.m_Prefab, out Game.Prefabs.CarData data)) return;
            var parking = GetComponentLookup<Game.Net.ParkingLane>(true); var connection = GetComponentLookup<Game.Net.ConnectionLane>(true);
            var prefabs = GetComponentLookup<Game.Prefabs.PrefabRef>(true); var sizes = GetComponentLookup<Game.Prefabs.ObjectGeometryData>(true);
            var parameters = new PathfindParameters
            {
                m_MaxSpeed = data.m_MaxSpeed, m_WalkSpeed = 1.6666667f, m_Weights = new PathfindWeights(1f, 0f, 0f, 0f),
                m_PathfindFlags = PathfindFlags.IgnoreParkPathCosts, m_Methods = PathMethod.Road | PathMethod.Boarding,
                m_ParkingTarget = VehicleUtils.GetParkingSource(e, lane, ref parking, ref connection), m_ParkingDelta = lane.m_CurvePosition.z,
                m_ParkingSize = VehicleUtils.GetParkingSize(e, ref prefabs, ref sizes), m_VehicleTypes = type,
                m_IgnoredRules = RuleFlags.HasBlockage | RuleFlags.ForbidTransitTraffic | RuleFlags.ForbidPrivateTraffic | RuleFlags.ForbidCombustionEngines
                    | RuleFlags.ForbidHeavyTraffic | VehicleUtils.GetIgnoredPathfindRules(data),
            };
            var from = new SetupQueueTarget { m_Type = SetupTargetType.CurrentLocation, m_Methods = PathMethod.Road | PathMethod.Boarding, m_RoadTypes = Game.Net.RoadTypes.Car };
            var goal = new SetupQueueTarget { m_Type = SetupTargetType.CurrentLocation, m_Methods = PathMethod.Road, m_RoadTypes = Game.Net.RoadTypes.Car, m_Entity = to };
            m_Setup ??= World.GetOrCreateSystemManaged<Game.Simulation.PathfindSetupSystem>();
            VehicleUtils.SetupPathfind(ref lane, ref po, m_Setup.GetQueue(this, 64).AsParallelWriter(), new SetupQueueItem(e, parameters, from, goal));
            em.SetComponentData(e, lane);
            em.SetComponentData(e, po);
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            // Registered before two AI systems, so it may run twice in a frame: the flags are cleared both times,
            // the standstill time is counted once.
            uint frame = m_Sim.frameIndex;
            bool newFrame = frame != m_LastFrame;
            if (newFrame) { m_LastFrame = frame; m_Frame++; }
            var em = EntityManager;
            using var entities = m_Query.ToEntityArray(Allocator.Temp);
            foreach (var e in entities)
            {
                var po = em.GetComponentData<PathOwner>(e);
                DropLeftoverEnd(e, po);
                if (ByRoad.Contains(e)) PlanByRoad(e, ref po);
                if ((po.m_State & PathFlags.Stuck) == 0) continue;
                bool sameEpisode = m_Stuck.TryGetValue(e, out var s) && m_Frame - s.last < EpisodeGapFrames;
                if (sameEpisode && m_Frame - s.first > GiveUpFrames) continue; // hopeless: vanilla removes it
                m_Stuck[e] = (sameEpisode ? s.first : m_Frame, m_Frame);
                if (!sameEpisode) Log.Debug($"ambulance={e.Index} deadlocked with another vehicle, driving through instead of despawning");

                po.m_State &= ~PathFlags.Stuck;
                em.SetComponentData(e, po);
                var lane = em.GetComponentData<CarCurrentLane>(e);
                lane.m_LaneFlags |= CarLaneFlags.IgnoreBlocker;
                em.SetComponentData(e, lane);
            }
            if (newFrame) LogStanding(entities);
            KeepTramsWaiting();
            if ((m_Frame & 1023) == 0) ByRoad.RemoveWhere(e => !em.Exists(e));
            if ((m_Frame & 1023) == 0)
                foreach (var e in new List<Entity>(m_Stuck.Keys))
                    if (m_Frame - m_Stuck[e].last > EpisodeGapFrames) m_Stuck.Remove(e);
        }
    }
}
