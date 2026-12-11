using Game;
using Game.Net;
using System.Collections.Generic;
using Game.Common;
using Unity.Entities;

namespace RealisticEMS
{
    /// <summary>
    /// Runs after TrafficLightSystem (which rewrites every LaneSignal on its tick) and keeps the lanes in
    /// EmergencyLaneSystem.ForcedGreen at Go until their timer runs out. Cross traffic keeps its own signal;
    /// vanilla crossing blockers make cars yield inside the junction.
    /// </summary>
    public partial class SignalOverrideSystem : GameSystemBase
    {
        private readonly List<Entity> m_Keys = new List<Entity>();

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            TramHold.Apply(EntityManager);
            var forced = EmergencyLaneSystem.ForcedGreen;
            if (forced.Count == 0) return;
            m_Keys.Clear();
            m_Keys.AddRange(forced.Keys);
            foreach (var lane in m_Keys)
            {
                if (--forced[lane] <= 0 || !EntityManager.Exists(lane) || !EntityManager.HasComponent<LaneSignal>(lane)) { forced.Remove(lane); continue; }
                var sig = EntityManager.GetComponentData<LaneSignal>(lane);
                if (sig.m_Signal == LaneSignalType.Go) continue;
                sig.m_Signal = LaneSignalType.Go;
                EntityManager.SetComponentData(lane, sig);
            }
        }

