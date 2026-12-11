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
                bool atCall = CrewHoldSystem.Held.Contains(e) || (a.m_State & (AmbulanceFlags.AtTarget | AmbulanceFlags.Disembarking)) != 0
                              || m_Parking.IsParked(e);
                var target = em.HasComponent<Target>(e) ? em.GetComponentData<Target>(e).m_Target : Entity.Null;
                // Idle at its depot (no job, e.g. just after a load): waiting, not stuck.
                if (speed > 0.5f || atCall || a.m_State == 0 && target == Entity.Null) { m_Standing.Remove(e); continue; }
                int n = m_Standing.TryGetValue(e, out var f) ? f + 1 : 1;
                m_Standing[e] = n;
                if (n != StandingFrames) continue;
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
                // On the way to a call and held up by a vehicle for ~20 s (a jam at the depot exit, a queue of our own units):
                // drive through the blocker like the deadlock fix above. ponytail: once per standstill; overlaps cars for a moment.
                if (target != Entity.Null && blocker.m_Blocker != Entity.Null && (lane.m_LaneFlags & CarLaneFlags.IgnoreBlocker) == 0)
                {
                    lane.m_LaneFlags |= CarLaneFlags.IgnoreBlocker;
                    em.SetComponentData(e, lane);
                }
            }
            if (sweep)
                foreach (var e in new List<Entity>(m_Standing.Keys)) if (!alive.Contains(e)) m_Standing.Remove(e);
        }

        private SidewalkParkingSystem m_Parking;

        private const int GiveUpFrames = 7200; // ~2 min
        private const int EpisodeGapFrames = 600; // not stuck for ~10 s: the next time is a new episode
        private EntityQuery m_Query;
        private readonly Dictionary<Entity, (int first, int last)> m_Stuck = new Dictionary<Entity, (int, int)>();
        private int m_Frame;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Parking = World.GetOrCreateSystemManaged<SidewalkParkingSystem>();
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
                if (same && m_Frame - s.first > TramGiveUpFrames) continue; // truly trapped: vanilla removes it
                if (!same) Log.Debug($"tram={e.Index} blocked, waiting instead of despawning");
                m_TramStuck[e] = (same ? s.first : m_Frame, m_Frame);
                po.m_State &= ~PathFlags.Stuck;
                em.SetComponentData(e, po);
            }
            if ((m_Frame & 4095) == 0)
                foreach (var e in new List<Entity>(m_TramStuck.Keys))
                    if (m_Frame - m_TramStuck[e].last > EpisodeGapFrames * 6) m_TramStuck.Remove(e);
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            m_Frame++;
            var em = EntityManager;
            using var entities = m_Query.ToEntityArray(Allocator.Temp);
            foreach (var e in entities)
            {
                var po = em.GetComponentData<PathOwner>(e);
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
            LogStanding(entities);
            KeepTramsWaiting();
            if ((m_Frame & 1023) == 0)
                foreach (var e in new List<Entity>(m_Stuck.Keys))
                    if (m_Frame - m_Stuck[e].last > EpisodeGapFrames) m_Stuck.Remove(e);
        }
    }
}
