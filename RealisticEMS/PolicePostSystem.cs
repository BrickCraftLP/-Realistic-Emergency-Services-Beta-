using Colossal.Entities;
using Colossal.UI.Binding;
using Game;
using Game.Common;
using Game.Objects;
using Game.Prefabs;
using Game.Tools;
using Game.UI.InGame;
using Game.Vehicles;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Building = Game.Buildings.Building;

namespace RealisticEMS
{
    /// <summary>
    /// Police posts in local shops: a shop prefab X gets a clone "RealisticEMS_PolicePost_X" that keeps X's look but is a
    /// small vanilla police station (patrol cars by lot size, police signs, no shops). Converting swaps the building to
    /// the clone (renters move out the vanilla way), reverting swaps back. Clones are made only for prefabs actually
    /// converted; their names are kept in ModsData so saves find them again at the next start (before any save loads).
    /// </summary>
    public partial class PolicePostPrefabSystem : GameSystemBase
    {
        public const string Prefix = "RealisticEMS_PolicePost_";
        private static string FilePath => Path.Combine(UnityEngine.Application.persistentDataPath, "ModsData", "RealisticEMS", "police-posts.txt");

        /// <summary>Clone prefab entity -> shop prefab it was made from. Read by the section and the parking system.</summary>
        public static readonly Dictionary<Entity, PrefabBase> Shops = new Dictionary<Entity, PrefabBase>();
        private static readonly Dictionary<string, PrefabBase> s_Clones = new Dictionary<string, PrefabBase>(); // shop name -> clone
        private static readonly Queue<string> s_Requests = new Queue<string>();

        private PrefabSystem m_PrefabSystem;
        private EntityQuery m_Police, m_Buildings;
        private BuildingPrefab m_Station;
        private bool m_Started;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_PrefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            m_Police = GetEntityQuery(ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<PoliceStationData>());
            m_Buildings = GetEntityQuery(ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<BuildingData>());
        }

        /// <summary>Clone for this shop prefab, made on the next prefab update if missing. Null until it exists.</summary>
        public static PrefabBase Request(PrefabBase shop)
        {
            if (s_Clones.TryGetValue(shop.name, out var c)) return c;
            if (!s_Requests.Contains(shop.name)) s_Requests.Enqueue(shop.name);
            return null;
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (m_Police.IsEmpty) return;
            if (!m_Started)
            {
                m_Started = true;
                m_Station = SmallestStation();
                if (m_Station == null) { Log.Error("Police posts off: no police station prefab to copy from"); return; }
                StationCars = m_Station.GetComponent<Game.Prefabs.PoliceStation>().m_PatrolCarCapacity;
                try { if (File.Exists(FilePath)) foreach (var n in File.ReadAllLines(FilePath)) if (n.Length > 0) s_Requests.Enqueue(n); }
                catch (Exception ex) { Log.Warn($"police posts list unreadable: {ex.Message}"); }
            }
            if (m_Station == null || s_Requests.Count == 0) return;

            bool added = false;
            while (s_Requests.Count > 0)
            {
                var name = s_Requests.Dequeue();
                if (s_Clones.ContainsKey(name)) continue;
                var shop = FindBuilding(name);
                if (shop == null) { Log.Warn($"police post: shop prefab {name} not found (asset removed?)"); continue; }
                var clone = Clone(shop);
                s_Clones[name] = clone;
                added = true;
            }
            if (added) SaveList();
        }

        /// <summary>Prefab entities exist one frame after AddPrefab: fill the lookup lazily.</summary>
        public static bool IsPost(PrefabSystem prefabs, Entity prefab)
        {
            if (Shops.ContainsKey(prefab)) return true;
            foreach (var kv in s_Clones)
                if (prefabs.TryGetEntity(kv.Value, out var e) && !Shops.ContainsKey(e)) Shops[e] = FindShop(prefabs, kv.Key);
            return Shops.ContainsKey(prefab);
        }

        private static PrefabBase FindShop(PrefabSystem prefabs, string name) =>
            prefabs.TryGetPrefab(new PrefabID(nameof(BuildingPrefab), name), out var p) ? p : null;

        private BuildingPrefab FindBuilding(string name) => FindShop(m_PrefabSystem, name) as BuildingPrefab;

