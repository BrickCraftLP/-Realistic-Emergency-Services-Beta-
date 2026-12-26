using Colossal.Entities;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Prefabs;
using Game.Vehicles;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;

namespace RealisticEMS
{
    /// <summary>
    /// Way from one patrol waypoint to the next, found by vanilla's pathfinder with a patrol car's rules, the way vanilla does it
    /// for transit lines (RoutePathSystem): lanes, one-way roads and turn bans count. Used for drawing, dragging and statistics.
    /// The car finds its own path when it drives; traffic can make it take another way than the line.
    /// Results come a few frames later (also while paused) and are copied, so nothing here points at lanes that may go away.
    /// </summary>
    public sealed class PatrolLeg
    {
        public readonly List<Bezier4x3> Curves = new List<Bezier4x3>();
        public readonly List<Entity> Edges = new List<Entity>(); // road segments in driving order
        public float Length;
        public bool Ready, Failed; // Ready: searched at least once; Failed: no way there
        private readonly List<Entity> m_Lanes = new List<Entity>();
        private Entity m_Request;
        private float m_Asked = -1000f, m_Checked, m_Used;
        private bool m_Preview; // asked for while dragging: dropped soon

        private static readonly Dictionary<(Entity, float, float3, Entity, float, float3), PatrolLeg> Cache = new Dictionary<(Entity, float, float3, Entity, float, float3), PatrolLeg>();
        private static float s_Pruned;
        private const float Refresh = 60f, RetryFailed = 5f, Timeout = 30f, Keep = 1200f, KeepPreview = 5f; // real seconds; Keep must outlast the hourly statistics

        private static float Now => UnityEngine.Time.realtimeSinceStartup;

        /// <summary>The legs of the route: leg i goes from waypoint i to the next one; unless open, the last back to the first. Empty below two waypoints.</summary>
        public static List<PatrolLeg> Of(EntityManager em, List<PatrolWaypoint> wps, bool preview = false, bool open = false)
        {
            var legs = new List<PatrolLeg>();
            for (int i = 0; wps.Count > 1 && i < (open ? wps.Count - 1 : wps.Count); i++) legs.Add(Get(em, wps[i], wps[(i + 1) % wps.Count], preview));
            return legs;
        }

        /// <summary>Road segments of the whole route and its length in metres. Legs still being searched count with their waypoints only.</summary>
        public static (List<Entity> edges, float length) Path(EntityManager em, List<PatrolWaypoint> wps, bool preview = false, bool open = false)
        {
            var edges = new List<Entity>();
            float length = 0f;
            void Add(Entity e) { if (edges.Count == 0 || edges[edges.Count - 1] != e) edges.Add(e); }
            var legs = Of(em, wps, preview, open);
            for (int i = 0; i < wps.Count; i++)
            {
                Add(wps[i].m_Edge);
                if (i >= legs.Count) continue;
                foreach (var e in legs[i].Edges) Add(e);
                length += legs[i].Length;
            }
            if (!open && edges.Count > 1 && edges[edges.Count - 1] == edges[0]) edges.RemoveAt(edges.Count - 1); // closed loop
            return (edges, length);
        }

        public static void Clear(EntityManager em)
        {
            foreach (var l in Cache.Values) l.DropRequest(em);
            Cache.Clear();
        }

        private static PatrolLeg Get(EntityManager em, PatrolWaypoint a, PatrolWaypoint b, bool preview)
        {
            float now = Now;
            if (now - s_Pruned > 2f)
            {
                s_Pruned = now;
                foreach (var k in Cache.Where(c => now - c.Value.m_Used > (c.Value.m_Preview ? KeepPreview : Keep)).Select(c => c.Key).ToList()) { Cache[k].DropRequest(em); Cache.Remove(k); }
            }
            var key = (a.m_Edge, a.m_Curve, a.m_Pos, b.m_Edge, b.m_Curve, b.m_Pos);
            if (!Cache.TryGetValue(key, out var leg)) Cache[key] = leg = new PatrolLeg { m_Preview = true };
            if (!preview) leg.m_Preview = false;
            leg.m_Used = now;
            leg.Update(em, a, b, now);
            return leg;
        }

        private void Update(EntityManager em, PatrolWaypoint a, PatrolWaypoint b, float now)
        {
            if (m_Request != Entity.Null)
            {
                if (em.TryGetComponent(m_Request, out PathInformation info) && (info.m_State & PathFlags.Pending) == 0) Take(em, info);
                else if (now - m_Asked > Timeout) DropRequest(em);
                return;
            }
            bool ask = !Ready || now - m_Asked > (Failed ? RetryFailed : Refresh);
            if (!ask && now - m_Checked > 1f)
            {
                m_Checked = now;
                ask = m_Lanes.Any(l => !em.Exists(l) || em.HasComponent<Deleted>(l)); // a road on the way was rebuilt
            }
            if (ask) Ask(em, a, b, now);
        }