        protected override void OnGameLoaded(Colossal.Serialization.Entities.Context context)
        {
            base.OnGameLoaded(context);
            TramHold.PurgeAfterLoad(EntityManager);
        }
    }

    /// <summary>Before every save only: our added tram signals stay out of the save.</summary>
    public partial class TramHoldReleaseSystem : GameSystemBase
    {
        protected override void OnUpdate() => TramHold.ReleaseAll(EntityManager);
    }

    /// <summary>
    /// Trams at a closed fire street: the street is closed for cars only, trams keep their line. When something stands
    /// on the closed street (fire engines, a queue), trams would drive into the junction and wait there, blocking cross
    /// traffic, until vanilla found a deadlock and despawned them. Instead the junction's track lanes into the closed
    /// street get a red signal (LaneSignal Stop, what traffic lights use): trams wait on the segment before it.
    /// Lanes without a signal get one added here; removed again when the street clears, and before every save.
    /// </summary>
    public static class TramHold
    {
        private const sbyte Marker = sbyte.MinValue; // m_Priority of signals we added: found again after a crash-save
        private static readonly HashSet<Entity> s_Added = new HashSet<Entity>();
        private static readonly HashSet<Entity> s_Want = new HashSet<Entity>();

        public static void Apply(EntityManager em)
        {
            s_Want.Clear();
            var closed = new HashSet<Entity>();
            foreach (var sc in FireAlarmSystem.Scenes.Values) if (sc.Closed) closed.UnionWith(sc.Roads);
            foreach (var road in closed)
            {
                if (!em.HasBuffer<SubLane>(road) || !em.HasComponent<Edge>(road) || !Occupied(em, road)) continue;
                var tracks = new List<Lane>();
                foreach (var sub in em.GetBuffer<SubLane>(road, true))
                    if (em.HasComponent<TrackLane>(sub.m_SubLane) && em.HasComponent<Lane>(sub.m_SubLane)) tracks.Add(em.GetComponentData<Lane>(sub.m_SubLane));
                if (tracks.Count == 0) continue;
                var edge = em.GetComponentData<Edge>(road);
                foreach (var node in new[] { edge.m_Start, edge.m_End })
                {
                    if (InsideClosure(em, node, closed) || !em.HasBuffer<SubLane>(node)) continue;
                    foreach (var sub in em.GetBuffer<SubLane>(node, true))
                    {
                        var l = sub.m_SubLane;
                        if (!em.HasComponent<TrackLane>(l) || !em.HasComponent<Lane>(l)) continue;
                        var end = em.GetComponentData<Lane>(l).m_EndNode;
                        foreach (var t in tracks) if (end.Equals(t.m_StartNode)) { s_Want.Add(l); break; }
                    }
                }
            }
            foreach (var l in s_Want)
            {
                if (EmergencyLaneSystem.ForcedGreen.ContainsKey(l)) continue;
                if (!em.HasComponent<LaneSignal>(l)) { em.AddComponentData(l, new LaneSignal { m_Signal = LaneSignalType.Stop, m_Priority = Marker }); s_Added.Add(l); continue; }
                var sig = em.GetComponentData<LaneSignal>(l);
                if (sig.m_Signal == LaneSignalType.Stop) continue;
                sig.m_Signal = LaneSignalType.Stop; sig.m_Blocker = Entity.Null;
                em.SetComponentData(l, sig); // real traffic light: vanilla rewrites it on its tick once we stop
            }
            if (s_Added.Count == 0) return;
            List<Entity> drop = null;
            foreach (var l in s_Added) if (!s_Want.Contains(l)) (drop ??= new List<Entity>()).Add(l);
            if (drop != null) foreach (var l in drop) { s_Added.Remove(l); if (em.Exists(l) && em.HasComponent<LaneSignal>(l)) em.RemoveComponent<LaneSignal>(l); }
        }

        /// <summary>Before saving: no added signal may end up in the save. Apply puts them back next tick.</summary>
        public static void ReleaseAll(EntityManager em)
        {
            foreach (var l in s_Added) if (em.Exists(l) && em.HasComponent<LaneSignal>(l)) em.RemoveComponent<LaneSignal>(l);
            s_Added.Clear();
        }

        /// <summary>A save written without ReleaseAll (crash during save): drop our marked signals.</summary>
        public static void PurgeAfterLoad(EntityManager em)
        {
            s_Added.Clear();
            using var q = em.CreateEntityQuery(ComponentType.ReadOnly<LaneSignal>(), ComponentType.ReadOnly<TrackLane>());
            using var lanes = q.ToEntityArray(Unity.Collections.Allocator.Temp);
            foreach (var l in lanes)
                if (em.GetComponentData<LaneSignal>(l).m_Priority == Marker && em.HasComponent<Owner>(l) && !em.HasComponent<TrafficLights>(em.GetComponentData<Owner>(l).m_Owner))
                    em.RemoveComponent<LaneSignal>(l);
        }

        /// <summary>Junction between two closed segments: trams already inside drive on, never held there.</summary>
        private static bool InsideClosure(EntityManager em, Entity node, HashSet<Entity> closed)
        {
            if (!em.HasBuffer<ConnectedEdge>(node)) return false;
            int n = 0;
            foreach (var ce in em.GetBuffer<ConnectedEdge>(node, true)) if (closed.Contains(ce.m_Edge)) n++;
            return n >= 2;
        }

        /// <summary>Something stands on the street (car, fire engine, tram): a tram entering now would stop in the junction.</summary>
        // ponytail: any standing object anywhere on the segment holds trams, even one beside the tracks; good enough while the street is closed anyway.
        private static bool Occupied(EntityManager em, Entity road)
        {
            foreach (var sub in em.GetBuffer<SubLane>(road, true))
            {
                if (!em.HasBuffer<LaneObject>(sub.m_SubLane) || !(em.HasComponent<TrackLane>(sub.m_SubLane) || em.HasComponent<CarLane>(sub.m_SubLane))) continue;
                foreach (var lo in em.GetBuffer<LaneObject>(sub.m_SubLane, true))
                {
                    var o = lo.m_LaneObject;
                    if (!em.Exists(o) || em.HasComponent<Game.Creatures.Creature>(o)) continue;
                    if (!em.HasComponent<Game.Objects.Moving>(o) || Unity.Mathematics.math.lengthsq(em.GetComponentData<Game.Objects.Moving>(o).m_Velocity) < 1f) return true;
                }
            }
            return false;
        }
    }
}