        private BuildingPrefab SmallestStation()
        {
            BuildingPrefab best = null; int bestCap = int.MaxValue;
            using var all = m_Police.ToEntityArray(Allocator.Temp);
            foreach (var e in all)
                if (m_PrefabSystem.TryGetPrefab(e, out PrefabBase p) && p is BuildingPrefab b && !b.Has<ServiceUpgrade>() && !b.name.StartsWith(Prefix)
                    && b.TryGet(out Game.Prefabs.PoliceStation ps) && ps.m_PatrolCarCapacity > 0 && ps.m_PatrolCarCapacity < bestCap)
                { best = b; bestCap = ps.m_PatrolCarCapacity; }
            return best;
        }

        /// <summary>Patrol cars of the smallest vanilla station, the most a post gets. Set once the station prefab is found.</summary>
        public static int StationCars = 4;

        /// <summary>Patrol cars by lot size, capped by the station size: 2x2 -> 1, 4x4 -> 2, 6x4 -> 3, 6x6 -> 4, 8x8 -> 8 (if the station has 8).</summary>
        public static int Cars(int lotWidth, int lotDepth, int stationCars) => math.clamp(lotWidth * lotDepth / 8, 1, math.max(1, stationCars));
        public static int Cars(int lotWidth, int lotDepth) => Cars(lotWidth, lotDepth, StationCars);

        private static readonly Type[] s_Copy = { typeof(Game.Prefabs.PoliceStation), typeof(ServiceObject), typeof(ServiceConsumption), typeof(ServiceCoverage) };

        private BuildingPrefab Clone(BuildingPrefab shop)
        {
            var post = (BuildingPrefab)shop.Clone(Prefix + shop.name);
            post.Remove<SpawnableBuilding>();
            post.Remove<BuildingProperties>();
            post.Remove<ObsoleteIdentifiers>();
            post.Remove<ThemeObject>();
            post.Remove<ContentPrerequisite>();
            post.Remove<UIObject>(); // not in the toolbar, only made by converting a shop

            foreach (var t in s_Copy)
                if (m_Station.TryGet(t, out var src)) CopyFields(src, post.AddOrGetComponent(t));
            var ps = post.GetComponent<Game.Prefabs.PoliceStation>();
            ps.m_PatrolCarCapacity = Cars(shop.m_LotWidth, shop.m_LotDepth);
            ps.m_PoliceHelicopterCapacity = 0;
            ps.m_JailCapacity = 0;
            if (post.TryGet(out ServiceConsumption upkeep)) upkeep.m_Upkeep = upkeep.m_Upkeep * ps.m_PatrolCarCapacity / math.max(1, m_Station.GetComponent<Game.Prefabs.PoliceStation>().m_PatrolCarCapacity);

            AddSigns(post, shop.m_LotDepth);
            Log.Info($"AddPrefab({post.name}) = {m_PrefabSystem.AddPrefab(post)}, cars={ps.m_PatrolCarCapacity} lot={shop.m_LotWidth}x{shop.m_LotDepth}");
            return post;
        }

        /// <summary>The station's sign/logo sub-objects, moved to the middle of the shop's front facade at their own height.</summary>
        private void AddSigns(BuildingPrefab post, int lotDepth)
        {
            if (!m_Station.TryGet(out ObjectSubObjects src) || src.m_SubObjects == null) return;
            bool Sign(ObjectSubObjectInfo s) => s.m_Object != null && new[] { "sign", "logo", "police" }.Any(k => s.m_Object.name.ToLowerInvariant().Contains(k));
            bool Parking(ObjectSubObjectInfo s) => s.m_Object.name.ToLowerInvariant().Contains("parkingsign");
            var signs = src.m_SubObjects.Where(Sign).Where(s => !Parking(s)).Concat(src.m_SubObjects.Where(s => s.m_Object != null && Parking(s)).Take(1)).Select(s => new ObjectSubObjectInfo
            {
                m_Object = s.m_Object, m_Rotation = s.m_Rotation, m_ParentMesh = s.m_ParentMesh, m_GroupIndex = s.m_GroupIndex, m_Probability = s.m_Probability,
                // ponytail: front facade assumed at the lot's front edge; shops set back from it get floating signs, teach-free fix is a per-prefab offset
                m_Position = new float3(Parking(s) ? 3f : 0f, s.m_Position.y, lotDepth * 4f + (Parking(s) ? 1.2f : -0.3f)), // the reserved-parking sign stands at the kerb beside the slots
            }).ToArray();
            Log.Info($"police post signs from {m_Station.name}: {string.Join(", ", signs.Select(s => s.m_Object.name))}");
            if (signs.Length == 0) return;
            var dst = post.AddOrGetComponent<ObjectSubObjects>();
            dst.m_SubObjects = (dst.m_SubObjects ?? new ObjectSubObjectInfo[0]).Concat(signs).ToArray();
        }