        private void Ask(EntityManager em, PatrolWaypoint a, PatrolWaypoint b, float now)
        {
            m_Asked = now;
            var from = Ends(em, a); var to = Ends(em, b);
            if (from.Count == 0 || to.Count == 0) { Finish(true); return; }
            // As PoliceCarAISystem.FindNewPath; Stable / IgnoreFlow / HasBlockage as for transit lines: the line must not jump with the traffic.
            var parameters = new PathfindParameters
            {
                m_MaxSpeed = 277.77777f, m_WalkSpeed = 5.555556f, m_Weights = new PathfindWeights(1f, 0f, 0f, 0f), m_Methods = PathMethod.Road,
                m_PathfindFlags = PathfindFlags.Stable | PathfindFlags.IgnoreFlow, m_VehicleTypes = CarTypes.Police,
                m_IgnoredRules = RuleFlags.HasBlockage | RuleFlags.ForbidCombustionEngines | RuleFlags.ForbidTransitTraffic | RuleFlags.ForbidHeavyTraffic
                    | RuleFlags.ForbidPrivateTraffic | RuleFlags.ForbidSlowTraffic | RuleFlags.AvoidBicycles,
            };
            m_Request = em.CreateEntity(ComponentType.ReadWrite<PathInformation>(), ComponentType.ReadWrite<PathElement>()); // no PrefabRef: not saved
            em.SetComponentData(m_Request, new PathInformation { m_State = PathFlags.Pending });
            var action = new PathfindAction(from.Count, to.Count, Allocator.Persistent, parameters, SetupTargetType.None, SetupTargetType.None);
            for (int i = 0; i < from.Count; i++) action.data.m_StartTargets[i] = from[i];
            for (int i = 0; i < to.Count; i++) action.data.m_EndTargets[i] = to[i];
            var world = em.World;
            world.GetOrCreateSystemManaged<PathfindQueueSystem>().Enqueue(action, m_Request, default, uint.MaxValue, world.GetOrCreateSystemManaged<PatrolOverlaySystem>(), highPriority: m_Preview || !Ready);
        }

        /// <summary>The waypoint's lane, or every car lane of the road if it has no side.</summary>
        private static List<PathTarget> Ends(EntityManager em, PatrolWaypoint wp)
        {
            var ends = new List<PathTarget>();
            if (!PatrolRoutes.Position(em, wp, out var pos)) return ends;
            if (wp.HasSide)
            {
                if (PatrolRoutes.NearestLane(em, wp.m_Edge, pos, out var lane, out float t)) ends.Add(new PathTarget(lane, lane, t, 0f));
                return ends;
            }
            if (!em.TryGetBuffer(wp.m_Edge, true, out DynamicBuffer<Game.Net.SubLane> lanes)) return ends;
            for (int i = 0; i < lanes.Length; i++)
            {
                if (!PatrolRoutes.Usable(em, lanes[i], out var c)) continue;
                MathUtils.Distance(c.m_Bezier, pos, out float t);
                ends.Add(new PathTarget(lanes[i].m_SubLane, lanes[i].m_SubLane, t, 0f));
            }
            return ends;
        }

        private void Take(EntityManager em, PathInformation info)
        {
            Curves.Clear(); Edges.Clear(); m_Lanes.Clear(); Length = 0f;
            var path = em.GetBuffer<PathElement>(m_Request, true);
            for (int i = 0; i < path.Length; i++)
            {
                var lane = path[i].m_Target;
                if (!em.TryGetComponent(lane, out Curve c)) continue;
                m_Lanes.Add(lane);
                var d = path[i].m_TargetDelta;
                if (math.abs(d.x - d.y) > 0.001f) Curves.Add(MathUtils.Cut(c.m_Bezier, d));
                if (em.TryGetComponent(lane, out Owner o) && em.HasComponent<Edge>(o.m_Owner) && (Edges.Count == 0 || Edges[Edges.Count - 1] != o.m_Owner)) Edges.Add(o.m_Owner);
            }
            bool failed = path.Length == 0;
            if (!failed) Length = math.max(0f, info.m_Distance);
            DropRequest(em);
            Finish(failed);
        }

        private void Finish(bool failed)
        {
            if (failed) { Curves.Clear(); Edges.Clear(); m_Lanes.Clear(); Length = 0f; }
            Failed = failed; Ready = true;
            m_Checked = m_Asked;
            PatrolRouteToolSystem.Version++; // the tool panel shows length and lap time
        }

        private void DropRequest(EntityManager em)
        {
            if (m_Request != Entity.Null && em.Exists(m_Request)) em.DestroyEntity(m_Request);
            m_Request = Entity.Null;
        }
    }
}
