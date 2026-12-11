using Colossal.Entities;
using Colossal.Mathematics;
using Colossal.UI.Binding;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Game.UI;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Hospital = Game.Buildings.Hospital;
using Transform = Game.Objects.Transform;

namespace RealisticEMS
{
    /// <summary>
    /// Depot planner (UI page "Rettungsplanung" in ems-panel.tsx).
    /// Demand per road node = recorded calls + residents (more for poor households and elderly).
    /// Drive time = route length / lane speed limit, in real minutes (not game time), plus an alerting delay.
    /// Greedy: add the depot that covers the most still-uncovered demand within the target, until 90% is covered.
    /// Apply builds the depots with Permanent creation definitions (vanilla Generate* systems make the real
    /// objects, no tool needed), deletes blocking growables and builds short road stubs where no lot fits.
    /// Bindings: realisticEMS.depotPlan (JSON); triggers depotPlanRun(minutes, flags 1=demolish 2=roads), depotPlanToggle(i), depotPlanApply.
    /// </summary>
    public partial class DepotPlanSystem : UISystemBase
    {
        private const string Group = "realisticEMS";
        private const float AlertMinutes = 1f;     // call taking + crew to vehicle, before driving starts
        private const float DefaultSpeed = 13.9f;  // m/s (50 km/h) when an edge has no car lane speed
        private const int MaxNewDepots = 12;
        private const int Candidates = 60;         // ponytail: top-demand nodes only; widen if plans miss obvious spots
        private const float StubLength = 48f;

        private RawValueBinding m_Binding;
        private EntityQuery m_Roads, m_Sick, m_Households, m_Hospitals, m_Buildings;
        private PrefabSystem m_Prefabs;
        private SimulationSystem m_Sim;
        private TerrainSystem m_Terrain;
        private CitySystem m_City;

        // Calls seen since load (citizen -> node of the building they were in). ponytail: not saved with the game.
        private readonly Dictionary<Entity, Entity> m_Calls = new Dictionary<Entity, Entity>();
        private uint m_LastSample;