        private static void CopyFields(ComponentBase from, ComponentBase to)
        {
            foreach (var f in from.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                f.SetValue(to, f.GetValue(from));
        }

        private static void SaveList()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, s_Clones.Keys);
            }
            catch (Exception ex) { Log.Warn($"police posts list not saved: {ex.Message}"); }
        }

        internal static void SelfCheck()
        {
            if (Cars(2, 2, 4) != 1 || Cars(4, 4, 4) != 2 || Cars(6, 4, 4) != 3 || Cars(6, 6, 4) != 4 || Cars(1, 1, 4) != 1
                || Cars(8, 8, 8) != 8 || Cars(8, 8, 5) != 5 || Cars(6, 6, 2) != 2 || Cars(2, 2, 0) != 1) Log.Warn("PolicePost Cars self-check failed");
        }
    }

    /// <summary>
    /// Swaps buildings between shop and police post (queued by the section, done once the clone prefab exists), and shows
    /// the posts' parked patrol cars in front of the building instead of hidden inside. Cost: nothing without posts; with
    /// posts one tiny query (hidden parked police cars) every 64 frames.
    /// </summary>
    public partial class PolicePostSystem : GameSystemBase
    {
        private PrefabSystem m_PrefabSystem;
        private EntityQuery m_Hidden, m_Posts;
        private readonly List<(Entity building, PrefabBase prefab, bool toPost)> m_Swaps = new List<(Entity, PrefabBase, bool)>();
        private readonly List<Entity> m_Definitions = new List<Entity>(); // deleted next frame, see DepotPlanSystem
        public static string Status = "";

        public override int GetUpdateInterval(SystemUpdatePhase phase) => 16;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_PrefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            m_Hidden = GetEntityQuery(ComponentType.ReadOnly<Game.Vehicles.PoliceCar>(), ComponentType.ReadOnly<ParkedCar>(), ComponentType.ReadOnly<Owner>(),
                ComponentType.ReadOnly<Unspawned>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Posts = GetEntityQuery(ComponentType.ReadOnly<Game.Buildings.PoliceStation>(), ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        }

        /// <summary>Queue a swap: toPost = building becomes the police clone of shop prefab <paramref name="prefab"/>, else becomes <paramref name="prefab"/>.</summary>
        public void Swap(Entity building, PrefabBase prefab, bool toPost) { m_Swaps.Add((building, prefab, toPost)); Status = "pending"; }

        /// <summary>A car of the building (or its renters) is on the road: deleting the building would delete it (crashed CS2).</summary>
        public static bool HasDrivingVehicles(EntityManager em, Entity b)
        {
            bool Driving(Entity owner)
            {
                if (!em.TryGetBuffer<OwnedVehicle>(owner, true, out var ov)) return false;
                foreach (var v in ov) if (!em.HasComponent<ParkedCar>(v.m_Vehicle)) return true;
                return false;
            }
            if (Driving(b)) return true;
            if (em.TryGetBuffer<Game.Buildings.Renter>(b, true, out var renters))
                foreach (var r in renters) if (Driving(r.m_Renter)) return true;
            return false;
        }

        private int m_Tick;
        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            var em = EntityManager;
            foreach (var d in m_Definitions) if (em.Exists(d)) em.AddComponent<Deleted>(d);
            m_Definitions.Clear();
            for (int i = m_Swaps.Count - 1; i >= 0; i--)
            {
                var (b, prefab, toPost) = m_Swaps[i];
                var target = toPost ? PolicePostPrefabSystem.Request(prefab) : prefab; // clone is made on the next prefab update
                if (target != null && TrySwap(b, target)) m_Swaps.RemoveAt(i);
            }

            if (PolicePostPrefabSystem.Shops.Count == 0 || (++m_Tick & 3) != 0) return; // 64 frames; not Time.frameCount: at 60 fps that is in step with the 16 frame interval, so it ran always or never
            PoliceOnlyParking();
            if (!m_Hidden.IsEmptyIgnoreFilter) ShowParked();
        }

        /// <summary>
        /// Every parking lane of a post (its own lanes and those of its sub-net parking roads) gets the vanilla "special vehicles"
        /// flag a police station's lot has: civilian pathfinding can't park there, service cars can. Reapplied every 64 frames
        /// because the game rebuilds lanes (and their flags) when the post or its roads update.
        /// </summary>
        private void PoliceOnlyParking()
        {
            var em = EntityManager;
            using var posts = m_Posts.ToEntityArray(Allocator.Temp);
            foreach (var b in posts)
            {
                if (!PolicePostPrefabSystem.IsPost(m_PrefabSystem, em.GetComponentData<PrefabRef>(b).m_Prefab)) continue;
                int n = Special(b);
                // The front parking lane in front of the post is police-only too (only that lane, not the whole road), also while the cars are out.
                // ponytail: the lane is reserved along its whole length; per-slot would need stale lane entries, which crashed CS2 before
                if (FrontParking(em, b, out var front, out _) && em.TryGetComponent(front, out Game.Common.Owner fo)) n += Special(fo.m_Owner, front);
                if (em.TryGetBuffer<Game.Net.SubNet>(b, true, out var nets))
                    for (int i = 0; i < nets.Length; i++) n += Special(nets[i].m_SubNet);
                if (n > 0) Log.Info($"police post {b.Index}: {n} parking lanes now police-only");
            }
        }

        /// <summary>Flags the owner's public parking lanes special and fixes the owner's cached path methods to match. Returns lanes changed.</summary>
        private int Special(Entity owner, Entity only = default)
        {
            var em = EntityManager;
            if (!em.TryGetBuffer<Game.Net.SubLane>(owner, true, out var buf)) return 0;
            using var lanes = buf.ToNativeArray(Allocator.Temp); // AddComponent below invalidates the buffer
            int n = 0;
            for (int i = 0; i < lanes.Length; i++)
            {
                var sl = lanes[i];
                if (only != Entity.Null && sl.m_SubLane != only) continue;
                if (!em.TryGetComponent(sl.m_SubLane, out Game.Net.ParkingLane pl) || (pl.m_Flags & (Game.Net.ParkingLaneFlags.SpecialVehicles | Game.Net.ParkingLaneFlags.VirtualLane)) != 0
                    || em.HasComponent<Deleted>(sl.m_SubLane) || em.HasComponent<Temp>(sl.m_SubLane)) continue;
                pl.m_Flags |= Game.Net.ParkingLaneFlags.SpecialVehicles;
                em.SetComponentData(sl.m_SubLane, pl);
                em.AddComponent<PathfindUpdated>(sl.m_SubLane); // pathfind graph re-reads the lane, as after vanilla LaneReferencesSystem
                // cached path methods, set the way LaneReferencesSystem sets them for special lanes
                if ((sl.m_PathMethods & Game.Pathfind.PathMethod.Parking) != 0)
                { var fresh = em.GetBuffer<Game.Net.SubLane>(owner); fresh[i] = new Game.Net.SubLane(sl.m_SubLane, (sl.m_PathMethods & ~Game.Pathfind.PathMethod.Parking) | Game.Pathfind.PathMethod.SpecialParking); }
                n++;
            }
            return n;
        }

        private bool TrySwap(Entity b, PrefabBase target)
        {
            var em = EntityManager;
            if (!em.Exists(b) || em.HasComponent<Deleted>(b)) { Status = ""; return true; }
            if (!m_PrefabSystem.TryGetEntity(target, out var prefab) || !em.HasComponent<BuildingData>(prefab)) return false; // clone initialises next frame
            if (HasDrivingVehicles(em, b)) { Status = "busy"; return true; }
            var t = em.GetComponentData<Transform>(b);
            em.AddComponent<Deleted>(b); // same as vanilla bulldoze apply; renters look for a new property, parked cars go with it
            using var created = new NativeArray<Entity>(1, Allocator.Temp);
            em.CreateEntity(em.CreateArchetype(ComponentType.ReadWrite<CreationDefinition>(), ComponentType.ReadWrite<ObjectDefinition>(), ComponentType.ReadWrite<Updated>()), created);
            em.SetComponentData(created[0], new CreationDefinition { m_Prefab = prefab, m_Flags = CreationFlags.Permanent });
            em.SetComponentData(created[0], new ObjectDefinition { m_Position = t.m_Position, m_Rotation = t.m_Rotation, m_LocalPosition = t.m_Position, m_LocalRotation = t.m_Rotation,
                m_Scale = 1, m_ParentMesh = -1, m_Probability = 100, m_PrefabSubIndex = -1 });
            m_Definitions.Add(created[0]);
            Log.Info($"police post swap building={b.Index} -> {target.name}");
            Status = "";
            return true;
        }

        /// <summary>Hidden parked patrol cars of a post stand on its spots: taught ones (spot editor, Kind 2) first, else a row on the front sidewalk.</summary>
        private void ShowParked()
        {
            var em = EntityManager;
            using var cars = m_Hidden.ToEntityArray(Allocator.Temp);
            foreach (var v in cars)
            {
                var post = em.GetComponentData<Owner>(v).m_Owner;
                if (!em.TryGetComponent(post, out PrefabRef pr) || !PolicePostPrefabSystem.IsPost(m_PrefabSystem, pr.m_Prefab)
                    || !em.HasComponent<Building>(post) || !em.TryGetBuffer<OwnedVehicle>(post, true, out var owned)) continue;
                int slot = 0;
                for (; slot < owned.Length && owned[slot].m_Vehicle != v; slot++) { }
                var b = em.GetComponentData<Transform>(post);
                var (pos, rot) = Spot(em, post, m_PrefabSystem.GetPrefab<PrefabBase>(pr.m_Prefab).name, em.GetComponentData<BuildingData>(pr.m_Prefab).m_LotSize, slot, b, out var lane, out float lt);
                em.SetComponentData(v, new Transform(pos, rot));
                if (lane != Entity.Null && em.HasComponent<ParkedCar>(v))
                {
                    // Listed in the lane like any parked car: others see the slot as taken while it is home, vanilla unlists it when it drives off.
                    em.SetComponentData(v, new ParkedCar { m_Lane = lane, m_CurvePosition = lt });
                    Game.Net.NetUtils.AddLaneObject(em.GetBuffer<Game.Net.LaneObject>(lane), v, new float2(lt));
                }
                em.RemoveComponent<Unspawned>(v);
                em.AddComponent<Updated>(v);
            }
        }

        /// <summary>The building's front-road parking lane nearest to it and the lane position (0..1) in front of the building; false if the road has none.</summary>
        internal static bool FrontParking(EntityManager em, Entity building, out Entity lane, out float t)
        {
            lane = Entity.Null; t = 0f;
            if (!em.TryGetComponent(building, out Building bd) || bd.m_RoadEdge == Entity.Null || !em.TryGetBuffer<Game.Net.SubLane>(bd.m_RoadEdge, true, out var subs)) return false;
            var at = em.GetComponentData<Transform>(building).m_Position;
            float best = 30f;
            foreach (var s in subs)
            {
                if (!em.HasComponent<Game.Net.ParkingLane>(s.m_SubLane) || !em.TryGetComponent(s.m_SubLane, out Game.Net.Curve c)) continue;
                float d = Colossal.Mathematics.MathUtils.Distance(c.m_Bezier, at, out float lt);
                if (d < best) { best = d; lane = s.m_SubLane; t = lt; }
            }
            return lane != Entity.Null;
        }

        /// <summary>
        /// A shop can become a post only mid-block (not within a lot width + 6 m of an intersection, so no corner buildings)
        /// and only with a parking lane out front for the cars.
        /// </summary>
        internal static bool CanConvert(EntityManager em, Entity building)
        {
            if (!em.TryGetComponent(building, out Building bd) || bd.m_RoadEdge == Entity.Null || !em.TryGetComponent(bd.m_RoadEdge, out Game.Net.Curve edge)) return false;
            int2 lot = em.TryGetComponent(em.GetComponentData<PrefabRef>(building).m_Prefab, out BuildingData data) ? data.m_LotSize : new int2(2, 2);
            float t = bd.m_CurvePosition;
            if (math.min(t, 1f - t) * edge.m_Length < lot.x * 4f + 6f) return false;
            return FrontParking(em, building, out _, out _);
        }

        internal static (float3, quaternion) Spot(EntityManager em, Entity post, string prefab, int2 lot, int slot, Transform b, out Entity lane, out float ct)
        {
            lane = Entity.Null; ct = 0f;
            var taught = SceneSpots.For(prefab, 2).ElementAtOrDefault(slot);
            if (taught != null) return SceneSpots.ToWorld(taught, b.m_Position, b.m_Rotation);
            // Parking-lane slots out front, 6 m apart, spreading from the middle of the frontage; slots already taken (other cars, earlier posts' cars) are skipped.
            if (FrontParking(em, post, out lane, out float t))
            {
                var bez = em.GetComponentData<Game.Net.Curve>(lane);
                float len = math.max(1f, bez.m_Length);
                var objs = em.GetBuffer<Game.Net.LaneObject>(lane, true);
                for (int k = 0; k < 12; k++)
                {
                    ct = math.clamp(t + ((k + 1) / 2) * (k % 2 == 0 ? 1f : -1f) * 6f / len, 0.03f, 0.97f);
                    bool taken = false;
                    foreach (var o in objs)
                        if (em.TryGetComponent(o.m_LaneObject, out ParkedCar pc) && math.abs(pc.m_CurvePosition - ct) * len < 5f) { taken = true; break; }
                    if (taken) continue; // first free place: earlier cars of the post are listed already
                    var dir = Colossal.Mathematics.MathUtils.Tangent(bez.m_Bezier, ct); dir.y = 0f;
                    return (Colossal.Mathematics.MathUtils.Position(bez.m_Bezier, ct), quaternion.LookRotationSafe(dir, math.up()));
                }
                lane = Entity.Null; // frontage full: fall through to the sidewalk row
            }
            // ponytail: front = +z and sidewalk 1.5 m past the lot edge; wrong for odd assets, the spot editor overrides per prefab
            var local = new float3(-lot.x * 4f + 3f + slot * 5.5f, 0f, lot.y * 4f + 1.5f);
            return (b.m_Position + math.rotate(b.m_Rotation, local), math.mul(b.m_Rotation, quaternion.RotateY(math.PI / 2)));
        }
    }

    /// <summary>Building panel: "Convert to police post" on shops, "Back to shop" on posts. Rendered by UI/src/mods/police-post-section.tsx.</summary>
    public partial class PolicePostSection : InfoSectionBase
    {
        protected override string group => nameof(PolicePostSection);
        private bool m_Post, m_CanConvert;
        private int m_Cars;
        private PrefabSystem m_PrefabSystem;

        public static void Install(World world, List<ISectionSource> sections) => sections.Add(world.GetOrCreateSystemManaged<PolicePostSection>());

        protected override void OnCreate()
        {
            base.OnCreate();
            m_PrefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            AddBinding(new TriggerBinding(group, "toggle", Toggle));
        }

        private PrefabBase PrefabOf(Entity e) => m_PrefabSystem.GetPrefab<PrefabBase>(EntityManager.GetComponentData<PrefabRef>(e));

        private void Toggle()
        {
            var e = selectedEntity;
            if (!EntityManager.Exists(e)) return;
            var posts = World.GetOrCreateSystemManaged<PolicePostSystem>();
            var prefab = EntityManager.GetComponentData<PrefabRef>(e).m_Prefab;
            if (PolicePostPrefabSystem.IsPost(m_PrefabSystem, prefab)) { if (PolicePostPrefabSystem.Shops[prefab] is PrefabBase shop) posts.Swap(e, shop, false); }
            else if (m_CanConvert) posts.Swap(e, PrefabOf(e), true);
            RequestUpdate();
        }

        protected override void Reset() { m_Post = false; m_Cars = 0; }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            var e = selectedEntity;
            visible = false;
            if (!EntityManager.Exists(e) || !EntityManager.TryGetComponent(e, out PrefabRef pr)) return;
            m_Post = PolicePostPrefabSystem.IsPost(m_PrefabSystem, pr.m_Prefab);
            m_CanConvert = !m_Post && EntityManager.HasComponent<Game.Buildings.CommercialProperty>(e) && PolicePostSystem.CanConvert(EntityManager, e);
            if (!m_Post && !m_CanConvert) return; // corner shops and shops without a parking lane out front get no button
            visible = true;
            var lot = EntityManager.TryGetComponent(pr.m_Prefab, out BuildingData bd) ? bd.m_LotSize : new int2(1, 1);
            m_Cars = m_Post && EntityManager.TryGetComponent(pr.m_Prefab, out PoliceStationData psd) ? psd.m_PatrolCarCapacity : PolicePostPrefabSystem.Cars(lot.x, lot.y);
        }

        protected override void OnProcess() { }

        public override void OnWriteProperties(IJsonWriter w)
        {
            w.PropertyName("post"); w.Write(m_Post);
            w.PropertyName("cars"); w.Write(m_Cars);
            w.PropertyName("status"); w.Write(PolicePostSystem.Status);
        }
    }
}