        private class Site { public float3 pos; public quaternion rot; public Entity node; public float gain; public bool on = true; public List<Entity> deletes = new List<Entity>(); public float3 roadA, roadB; public Entity roadPrefab; }
        private readonly List<Site> m_Sites = new List<Site>();
        private int m_Seq, m_Target = 15;
        private float m_Before, m_After;
        private string m_Status = "";
        private readonly List<float> m_Heat = new List<float>();
        private readonly List<Entity> m_Pending = new List<Entity>(); // definition entities, deleted next frame

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
            m_Sim = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_Terrain = World.GetOrCreateSystemManaged<TerrainSystem>();
            m_City = World.GetOrCreateSystemManaged<CitySystem>();
            m_Roads = GetEntityQuery(ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<Curve>(), ComponentType.ReadOnly<Road>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Sick = GetEntityQuery(ComponentType.ReadOnly<Citizen>(), ComponentType.ReadOnly<HealthProblem>(), ComponentType.ReadOnly<CurrentBuilding>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Households = GetEntityQuery(ComponentType.ReadOnly<Household>(), ComponentType.ReadOnly<HouseholdCitizen>(), ComponentType.ReadOnly<PropertyRenter>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Hospitals = GetEntityQuery(ComponentType.ReadOnly<Hospital>(), ComponentType.ReadOnly<Building>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Buildings = GetEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<Transform>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            AddBinding(m_Binding = new RawValueBinding(Group, "depotPlan", Write));
            AddBinding(new TriggerBinding<int, int>(Group, "depotPlanRun", (min, flags) => Safe(() => Run(min, (flags & 1) != 0, (flags & 2) != 0))));
            AddBinding(new TriggerBinding<int>(Group, "depotPlanToggle", i => { if (i >= 0 && i < m_Sites.Count) { m_Sites[i].on = !m_Sites[i].on; m_Binding.Update(); } }));
            AddBinding(new TriggerBinding(Group, "depotPlanApply", () => Safe(Apply)));
        }

        private void Safe(System.Action a)
        {
            try { a(); }
            catch (System.Exception ex) { Log.Error(ex, "depot_plan failed"); m_Status = "error"; }
            m_Binding.Update();
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (m_Pending.Count > 0)
            {
                foreach (var e in m_Pending) if (EntityManager.Exists(e)) EntityManager.AddComponent<Deleted>(e);
                m_Pending.Clear();
            }
            uint now = m_Sim.frameIndex;
            if (now - m_LastSample < 256) return; // a call lasts much longer than this, none is missed
            m_LastSample = now;
            if (m_Calls.Count > 50000) m_Calls.Clear();
            using var sick = m_Sick.ToEntityArray(Allocator.Temp);
            foreach (var c in sick)
                if (!m_Calls.ContainsKey(c) && NodeOf(EntityManager.GetComponentData<CurrentBuilding>(c).m_CurrentBuilding) is Entity n && n != Entity.Null)
                    m_Calls[c] = n;
        }

        /// <summary>Road node at the building's address (start node of its road edge).</summary>
        private Entity NodeOf(Entity building)
        {
            var em = EntityManager;
            if (!em.TryGetComponent<Building>(building, out var b) || !em.TryGetComponent<Edge>(b.m_RoadEdge, out var edge)) return Entity.Null;
            return edge.m_Start;
        }

        // ---- Road graph: undirected, minutes per edge ----

        private readonly Dictionary<Entity, List<(Entity to, float min, Entity edge)>> m_Graph = new Dictionary<Entity, List<(Entity, float, Entity)>>();

        private void BuildGraph()
        {
            m_Graph.Clear();
            var em = EntityManager;
            using var edges = m_Roads.ToEntityArray(Allocator.Temp);
            foreach (var e in edges)
            {
                var edge = em.GetComponentData<Edge>(e);
                var curve = em.GetComponentData<Curve>(e);
                float fwd = 0f, back = 0f; // fastest car lane per direction, m/s
                if (em.TryGetBuffer<Game.Net.SubLane>(e, true, out var lanes))
                    foreach (var l in lanes)
                    {
                        if (!em.TryGetComponent<Game.Net.CarLane>(l.m_SubLane, out var cl) || !em.TryGetComponent<Curve>(l.m_SubLane, out var lc)) continue;
                        // Lane runs start->end when it begins nearer the edge's start than its end.
                        bool forward = math.distancesq(lc.m_Bezier.a, curve.m_Bezier.a) < math.distancesq(lc.m_Bezier.a, curve.m_Bezier.d);
                        if (forward) fwd = math.max(fwd, cl.m_SpeedLimit); else back = math.max(back, cl.m_SpeedLimit);
                    }
                // One-way roads only get the direction cars may drive (ambulances keep to it in CS2 too).
                if (fwd > 0f) Add(edge.m_Start, edge.m_End, curve.m_Length / fwd / 60f + Junction(edge.m_End), e);
                if (back > 0f) Add(edge.m_End, edge.m_Start, curve.m_Length / back / 60f + Junction(edge.m_Start), e);
            }
            // Delay for entering a node: 9 s at a junction, 18 s at traffic lights, nothing where one road just continues.
            float Junction(Entity node)
            {
                if (em.HasComponent<TrafficLights>(node)) return 0.3f;
                return em.TryGetBuffer<ConnectedEdge>(node, true, out var ce) && ce.Length >= 3 ? 0.15f : 0f;
            }
            void Add(Entity a, Entity b, float min, Entity e)
            {
                if (!m_Graph.TryGetValue(a, out var l)) m_Graph[a] = l = new List<(Entity, float, Entity)>();
                l.Add((b, min, e));
            }
        }

        /// <summary>Nodes reachable from the sources within the limit (minutes of driving).</summary>
        private Dictionary<Entity, float> Reach(IEnumerable<Entity> sources, float limit)
        {
            var best = new Dictionary<Entity, float>();
            var open = new SortedSet<(float t, int i, Entity n)>(); // index breaks ties, Entity is not comparable
            int seq = 0;
            foreach (var s in sources) if (m_Graph.ContainsKey(s) && !best.ContainsKey(s)) { best[s] = 0; open.Add((0, seq++, s)); }
            while (open.Count > 0)
            {
                var cur = open.Min; open.Remove(cur);
                if (cur.t > best[cur.n]) continue;
                if (!m_Graph.TryGetValue(cur.n, out var outs)) continue; // end of a one-way street: reached, but nothing leaves it
                foreach (var (to, min, _) in outs)
                {
                    float t = cur.t + min;
                    if (t > limit || (best.TryGetValue(to, out var old) && old <= t)) continue;
                    best[to] = t; open.Add((t, seq++, to));
                }
            }
            return best;
        }

        // ---- Plan ----

        private void Run(int minutes, bool demolish, bool roads)
        {
            var em = EntityManager;
            m_Seq++; m_Target = minutes; m_Sites.Clear(); m_Heat.Clear(); m_Status = "";
            BuildGraph();
            var demand = new Dictionary<Entity, float>();
            void Add(Entity n, float w) { if (n != Entity.Null) demand[n] = (demand.TryGetValue(n, out var v) ? v : 0) + w; }
            foreach (var n in m_Calls.Values) Add(n, 5f);
            using (var hh = m_Households.ToEntityArray(Allocator.Temp))
            {
                foreach (var h in hh)
                {
                    var node = NodeOf(em.GetComponentData<PropertyRenter>(h).m_Property);
                    if (node == Entity.Null) continue;
                    var people = em.GetBuffer<HouseholdCitizen>(h, true);
                    float poor = em.GetComponentData<Household>(h).m_Resources < 1000 ? 1.5f : 1f; // ponytail: flat threshold, no income curve
                    float w = 0;
                    foreach (var p in people)
                        w += em.TryGetComponent<Citizen>(p.m_Citizen, out var c) && c.GetAge() == CitizenAge.Elderly ? 2f : 1f;
                    Add(node, w * 0.1f * poor);
                }
            }
            float total = 0; foreach (var v in demand.Values) total += v;
            if (total <= 0) { m_Status = "empty"; return; }
            float limit = minutes - AlertMinutes;

            var existing = new List<Entity>();
            using (var hs = m_Hospitals.ToEntityArray(Allocator.Temp))
                foreach (var h in hs) if (NodeOf(h) is Entity n && n != Entity.Null) existing.Add(n);
            var covered = new HashSet<Entity>(Reach(existing, limit).Keys);
            float Covered() { float s = 0; foreach (var kv in demand) if (covered.Contains(kv.Key)) s += kv.Value; return s; }
            m_Before = m_After = Covered() / total;

            // Lookup structures for lot checks, built once.
            var lots = new LotChecker(em, m_Buildings, m_Roads);
            var heights = m_Terrain.GetHeightData(true); // on demand only, waiting is fine
            var depot = DepotPrefab();
            if (depot == Entity.Null) { m_Status = "noprefab"; return; }
            var tried = new HashSet<Entity>();
            var reaches = new Dictionary<Entity, Dictionary<Entity, float>>();
            while (m_After < 0.9f && m_Sites.Count < MaxNewDepots)
            {
                var cands = new List<(Entity n, float w)>();
                foreach (var kv in demand) if (!covered.Contains(kv.Key) && !tried.Contains(kv.Key)) cands.Add((kv.Key, kv.Value));
                cands.Sort((a, b) => b.w.CompareTo(a.w));
                Site best = null; HashSet<Entity> bestReach = null;
                foreach (var (n, _) in cands.GetRange(0, math.min(Candidates, cands.Count)))
                {
                    if (!reaches.TryGetValue(n, out var reach)) reaches[n] = reach = Reach(new[] { n }, limit); // same in every pass
                    float gain = 0; foreach (var r in reach.Keys) if (!covered.Contains(r) && demand.TryGetValue(r, out var w)) gain += w;
                    if (best != null && gain <= best.gain) continue;
                    var site = lots.Find(n, m_Graph, depot, demolish, roads, ref heights);
                    if (site == null) { tried.Add(n); continue; }
                    site.gain = gain; best = site; bestReach = new HashSet<Entity>(reach.Keys);
                }
                if (best == null) { m_Status = "nolot"; break; }
                m_Sites.Add(best);
                lots.Reserve(best);
                covered.UnionWith(bestReach);
                m_After = Covered() / total;
            }
            if (m_Status == "" && m_After < 0.9f) m_Status = "cap";
            // Heat for the map: demand summed into 250 m cells, x, z, weight.
            var cells = new Dictionary<int2, float>();
            foreach (var kv in demand)
                if (em.TryGetComponent<Node>(kv.Key, out var nd))
                {
                    var c = new int2((int)math.floor(nd.m_Position.x / 250f), (int)math.floor(nd.m_Position.z / 250f));
                    cells[c] = (cells.TryGetValue(c, out var v) ? v : 0) + kv.Value;
                }
            foreach (var kv in cells) { m_Heat.Add(kv.Key.x * 250 + 125); m_Heat.Add(kv.Key.y * 250 + 125); m_Heat.Add(kv.Value); }
            Log.Info($"depot_plan target={minutes} demand={total:0} calls={m_Calls.Count} before={m_Before:P0} after={m_After:P0} sites={m_Sites.Count} status={m_Status}");
        }

        private Entity DepotPrefab() =>
            m_Prefabs.TryGetPrefab(new PrefabID(nameof(BuildingPrefab), DepotPrefabSystem.DepotName), out PrefabBase p) ? m_Prefabs.GetEntity(p) : Entity.Null;

        // ---- Apply: Permanent definitions, vanilla generates the real roads/buildings ----

        private void Apply()
        {
            var em = EntityManager;
            var depot = DepotPrefab();
            int cost = em.TryGetComponent<PlaceableObjectData>(depot, out var place) ? (int)place.m_ConstructionCost : 0;
            int built = 0;
            foreach (var s in m_Sites)
            {
                if (!s.on) continue;
                // A blocker may have changed since planning: skip the site rather than delete something new.
                bool stale = false;
                foreach (var d in s.deletes) stale |= !em.Exists(d) || em.HasComponent<Deleted>(d) || HasVehicles(em, d);
                if (stale) { Log.Warn("depot_plan site skipped, blocker changed"); continue; }
                foreach (var d in s.deletes) em.AddComponent<Deleted>(d); // same as vanilla bulldoze apply
                if (s.roadPrefab != Entity.Null) Define(new CreationDefinition { m_Prefab = s.roadPrefab, m_Flags = CreationFlags.Permanent }, Course(s));
                Define(new CreationDefinition { m_Prefab = depot, m_Flags = CreationFlags.Permanent },
                    new ObjectDefinition { m_Position = s.pos, m_Rotation = s.rot, m_LocalPosition = s.pos, m_LocalRotation = s.rot, m_Scale = 1, m_ParentMesh = -1, m_Probability = 100, m_PrefabSubIndex = -1 });
                built++;
            }
            // Permanent skips the tool's cost, charge it here. ponytail: depot price only, road stubs are free.
            if (built > 0 && em.TryGetComponent<Game.City.PlayerMoney>(m_City.City, out var money) && !money.m_Unlimited)
            {
                money.Subtract(cost * built);
                em.SetComponentData(m_City.City, money);
            }
            Log.Info($"depot_plan applied depots={built} cost={cost * built}");
            m_Sites.Clear(); m_Status = built > 0 ? "applied" : "none";
        }

        private NetCourse Course(Site s)
        {
            var curve = NetUtils.StraightCurve(s.roadA, s.roadB);
            var rot = quaternion.LookRotationSafe(s.roadB - s.roadA, math.up());
            return new NetCourse
            {
                m_Curve = curve, m_Length = MathUtils.Length(curve), m_FixedIndex = -1,
                m_StartPosition = new CoursePos { m_Entity = s.node, m_Position = s.roadA, m_Rotation = rot, m_CourseDelta = 0, m_Flags = CoursePosFlags.IsFirst, m_ParentMesh = -1 },
                m_EndPosition = new CoursePos { m_Position = s.roadB, m_Rotation = rot, m_CourseDelta = 1, m_Flags = CoursePosFlags.IsLast, m_ParentMesh = -1 },
            };
        }

        private void Define<T>(CreationDefinition def, T data) where T : unmanaged, IComponentData
        {
            var em = EntityManager;
            using var created = new NativeArray<Entity>(1, Allocator.Temp); // array overload, see NefDispatchSystem.Spawn
            em.CreateEntity(em.CreateArchetype(ComponentType.ReadWrite<CreationDefinition>(), ComponentType.ReadWrite<T>(), ComponentType.ReadWrite<Updated>()), created);
            em.SetComponentData(created[0], def);
            em.SetComponentData(created[0], data);
            m_Pending.Add(created[0]);
        }

        /// <summary>Building or its renters own vehicles: deleting would delete cars on the road (crashed CS2, see AmbulanceReturnSystem).</summary>
        internal static bool HasVehicles(EntityManager em, Entity b)
        {
            if (em.TryGetBuffer<Game.Vehicles.OwnedVehicle>(b, true, out var ov) && ov.Length > 0) return true;
            if (em.TryGetBuffer<Renter>(b, true, out var renters))
                foreach (var r in renters)
                    if (em.TryGetBuffer<Game.Vehicles.OwnedVehicle>(r.m_Renter, true, out var rv) && rv.Length > 0) return true;
            return false;
        }

        // JSON: { seq, target, before, after, status, cost, sites[{x,z,yaw,hw,hd,gain,on,deletes[x,z..],road[ax,az,bx,bz]}], heat[x,z,w..] }
        private void Write(IJsonWriter w)
        {
            var em = EntityManager;
            w.TypeBegin("DepotPlan");
            w.PropertyName("seq"); w.Write(m_Seq);
            w.PropertyName("target"); w.Write(m_Target);
            w.PropertyName("before"); w.Write((int)math.round(m_Before * 100));
            w.PropertyName("after"); w.Write((int)math.round(m_After * 100));
            w.PropertyName("status"); w.Write(m_Status);
            var depot = DepotPrefab();
            w.PropertyName("cost"); w.Write(em.TryGetComponent<PlaceableObjectData>(depot, out var place) ? (int)place.m_ConstructionCost : 0);
            var lot = em.TryGetComponent<BuildingData>(depot, out var bd) ? bd.m_LotSize : new int2(2, 2);
            w.PropertyName("sites"); w.ArrayBegin(m_Sites.Count);
            foreach (var s in m_Sites)
            {
                var f = math.mul(s.rot, new float3(0, 0, 1));
                w.TypeBegin("Site");
                w.PropertyName("x"); w.Write((int)s.pos.x); w.PropertyName("z"); w.Write((int)s.pos.z);
                w.PropertyName("yaw"); w.Write((int)(math.degrees(math.atan2(f.x, f.z)) * 100));
                w.PropertyName("hw"); w.Write(lot.x * 4); w.PropertyName("hd"); w.Write(lot.y * 4);
                w.PropertyName("gain"); w.Write((int)s.gain);
                w.PropertyName("on"); w.Write(s.on);
                w.PropertyName("deletes"); w.ArrayBegin(s.deletes.Count * 2);
                foreach (var d in s.deletes) { var p = em.TryGetComponent<Transform>(d, out var t) ? t.m_Position : default; w.Write((int)p.x); w.Write((int)p.z); }
                w.ArrayEnd();
                w.PropertyName("road"); w.ArrayBegin(s.roadPrefab == Entity.Null ? 0 : 4);
                if (s.roadPrefab != Entity.Null) { w.Write((int)s.roadA.x); w.Write((int)s.roadA.z); w.Write((int)s.roadB.x); w.Write((int)s.roadB.z); }
                w.ArrayEnd();
                w.TypeEnd();
            }
            w.ArrayEnd();
            w.PropertyName("heat"); w.ArrayBegin(m_Heat.Count);
            foreach (var v in m_Heat) w.Write((int)v);
            w.ArrayEnd();
            w.TypeEnd();
        }

        /// <summary>Finds a free lot for the depot next to a node: beside each adjacent street, else beside a new stub road.</summary>
        private class LotChecker
        {
            private const float Bucket = 64f;
            private readonly EntityManager m_Em;
            private readonly Dictionary<int2, List<Entity>> m_Buildings = new Dictionary<int2, List<Entity>>();
            private readonly Dictionary<int2, List<Entity>> m_Edges = new Dictionary<int2, List<Entity>>();
            private readonly List<(float3 p, float r)> m_Reserved = new List<(float3, float)>();

            public LotChecker(EntityManager em, EntityQuery buildings, EntityQuery roads)
            {
                m_Em = em;
                using (var bs = buildings.ToEntityArray(Allocator.Temp))
                    foreach (var b in bs) Put(m_Buildings, em.GetComponentData<Transform>(b).m_Position, b);
                using (var es = roads.ToEntityArray(Allocator.Temp))
                    foreach (var e in es) { var c = em.GetComponentData<Curve>(e).m_Bezier; for (int i = 0; i <= 4; i++) Put(m_Edges, MathUtils.Position(c, i / 4f), e); }
            }
            private static int2 Key(float3 p) => new int2((int)math.floor(p.x / Bucket), (int)math.floor(p.z / Bucket));
            private static void Put(Dictionary<int2, List<Entity>> d, float3 p, Entity e)
            {
                var k = Key(p);
                if (!d.TryGetValue(k, out var l)) d[k] = l = new List<Entity>();
                if (!l.Contains(e)) l.Add(e);
            }
            private IEnumerable<Entity> Near(Dictionary<int2, List<Entity>> d, float3 p, float r)
            {
                var a = Key(p - r); var b = Key(p + r);
                var seen = new HashSet<Entity>();
                for (int x = a.x; x <= b.x; x++) for (int z = a.y; z <= b.y; z++)
                    if (d.TryGetValue(new int2(x, z), out var l)) foreach (var e in l) if (seen.Add(e)) yield return e;
            }

            public void Reserve(Site s) => m_Reserved.Add((s.pos, 40f));

            public Site Find(Entity node, Dictionary<Entity, List<(Entity to, float min, Entity edge)>> graph, Entity depot, bool demolish, bool roads, ref TerrainHeightData heights)
            {
                var em = m_Em;
                var lot = em.TryGetComponent<BuildingData>(depot, out var bd) ? bd.m_LotSize : new int2(2, 2);
                float hw = lot.x * 4f, hd = lot.y * 4f;
                if (!graph.TryGetValue(node, out var links)) return null;
                Entity street = Entity.Null;
                foreach (var (_, _, e) in links)
                {
                    var prefab = em.GetComponentData<PrefabRef>(e).m_Prefab;
                    if (em.TryGetComponent<RoadData>(prefab, out var rd) && (rd.m_Flags & Game.Prefabs.RoadFlags.UseHighwayRules) != 0) continue; // no driveway on a highway
                    street = prefab;
                    var curve = em.GetComponentData<Curve>(e).m_Bezier;
                    float half = em.TryGetComponent<NetGeometryData>(prefab, out var ng) ? ng.m_DefaultWidth / 2 : 4f;
                    foreach (float t in new[] { 0.5f, 0.3f, 0.7f })
                        foreach (float side in new[] { 1f, -1f })
                        {
                            var p = MathUtils.Position(curve, t);
                            var tan = math.normalizesafe(MathUtils.Tangent(curve, t) * new float3(1, 0, 1));
                            var normal = new float3(tan.z, 0, -tan.x) * side;
                            var site = Try(p + normal * (half + hd + 1f), -normal, hw, hd, e, demolish, ref heights);
                            if (site != null) { site.node = node; return site; }
                        }
                }
                if (!roads || street == Entity.Null) return null;
                // Stub: straight away from the node, opposite to its streets on average; lot beside its middle.
                var np = em.GetComponentData<Node>(node).m_Position;
                float3 away = default;
                foreach (var (to, _, _) in links) if (em.TryGetComponent<Node>(to, out var tn)) away += math.normalizesafe((np - tn.m_Position) * new float3(1, 0, 1));
                away = math.normalizesafe(away);
                if (math.lengthsq(away) < 0.5f) return null; // a through-road node: no free direction
                var end = np + away * StubLength;
                end.y = TerrainUtils.SampleHeight(ref heights, end);
                foreach (var e in Near(m_Edges, (np + end) / 2, StubLength)) // stub must not cross other roads
                {
                    var c = em.GetComponentData<Curve>(e).m_Bezier;
                    bool touchesNode = em.TryGetComponent<Edge>(e, out var ed) && (ed.m_Start == node || ed.m_End == node);
                    for (int i = 0; i <= 8 && !touchesNode; i++) if (SegDist(MathUtils.Position(c, i / 8f), np + away * 8f, end) < 10f) return null;
                }
                var mid = (np + end) / 2; var side2 = new float3(away.z, 0, -away.x);
                var s2 = Try(mid + side2 * (4f + hd + 1f), -side2, hw, hd, Entity.Null, demolish, ref heights);
                if (s2 == null) return null;
                s2.node = node; s2.roadA = np; s2.roadB = end; s2.roadPrefab = street;
                return s2;
            }

            private Site Try(float3 center, float3 front, float hw, float hd, Entity ownEdge, bool demolish, ref TerrainHeightData heights)
            {
                var em = m_Em;
                float r = math.sqrt(hw * hw + hd * hd);
                foreach (var (p, rr) in m_Reserved) if (math.distance(p.xz, center.xz) < rr + r) return null;
                foreach (var e in Near(m_Edges, center, r + 16f))
                {
                    if (e == ownEdge) continue;
                    var c = em.GetComponentData<Curve>(e).m_Bezier;
                    for (int i = 0; i <= 8; i++) if (math.distance(MathUtils.Position(c, i / 8f).xz, center.xz) < r) return null;
                }
                var site = new Site { pos = center, rot = quaternion.LookRotationSafe(front, math.up()) };
                foreach (var b in Near(m_Buildings, center, r + 40f))
                {
                    var prefab = em.GetComponentData<PrefabRef>(b).m_Prefab;
                    float br = em.TryGetComponent<ObjectGeometryData>(prefab, out var g) ? math.length(g.m_Size.xz) / 2 : 8f;
                    if (math.distance(em.GetComponentData<Transform>(b).m_Position.xz, center.xz) > (r + br) * 0.8f) continue;
                    // Only plain growables may go: no services, signature buildings or buildings with cars out.
                    if (!demolish || !em.HasComponent<SpawnableBuildingData>(prefab) || em.HasComponent<SignatureBuildingData>(prefab) || HasVehicles(em, b)) return null;
                    site.deletes.Add(b);
                }
                site.pos.y = TerrainUtils.SampleHeight(ref heights, center);
                return site;
            }

            private static float SegDist(float3 p, float3 a, float3 b)
            {
                var ab = (b - a).xz; float t = math.saturate(math.dot((p - a).xz, ab) / math.max(1e-3f, math.lengthsq(ab)));
                return math.distance(p.xz, a.xz + ab * t);
            }
        }
    }
}
