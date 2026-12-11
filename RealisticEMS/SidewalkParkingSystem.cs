using Colossal.Collections;
using Colossal.Mathematics;
using Game;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Vehicles;
using System.Collections.Generic;
using System.Linq;
using Unity.Entities;
using Unity.Mathematics;
using Ambulance = Game.Vehicles.Ambulance;
using CarLaneFlags = Game.Vehicles.CarLaneFlags;
using PathElement = Game.Pathfind.PathElement;
using PathFlags = Game.Pathfind.PathFlags;
using PathOwner = Game.Pathfind.PathOwner;
using SubLane = Game.Net.SubLane;
using PedestrianLane = Game.Net.PedestrianLane;
using Transform = Game.Objects.Transform;

namespace RealisticEMS
{
    /// <summary>
    /// During on-scene care, ambulances and NEFs leave the lane free. All vehicles of one call location form a group:
    /// ambulances, the doctor and one police car first take the building's own lot (ParkOnLot); of the rest, the first on scene parks by priority (see Park): sidewalk (EMS/police), parking lane, kerb lane of a
    /// multi-lane road, intersection corner, else on the road. The others line up behind it. Other cars only see an obstacle through the lane's LaneObject
    /// buffer, so the vehicle is taken out of it; when care ends it is put back on the lane (and into the buffer) before
    /// the patient boards.
    /// ponytail: not saved; a game saved while parked loads the vehicle offset and it steers back into the lane on departure.
    /// </summary>
    public partial class SidewalkParkingSystem : GameSystemBase
    {
        private readonly Dictionary<Entity, Transform> m_Parked = new Dictionary<Entity, Transform>(); // vehicle -> lane transform
        private readonly Dictionary<Entity, (float3 spot, float length)> m_Spots = new Dictionary<Entity, (float3, float)>(); // vehicle -> sidewalk spot
        private UnitNamingSystem m_Units;

        private int m_Tick;

        /// <summary>
        /// The parking-lane entry (ParkAtCorner) is ours alone: vanilla only unlists a deleted vehicle from its own lane.
        /// Left in the list, a destroyed vehicle is read by vanilla Burst parking jobs (native crash). Checked every frame,
        /// so the entry goes while the vehicle is only tagged Deleted, before it is destroyed.
        /// </summary>
        private void PurgeParkLanes()
        {
            if (m_ParkLane.Count == 0) return;
            var em = EntityManager;
            List<Entity> gone = null;
            foreach (var kv in m_ParkLane)
            {
                if (em.Exists(kv.Key) && !em.HasComponent<Deleted>(kv.Key)) continue;
                if (em.HasBuffer<LaneObject>(kv.Value)) NetUtils.RemoveLaneObject(em.GetBuffer<LaneObject>(kv.Value), kv.Key);
                (gone ??= new List<Entity>()).Add(kv.Key);
            }
            if (gone != null) foreach (var e in gone) m_ParkLane.Remove(e);
        }

        private Game.Objects.SearchSystem m_Search;
        private readonly List<(Entity e, bool add)> m_TreeWork = new List<(Entity, bool)>();
        private readonly Dictionary<Entity, float3> m_InTree = new Dictionary<Entity, float3>(); // parked aside -> position of its search tree entry

        /// <summary>
        /// Clicking finds a vehicle through its lane's LaneObject buffer or the moving search tree. Parked aside it is in
        /// neither (unclickable), so it goes into the tree. Every frame: vanilla drops it from the tree again, and a deleted
        /// vehicle left in the tree would be read by the raycast after it is destroyed.
        /// </summary>
        internal void SyncSearchTree()
        {
            var em = EntityManager;
            bool Aside(Entity e) => em.Exists(e) && !em.HasComponent<Deleted>(e) && !em.HasComponent<Moving>(e)
                && (m_Spots.TryGetValue(e, out var s) && s.length > 0f || Cordon.IsCordon(e)); // cordon cars are off every lane list too
            // Re-added whenever it carries an Updated tag: that makes vanilla (Vehicles.InitializeSystem TreeFixJob, earlier in
            // the same frame) take it out of the tree again and re-list it on its lane. Otherwise the entry stays, and the
            // tree's jobs (completed below, a main thread stall) are left alone.
            bool Stale(Entity e) => Aside(e) && (em.HasComponent<Updated>(e) || !m_InTree.TryGetValue(e, out var at) || !at.Equals(em.GetComponentData<Transform>(e).m_Position));
            var work = m_TreeWork;
            work.Clear();
            foreach (var e in m_InTree.Keys) if (!Aside(e)) work.Add((e, false));
            foreach (var e in m_Spots.Keys) if (Stale(e)) work.Add((e, true));
            foreach (var e in Cordon.Cars) if (Stale(e)) work.Add((e, true));
            if (work.Count == 0) return;
            var tree = m_Search.GetMovingSearchTree(readOnly: false, out var deps);
            deps.Complete();
            foreach (var (e, add) in work)
            {
                if (!add)
                {
                    m_InTree.Remove(e);
                    // Driving off-lane, vanilla owns its tree entry; otherwise (on a lane, deleted, gone) the entry is ours.
                    bool vanillaOwns = em.Exists(e) && !em.HasComponent<Deleted>(e) && em.HasComponent<CarCurrentLane>(e)
                        && !em.HasBuffer<LaneObject>(em.GetComponentData<CarCurrentLane>(e).m_Lane);
                    if (!vanillaOwns) tree.TryRemove(e);
                    continue;
                }
                var prefab = em.GetComponentData<PrefabRef>(e).m_Prefab;
                if (!em.HasComponent<ObjectGeometryData>(prefab)) continue;
                var t = em.GetComponentData<Transform>(e);
                var bounds = new QuadTreeBoundsXZ(ObjectUtils.CalculateBounds(t.m_Position, t.m_Rotation, em.GetComponentData<ObjectGeometryData>(prefab)));
                if (!tree.TryAdd(e, bounds)) tree.Update(e, bounds);
                m_InTree[e] = t.m_Position;
            }
        }

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Units = World.GetOrCreateSystemManaged<UnitNamingSystem>();
            m_Search = World.GetOrCreateSystemManaged<Game.Objects.SearchSystem>();
            m_Prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
            m_Raycast = World.GetOrCreateSystemManaged<Game.Tools.ToolRaycastSystem>();
            m_Info = World.GetOrCreateSystemManaged<Game.UI.InGame.SelectedInfoUISystem>();
            m_RouteSegments = GetEntityQuery(ComponentType.ReadOnly<Game.Routes.Segment>(), ComponentType.ReadOnly<PathElement>(), ComponentType.Exclude<Deleted>());
        }
        private EntityQuery m_RouteSegments;

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            OnRoad.Clear(); m_LotSlot.Clear(); m_Parked.Clear(); m_Spots.Clear(); m_Taught.Clear(); m_Anchors.Clear(); m_Leader.Clear(); m_ParkLane.Clear(); m_Joined.Clear(); m_InTree.Clear();
        }

        /// <summary>Vehicles standing in a car lane on scene; EmergencyLaneSystem moves the cars behind them to another lane.</summary>
        public static readonly HashSet<Entity> OnRoad = new HashSet<Entity>();

        private readonly Dictionary<Entity, Entity> m_Leader =new Dictionary<Entity, Entity>(); // call location -> first vehicle on scene

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            PurgeParkLanes();
            Cordon.Purge(EntityManager);
            if ((++m_Tick & 15) != 0) return; // the rest every 16 frames, as before
            var em = EntityManager;
            bool parking = Mod.Setting.ParkOnSidewalk;
            // Everyone standing by at a call, grouped by call location: held ambulances, the NEFs, held police and fire engines.
            var groups = new Dictionary<Entity, List<Entity>>();
            var members = new HashSet<Entity>();
            void Add(Entity v, Entity location)
            {
                if (location == Entity.Null || !em.Exists(v) || !members.Add(v)) return;
                if (!groups.TryGetValue(location, out var g)) groups[location] = g = new List<Entity>();
                g.Add(v);
            }
            Entity CallOf(Entity v) => em.Exists(v) && em.HasComponent<Ambulance>(v) ? em.GetComponentData<Ambulance>(v).m_TargetLocation : Entity.Null;
            foreach (var rtw in CrewHoldSystem.Held) Add(rtw, CallOf(rtw));
            foreach (var nef in NefDispatchSystem.NefByPatient.Values) if (nef != Entity.Null) Add(nef, CallOf(nef));
            foreach (var kv in ResponderDispatchSystem.HeldAt) if (!Cordon.IsCordon(kv.Key)) Add(kv.Key, kv.Value);
            m_Groups = groups;
            foreach (var kv in groups) foreach (var v in kv.Value) ArriveIfQueued(v, kv.Key);

            foreach (var e in new List<Entity>(m_Parked.Keys))
                if (!parking || !members.Contains(e) && !AtFire(e, out _) || !em.Exists(e) || em.HasComponent<Deleted>(e) || em.HasComponent<Moving>(e)) Try(e, "restore", () => Restore(e));
            foreach (var location in new List<Entity>(m_Leader.Keys))
                if (!groups.TryGetValue(location, out var g) || !g.Contains(m_Leader[location])) m_Leader.Remove(location);

            var followers = new HashSet<Entity>();
            m_LotSlot.Keys.Where(v => !members.Contains(v)).ToList().ForEach(v => m_LotSlot.Remove(v));
            foreach (var kv in groups)
            {
                // Fire standby (ambulances/NEFs at the staging address): one row at the kerb, never on the lot.
                bool standby = kv.Value.TrueForAll(ResponderDispatchSystem.Standby.Contains);
                // Lot first (ambulances, doctor, one police car); everyone else parks by the road as before.
                var group = parking && !standby ? ParkOnLot(kv.Key, ParkTaught(kv.Key, kv.Value)) : kv.Value;
                if (m_Leader.TryGetValue(kv.Key, out var leader) && !group.Contains(leader)) m_Leader.Remove(kv.Key);
                if (!m_Leader.TryGetValue(kv.Key, out leader))
                {
                    leader = group.Find(Ready);
                    if (leader == Entity.Null) continue;
                    m_Leader[kv.Key] = leader;
                }
                // A corner is only taken if the whole group fits behind the leader on that road.
                if (parking && !m_Parked.ContainsKey(leader) && Ready(leader)) { var lead = leader; var loc = kv.Key; float len = group.Sum(Length); Try(lead, "park", () => Park(lead, len, loc)); }

                float queued = 0f; // metres of followers already lined up behind the leader
                foreach (var f in group)
                {
                    if (f == leader) continue;
                    followers.Add(f);
                    bool settled = parking ? m_Parked.ContainsKey(f) : m_Joined.Contains(f);
                    if (!settled && Ready(f) && (parking ? m_Parked.ContainsKey(leader) : Ready(leader)))
                    {
                        // Vanilla routes each vehicle to its own end of the address: line up behind the leader on the road.
                        JoinGroup(f, leader, (Length(leader) + Length(f)) * 0.5f + queued);
                        if (parking && !(m_Anchors.TryGetValue(leader, out var anchor) && ParkBehind(f, leader, anchor)))
                        {
                            if (!standby || OnTramRoad(f)) { var fo = f; Try(fo, "park", () => Park(fo, 0f, Entity.Null)); }
                            else { m_Parked[f] = EntityManager.GetComponentData<Transform>(f); m_Spots[f] = (float3.zero, 0f); OnRoad.Add(f); } // stays in the row on the road
                        }
                        settled = true;
                    }
                    if (settled) queued += Length(f);
                }
            }
            m_Joined.IntersectWith(followers);
            KeepOffLanes();
        }

        /// <summary>One bad vehicle must not skip the whole module tick: log it, forget it, go on.</summary>
        private void Try(Entity e, string what, System.Action action)
        {
            try { action(); }
            catch (System.Exception ex)
            {
                Log.Warn(ex, $"sidewalk {what} failed entity={e.Index}:{e.Version}, forgetting it");
                m_Parked.Remove(e); m_Spots.Remove(e); m_Anchors.Remove(e); OnRoad.Remove(e); m_LotSlot.Remove(e); m_Taught.Remove(e);
            }
        }

        private readonly Dictionary<Entity, int> m_LotSlot = new Dictionary<Entity, int>(); // vehicle parked on the call's building lot -> slot

        /// <summary>
        /// Parks the call's ambulances, then the doctor, then one police car on the building's own lot, one behind the
        /// other along its longest drivable lane. Returns the vehicles left for the roadside.
        /// ponytail: capacity = lane length / vehicle length on one lot lane; lots with several rows only use the longest.
        /// </summary>
        private List<Entity> ParkOnLot(Entity location, List<Entity> group)
        {
            var em = EntityManager;
            if (!Mod.Setting.ParkOnSidewalk || !em.HasComponent<Game.Buildings.Building>(location) || !em.HasBuffer<SubLane>(location)) return group;
            Bezier4x3 lot = default; float lotLength = 0f;
            foreach (var sub in em.GetBuffer<SubLane>(location, true))
            {
                var l = sub.m_SubLane;
                if (!(em.HasComponent<Game.Net.CarLane>(l) || em.HasComponent<Game.Net.ParkingLane>(l)) || !em.HasComponent<Curve>(l)) continue;
                var c = em.GetComponentData<Curve>(l);
                if (c.m_Length > lotLength) { lotLength = c.m_Length; lot = c.m_Bezier; }
            }
            if (lotLength < 6f) return group; // no lot (most homes)

            int Rank(Entity v) => !em.HasComponent<Ambulance>(v) ? 2 : NefDispatchSystem.IsNef(em, v) ? 1 : 0;
            var candidates = group.Where(v => !em.HasComponent<Game.Vehicles.Helicopter>(v) && (em.HasComponent<Ambulance>(v) || em.HasComponent<Game.Vehicles.PoliceCar>(v)))
                .OrderBy(Rank).ThenBy(v => v.Index).ToList();
            var police = candidates.FirstOrDefault(v => Rank(v) == 2);
            candidates.RemoveAll(v => Rank(v) == 2 && v != police); // one police car at most

            var onLot = new HashSet<Entity>();
            float used = 1f; // metres of the lane taken, from its start
            foreach (var v in candidates)
            {
                float len = Length(v);
                if (used + len > lotLength) break; // full: the rest park by the road
                onLot.Add(v);
                float at = used + len * 0.5f;
                used += len;
                if (m_LotSlot.ContainsKey(v) || !Ready(v)) continue;
                if (m_Parked.ContainsKey(v)) Restore(v); // was parked by the road before the lot was free
                float t = math.saturate(at / lotLength);
                float3 pos = MathUtils.Position(lot, t), dir = MathUtils.Tangent(lot, t); dir.y = 0f;
                if (math.distance(em.GetComponentData<Transform>(v).m_Position.xz, pos.xz) > MaxJump * 2f) { onLot.Remove(v); continue; } // lot of a big site, far from where it stopped
                Place(v, pos, quaternion.LookRotationSafe(math.normalizesafe(dir, new float3(0, 0, 1)), math.up()), len);
                m_LotSlot[v] = onLot.Count;
                Log.Debug($"unit={m_Units.CallsignOf(v)} parking on the property, slot {onLot.Count}");
            }
            return group.Where(v => !onLot.Contains(v)).ToList();
        }

        private EntityQuery m_Blocked;

        // ---- Taught spots (SceneSpots): the user shows where a vehicle type stands at a building prefab ----
        private PrefabSystem m_Prefabs;
        private Game.Tools.ToolRaycastSystem m_Raycast;
        private Game.UI.InGame.SelectedInfoUISystem m_Info;
        private Game.Input.ProxyAction m_TeachKey, m_RotateKey, m_ForgetKey;
        private readonly Dictionary<Entity, SceneSpots.Spot> m_Taught = new Dictionary<Entity, SceneSpots.Spot>(); // vehicle -> spot it stands on

        private int Kind(Entity v) => EntityManager.HasComponent<Ambulance>(v) ? (NefDispatchSystem.IsNef(EntityManager, v) ? 1 : 0) : EntityManager.HasComponent<Game.Vehicles.PoliceCar>(v) ? 2 : 3;
        private string PrefabName(Entity building) => m_Prefabs.GetPrefab<PrefabBase>(EntityManager.GetComponentData<PrefabRef>(building)).name;

        /// <summary>First rung: vehicles of a kind the call's building prefab has taught spots for stand on them, in order.
        /// Returns the rest for the lot/roadside chain. A spot taken by another of our parked vehicles is skipped.</summary>
        private List<Entity> ParkTaught(Entity location, List<Entity> group)
        {
            var em = EntityManager;
            if (SceneSpots.All.Count == 0 || !em.HasComponent<Game.Buildings.Building>(location)) return group;
            string prefab = PrefabName(location);
            var b = em.GetComponentData<Transform>(location);
            var rest = new List<Entity>();
            foreach (var v in group)
            {
                if (m_Taught.ContainsKey(v)) continue;
                bool placed = false;
                if ((Ready(v) || AtFire(v, out _)) && !em.HasComponent<Game.Vehicles.Helicopter>(v))
                    foreach (var spot in SceneSpots.For(prefab, Kind(v)))
                    {
                        if (m_Taught.ContainsValue(spot)) continue; // ponytail: spot identity, not per location; two calls at copies of one prefab share nothing anyway
                        var (pos, rot) = SceneSpots.ToWorld(spot, b.m_Position, b.m_Rotation);
                        if (m_Spots.Any(kv => kv.Key != v && kv.Value.length > 0f && math.distance(kv.Value.spot.xz, pos.xz) < 2f)) continue;
                        if (m_Parked.ContainsKey(v)) Restore(v);
                        Place(v, pos, rot, Length(v));
                        m_Taught[v] = spot;
                        Log.Debug($"unit={m_Units.CallsignOf(v)} parking taught spot at {prefab}");
                        placed = true;
                        break;
                    }
                if (!placed) rest.Add(v);
            }
            return rest;
        }

        /// <summary>Spot editor on (Debug tab, not saved): the teach keys work and the drag box is drawn.</summary>
        public static bool Editor;
        private Entity m_EditVehicle, m_EditLocation; // vehicle being dragged (teach key held)
        private float m_EditYaw; private float3 m_EditPos; private bool m_EditValid;
        private Game.Rendering.OverlayRenderSystem m_Overlay;

        private Entity LocationOf(Entity v) { foreach (var kv in m_Groups) if (kv.Value.Contains(v)) return kv.Key; return AtFire(v, out var fire) ? fire : Entity.Null; }

        /// <summary>Engine working a fire in its controlled period (FireAlarmSystem holds and lines these up, not Tick).</summary>
        private bool AtFire(Entity v, out Entity fire)
        {
            fire = Entity.Null;
            if (!EntityManager.HasComponent<Game.Vehicles.FireEngine>(v) || !EntityManager.HasComponent<Target>(v)) return false;
            fire = EntityManager.GetComponentData<Target>(v).m_Target;
            return FireAlarmSystem.Scenes.TryGetValue(fire, out var s) && !s.EnginesReleased && s.Engines.Contains(v) && EntityManager.HasComponent<Stopped>(v);
        }

        /// <summary>FireAlarmSystem.LineUpEngines: engines with a taught spot at the burning building's prefab stand there;
        /// returns the rest, which line up as before.</summary>
        public List<Entity> ParkTaughtAtFire(Entity building, List<Entity> engines)
            => Mod.Setting.ParkOnSidewalk ? ParkTaught(building, engines) : engines;
        private bool Teachable(Entity v, out Entity location)
        {
            location = LocationOf(v);
            return location != Entity.Null && EntityManager.HasComponent<Game.Buildings.Building>(location) && EntityManager.HasComponent<Stopped>(v);
        }

        /// <summary>Mouse ray hits the horizontal plane at height <paramref name="y"/>: never the vehicle itself or a roof.</summary>
        private static bool Cursor(float y, out float3 pos)
        {
            pos = default;
            var cam = UnityEngine.Camera.main;
            if (cam == null) return false;
            var ray = cam.ScreenPointToRay(Game.Input.InputManager.instance.mousePosition);
            if (math.abs(ray.direction.y) < 1e-4f) return false;
            float k = (y - ray.origin.y) / ray.direction.y;
            if (k <= 0f) return false;
            pos = (float3)(ray.origin + ray.direction * k);
            return true;
        }

        /// <summary>
        /// Every frame, paused too (SpotEditorSystem, tool phase). Hold the teach key: a glowing box the size of the
        /// selected on-scene vehicle (or, with none selected, the nearest one to the mouse) follows the mouse; the rotate
        /// key turns it 15 degrees; releasing teaches the spot. The vehicle is never clicked. Rotate/forget alone act on
        /// the selected vehicle's taught spot.
        /// </summary>
        internal void Teach()
        {
            if (m_TeachKey == null)
            {
                m_TeachKey = Mod.Setting.GetAction(Setting.TeachSpotAction); m_RotateKey = Mod.Setting.GetAction(Setting.RotateSpotAction); m_ForgetKey = Mod.Setting.GetAction(Setting.ForgetSpotAction);
                m_Overlay = World.GetOrCreateSystemManaged<Game.Rendering.OverlayRenderSystem>();
            }
            m_TeachKey.shouldBeEnabled = m_RotateKey.shouldBeEnabled = m_ForgetKey.shouldBeEnabled = Editor;
            if (!Editor) { m_EditVehicle = Entity.Null; return; }
            var em = EntityManager;
            if (m_TeachKey.IsPressed())
            {
                if (m_EditVehicle == Entity.Null || !em.Exists(m_EditVehicle))
                {
                    m_EditVehicle = Pick(out m_EditLocation);
                    if (m_EditVehicle == Entity.Null) return;
                    float3 f = math.forward(em.GetComponentData<Transform>(m_EditVehicle).m_Rotation);
                    m_EditYaw = math.atan2(f.x, f.z);
                    m_EditValid = false;
                }
                if (m_RotateKey.WasPerformedThisFrame()) m_EditYaw += math.radians(15f);
                if (Cursor(em.GetComponentData<Transform>(m_EditVehicle).m_Position.y, out var pos)) { m_EditPos = pos; m_EditValid = true; }
                if (m_EditValid) DrawBox(m_EditVehicle, m_EditPos, m_EditYaw);
                return;
            }
            if (m_EditVehicle != Entity.Null)
            {
                var v = m_EditVehicle; m_EditVehicle = Entity.Null;
                if (m_EditValid && em.Exists(v) && Cordon.IsCordon(v)) { MoveCordon(v, m_EditPos, quaternion.RotateY(m_EditYaw)); return; }
                if (m_EditValid && em.Exists(v) && Teachable(v, out var loc) && loc == m_EditLocation)
                    TeachAt(v, loc, m_EditPos, quaternion.RotateY(m_EditYaw));
                return;
            }
            bool rotate = m_RotateKey.WasPerformedThisFrame(), forget = m_ForgetKey.WasPerformedThisFrame();
            if (!rotate && !forget) return;
            var sel = m_Info.selectedEntity;
            if (!m_Taught.TryGetValue(sel, out var spot) || !Teachable(sel, out var location)) return;
            if (forget)
            {
                SceneSpots.All.Remove(spot); SceneSpots.Save(); m_Taught.Remove(sel);
                Log.Info($"teach spot: forgot spot at {spot.Prefab}");
                return;
            }
            var t = em.GetComponentData<Transform>(sel);
            TeachAt(sel, location, t.m_Position, math.mul(quaternion.RotateY(math.radians(15f)), t.m_Rotation));
        }

        /// <summary>The selected vehicle if it stands on scene at a building, else the on-scene vehicle nearest the mouse (60 m).</summary>
        private Entity Pick(out Entity location)
        {
            var em = EntityManager;
            var sel = m_Info.selectedEntity;
            if (em.Exists(sel) && Teachable(sel, out location)) return sel;
            if (em.Exists(sel) && Cordon.IsCordon(sel)) { location = Entity.Null; return sel; }
            Entity best = Entity.Null; location = Entity.Null; float bestD = 60f;
            foreach (var kv in m_Groups)
            {
                if (!em.HasComponent<Game.Buildings.Building>(kv.Key)) continue;
                foreach (var v in kv.Value)
                {
                    if (!em.Exists(v) || !em.HasComponent<Stopped>(v)) continue;
                    var p = em.GetComponentData<Transform>(v).m_Position;
                    if (!Cursor(p.y, out var c)) continue;
                    float d = math.distance(c.xz, p.xz);
                    if (d < bestD) { bestD = d; best = v; location = kv.Key; }
                }
            }
            foreach (var kv in FireAlarmSystem.Scenes)
                foreach (var v in kv.Value.Engines)
                {
                    if (!em.Exists(v) || !AtFire(v, out var fire) || fire != kv.Key) continue;
                    var p = em.GetComponentData<Transform>(v).m_Position;
                    if (!Cursor(p.y, out var c)) continue;
                    float d = math.distance(c.xz, p.xz);
                    if (d < bestD) { bestD = d; best = v; location = kv.Key; }
                }
            foreach (var v in Cordon.Cars)
            {
                if (!em.Exists(v) || em.HasComponent<Deleted>(v)) continue;
                var p = em.GetComponentData<Transform>(v).m_Position;
                if (!Cursor(p.y, out var c)) continue;
                float d = math.distance(c.xz, p.xz);
                if (d < bestD) { bestD = d; best = v; location = Entity.Null; }
            }
            if (best == Entity.Null) Log.Info("teach spot: no vehicle on scene at a building near the mouse");
            return best;
        }

        /// <summary>Glowing box: vehicle footprint plus 0.5 m each side, as one wide overlay line along its heading.</summary>
        private void DrawBox(Entity v, float3 pos, float yaw)
        {
            var prefab = EntityManager.GetComponentData<PrefabRef>(v).m_Prefab;
            var size = EntityManager.HasComponent<ObjectGeometryData>(prefab) ? EntityManager.GetComponentData<ObjectGeometryData>(prefab).m_Size : new float3(2.2f, 2f, 6f);
            float3 fwd = math.forward(quaternion.RotateY(yaw)) * (size.z * 0.5f + 0.5f);
            var buffer = m_Overlay.GetBuffer(out var deps);
            deps.Complete();
            var glow = new UnityEngine.Color(0.2f, 0.9f, 1f, 0.9f);
            var fill = new UnityEngine.Color(0.2f, 0.9f, 1f, 0.25f);
            buffer.DrawLine(glow, fill, 0.35f, 0, new Line3.Segment(pos - fwd, pos + fwd), size.x + 1f, new float2(0f, 0f));
            m_Overlay.AddBufferWriter(default);
        }

        private static string J(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        private static string N(float f) => f.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        private string Name(Entity e) => EntityManager.HasComponent<PrefabRef>(e) ? m_Prefabs.GetPrefab<PrefabBase>(EntityManager.GetComponentData<PrefabRef>(e)).name : "";

        /// <summary>
        /// Snapshot of a taught spot as one JSON object: building (prefab, use, lot size), each road next to it (the
        /// building's front road and the one the vehicle came on): prefab, width, car lanes per direction, parking and
        /// pedestrian lanes, side flags (ParkingSpaces, WideSidewalk, PrimaryBeautification = grass/trees strip, ...),
        /// which side and how far from the centre line the spot is, nearest lane and its kind, distance to both
        /// junctions and whether they have traffic lights; and every static object within 20 m (parked cars, trees,
        /// traffic lights, street lamps, bus stops, props such as postboxes by prefab name) relative to the spot,
        /// flagged when inside the vehicle's footprint.
        /// </summary>
        private string Context(Entity v, Entity location, SceneSpots.Spot spot, float3 pos, quaternion rot)
        {
            var em = EntityManager;
            var sb = new System.Text.StringBuilder("{");
            float3 fwd = math.forward(rot); fwd.y = 0f; fwd = math.normalizesafe(fwd, new float3(0, 0, 1));
            float3 right = new float3(fwd.z, 0f, -fwd.x);
            float length = Length(v) - 1.5f, width = VehicleWidth(v);
            sb.Append($"\"time\":{J(System.DateTime.UtcNow.ToString("o"))},\"kind\":{spot.Kind},\"vehicle\":{J(Name(v))},\"length\":{N(length)},\"width\":{N(width)}");
            sb.Append($",\"local\":[{N(spot.Local.x)},{N(spot.Local.y)},{N(spot.Local.z)}],\"yaw\":{N(math.degrees(spot.Yaw))}");

            // Building
            var bp = em.GetComponentData<PrefabRef>(location).m_Prefab;
            string use = em.HasComponent<Game.Buildings.ResidentialProperty>(location) ? "residential" : em.HasComponent<Game.Buildings.CommercialProperty>(location) ? "commercial"
                : em.HasComponent<Game.Buildings.IndustrialProperty>(location) ? "industrial" : em.HasComponent<Game.Buildings.OfficeProperty>(location) ? "office" : "other";
            if (em.HasComponent<Game.Buildings.ResidentialProperty>(location) && em.HasComponent<Game.Buildings.CommercialProperty>(location)) use = "mixed";
            sb.Append($",\"building\":{{\"prefab\":{J(spot.Prefab)},\"use\":{J(use)}");
            if (em.HasComponent<BuildingData>(bp)) { var lot = em.GetComponentData<BuildingData>(bp).m_LotSize; sb.Append($",\"lot\":[{lot.x},{lot.y}]"); }
            if (em.HasComponent<ObjectGeometryData>(bp)) { var sz = em.GetComponentData<ObjectGeometryData>(bp).m_Size; sb.Append($",\"size\":[{N(sz.x)},{N(sz.y)},{N(sz.z)}]"); }
            sb.Append($",\"distance\":{N(math.distance(pos.xz, em.GetComponentData<Transform>(location).m_Position.xz))}}}");

            // Roads
            var edges = new List<(Entity edge, string why)>();
            if (em.HasComponent<Game.Buildings.Building>(location)) edges.Add((em.GetComponentData<Game.Buildings.Building>(location).m_RoadEdge, "front"));
            if (em.HasComponent<CarCurrentLane>(v))
            {
                var came = Edge(em.GetComponentData<CarCurrentLane>(v).m_Lane); // parking aside keeps the road lane
                if (came != Entity.Null && !edges.Exists(x => x.edge == came)) edges.Add((came, "arrival"));
            }
            sb.Append(",\"roads\":[");
            bool firstRoad = true;
            foreach (var (edge, why) in edges)
            {
                if (edge == Entity.Null || !em.HasComponent<Curve>(edge) || !em.HasComponent<Edge>(edge)) continue;
                var curve = em.GetComponentData<Curve>(edge);
                float d = MathUtils.Distance(curve.m_Bezier.xz, pos.xz, out float et);
                float3 tan = math.normalizesafe(MathUtils.Tangent(curve.m_Bezier, et) * new float3(1, 0, 1));
                float3 off = pos - MathUtils.Position(curve.m_Bezier, et);
                bool rightSide = tan.x * off.z - tan.z * off.x < 0f;
                if (!firstRoad) sb.Append(','); firstRoad = false;
                sb.Append($"{{\"why\":{J(why)},\"prefab\":{J(Name(edge))},\"length\":{N(curve.m_Length)},\"fromCentre\":{N(d)},\"side\":{J(rightSide ? "right" : "left")},\"heading\":{N(math.degrees(math.acos(math.clamp(math.abs(math.dot(tan, fwd)), 0f, 1f))))}");
                if (em.HasComponent<Composition>(edge) && em.HasComponent<NetCompositionData>(em.GetComponentData<Composition>(edge).m_Edge))
                {
                    var c = em.GetComponentData<NetCompositionData>(em.GetComponentData<Composition>(edge).m_Edge);
                    sb.Append($",\"width\":{N(c.m_Width)},\"general\":{J(c.m_Flags.m_General.ToString())},\"leftFlags\":{J(c.m_Flags.m_Left.ToString())},\"rightFlags\":{J(c.m_Flags.m_Right.ToString())}");
                }
                int forward = 0, backward = 0, parkingLanes = 0, walkLanes = 0;
                string nearest = "none"; float nearestD = float.MaxValue, nearestW = 0f;
                if (em.HasBuffer<SubLane>(edge))
                    foreach (var sub in em.GetBuffer<SubLane>(edge, true))
                    {
                        var l = sub.m_SubLane;
                        if (!em.HasComponent<Curve>(l)) continue;
                        var lb = em.GetComponentData<Curve>(l).m_Bezier;
                        string k = em.HasComponent<Game.Net.ParkingLane>(l) ? "parking" : em.HasComponent<PedestrianLane>(l) ? "pedestrian"
                            : em.HasComponent<Game.Net.CarLane>(l) ? "car" : em.HasComponent<Game.Net.TrackLane>(l) ? "track" : null;
                        if (k == null) continue;
                        if (k == "car") { if (math.dot(MathUtils.Tangent(lb, 0.5f), MathUtils.Tangent(curve.m_Bezier, 0.5f)) >= 0f) forward++; else backward++; }
                        else if (k == "parking") parkingLanes++;
                        else if (k == "pedestrian") walkLanes++;
                        float ld = MathUtils.Distance(lb.xz, pos.xz, out _);
                        if (ld < nearestD)
                        {
                            nearestD = ld; nearest = k;
                            var lp = em.GetComponentData<PrefabRef>(l).m_Prefab;
                            nearestW = em.HasComponent<NetLaneData>(lp) ? em.GetComponentData<NetLaneData>(lp).m_Width : 0f;
                        }
                    }
                sb.Append($",\"carLanesForward\":{forward},\"carLanesBackward\":{backward},\"parkingLanes\":{parkingLanes},\"pedestrianLanes\":{walkLanes},\"nearestLane\":{J(nearest)},\"nearestLaneDistance\":{N(nearestD)},\"nearestLaneWidth\":{N(nearestW)}");
                var ends = em.GetComponentData<Edge>(edge);
                foreach (var (node, label) in new[] { (ends.m_Start, "start"), (ends.m_End, "end") })
                {
                    if (!em.HasComponent<Game.Net.Node>(node)) continue;
                    float nd = math.distance(em.GetComponentData<Game.Net.Node>(node).m_Position.xz, pos.xz);
                    int roads = em.HasBuffer<ConnectedEdge>(node) ? em.GetBuffer<ConnectedEdge>(node, true).Length : 0;
                    sb.Append($",\"{label}\":{{\"distance\":{N(nd)},\"roads\":{roads},\"trafficLights\":{(em.HasComponent<Game.Net.TrafficLights>(node) ? "true" : "false")}}}");
                }
                sb.Append('}');
            }
            sb.Append(']');

            // Objects around the spot
            const float reach = 20f;
            var it = new Near { Box = new Bounds2(pos.xz - reach, pos.xz + reach), Found = new List<Entity>() };
            var tree = m_Search.GetStaticSearchTree(readOnly: true, out var deps);
            deps.Complete();
            tree.Iterate(ref it);
            var objects = new List<(float dist, string text)>();
            foreach (var o in it.Found)
            {
                if (!em.Exists(o) || em.HasComponent<Deleted>(o) || !em.HasComponent<Transform>(o) || o == location || em.HasComponent<Game.Buildings.Building>(o)) continue;
                float3 dd = em.GetComponentData<Transform>(o).m_Position - pos;
                float dist = math.length(dd.xz);
                if (dist > reach) continue;
                string cat = em.HasComponent<ParkedCar>(o) ? "parkedCar" : em.HasComponent<Game.Objects.Tree>(o) ? "tree" : em.HasComponent<Game.Objects.TrafficLight>(o) ? "trafficLight"
                    : em.HasComponent<Game.Objects.StreetLight>(o) ? "streetLight" : em.HasComponent<Game.Routes.BusStop>(o) ? "busStop" : "prop";
                float along = math.dot(dd, fwd), side = math.dot(dd, right);
                var op = em.GetComponentData<PrefabRef>(o).m_Prefab;
                var osz = em.HasComponent<ObjectGeometryData>(op) ? em.GetComponentData<ObjectGeometryData>(op).m_Size : new float3(0.5f);
                bool inside = math.abs(along) < length * 0.5f + osz.z * 0.5f && math.abs(side) < width * 0.5f + osz.x * 0.5f;
                objects.Add((dist, $"{{\"type\":{J(cat)},\"prefab\":{J(Name(o))},\"along\":{N(along)},\"side\":{N(side)},\"distance\":{N(dist)},\"inFootprint\":{(inside ? "true" : "false")}}}"));
            }
            objects.Sort((a, b) => a.dist.CompareTo(b.dist));
            sb.Append(",\"objects\":[").Append(string.Join(",", objects.Take(60).Select(x => x.text))).Append("]}");
            return sb.ToString();
        }

        /// <summary>
        /// Cordon car dragged in the editor: moved for this fire only, not saved as a spot (a cordon belongs to a
        /// junction, not to a building type). Its snapshot (kind "cordon", local = offset from where the mod put it, in
        /// the car's own frame) goes to the context file, so cordon placement rules can be learned from it later.
        /// </summary>
        private void MoveCordon(Entity v, float3 pos, quaternion rot)
        {
            var em = EntityManager;
            var before = em.GetComponentData<Transform>(v);
            var fire = ResponderDispatchSystem.HeldAt.TryGetValue(v, out var l) ? l : Entity.Null;
            var (local, yaw) = SceneSpots.ToLocal(pos, rot, before.m_Position, before.m_Rotation);
            var spot = new SceneSpots.Spot { Prefab = fire != Entity.Null && em.Exists(fire) ? PrefabName(fire) : "", Kind = 5, Local = local, Yaw = yaw };
            try { if (fire != Entity.Null && em.Exists(fire)) SceneSpots.AppendContext(Context(v, fire, spot, pos, rot)); }
            catch (System.Exception ex) { Log.Warn(ex, "teach spot: cordon context failed"); }
            Cordon.Move(em, v, pos, rot);
            Log.Info($"teach spot: cordon car={v.Index} moved by {local} yaw {math.degrees(yaw):0} (not saved as a spot)");
        }

        private void TeachAt(Entity v, Entity location, float3 pos, quaternion rot)
        {
            var em = EntityManager;
            var b = em.GetComponentData<Transform>(location);
            if (!m_Taught.TryGetValue(v, out var spot)) { spot = new SceneSpots.Spot { Prefab = PrefabName(location), Kind = Kind(v) }; SceneSpots.All.Add(spot); }
            (spot.Local, spot.Yaw) = SceneSpots.ToLocal(pos, rot, b.m_Position, b.m_Rotation);
            SceneSpots.Save();
            try { SceneSpots.AppendContext(Context(v, location, spot, pos, rot)); } // before Place: what stood there before us
            catch (System.Exception ex) { Log.Warn(ex, "teach spot: context failed"); }
            if (m_Parked.ContainsKey(v)) Restore(v);
            Place(v, pos, rot, Length(v));
            m_Taught[v] = spot;
            Log.Info($"teach spot: {spot.Prefab} kind {spot.Kind} at {spot.Local} yaw {math.degrees(spot.Yaw):0}");
        }

        /// <summary>
        /// A vehicle parked beside the road must never hold up traffic. Seen in game: an ambulance driving past one on the
        /// sidewalk stopped behind it. Each update the parked vehicle is taken out of its lane's buffer again (in case
        /// a vanilla system put it back), and any car that still names it as blocker drives on (vanilla IgnoreBlocker).
        /// </summary>
        private void KeepOffLanes()
        {
            var em = EntityManager;
            var aside = new HashSet<Entity>();
            foreach (var kv in m_Spots) if (kv.Value.length > 0f && em.Exists(kv.Key) && !em.HasComponent<Moving>(kv.Key)) aside.Add(kv.Key);
            if (aside.Count == 0) return;
            foreach (var v in aside)
            {
                var lane = em.GetComponentData<CarCurrentLane>(v);
                if (em.HasBuffer<LaneObject>(lane.m_Lane)) NetUtils.RemoveLaneObject(em.GetBuffer<LaneObject>(lane.m_Lane), v);
                if (em.HasBuffer<LaneObject>(lane.m_ChangeLane)) NetUtils.RemoveLaneObject(em.GetBuffer<LaneObject>(lane.m_ChangeLane), v);
            }
            if (m_Blocked == default) m_Blocked = GetEntityQuery(ComponentType.ReadOnly<Car>(), ComponentType.ReadOnly<Blocker>(), ComponentType.ReadWrite<CarCurrentLane>(),
                ComponentType.ReadOnly<Moving>(), ComponentType.Exclude<Deleted>());
            using var cars = m_Blocked.ToEntityArray(Unity.Collections.Allocator.Temp);
            using var blockers = m_Blocked.ToComponentDataArray<Blocker>(Unity.Collections.Allocator.Temp);
            for (int i = 0; i < cars.Length; i++)
            {
                if (!aside.Contains(blockers[i].m_Blocker)) continue;
                var cl = em.GetComponentData<CarCurrentLane>(cars[i]);
                if ((cl.m_LaneFlags & CarLaneFlags.IgnoreBlocker) != 0) continue;
                cl.m_LaneFlags |= CarLaneFlags.IgnoreBlocker;
                em.SetComponentData(cars[i], cl);
                Log.Debug($"car={cars[i].Index} released, blocker unit={m_Units.CallsignOf(blockers[i].m_Blocker)} is parked off road");
            }
        }

        private readonly HashSet<Entity> m_Joined = new HashSet<Entity>(); // followers already lined up behind their leader
        private Dictionary<Entity, List<Entity>> m_Groups = new Dictionary<Entity, List<Entity>>(); // last update's groups

        /// <summary>
        /// Vanilla gives an address only two path ends, so a third vehicle drives up behind whoever stands at its end and
        /// never "arrives" (no EndReached: no care, no hold, no queueing). If it has stopped right behind a vehicle of the
        /// same call, its path ends where it stands. Vanilla then stops it as arrived and the group lines it up next update.
        /// Also called by ResponderDispatchSystem for its cars on the way.
        /// </summary>
        public void ArriveIfQueued(Entity v, Entity location)
        {
            var em = EntityManager;
            if (location == Entity.Null || !m_Groups.TryGetValue(location, out var group) || em.HasComponent<Stopped>(v)) return;
            if (!em.HasComponent<CarCurrentLane>(v) || !em.HasComponent<PathOwner>(v) || !em.HasComponent<Transform>(location)) return;
            var lane = em.GetComponentData<CarCurrentLane>(v);
            var po = em.GetComponentData<PathOwner>(v);
            if (VehicleUtils.PathEndReached(lane) || (po.m_State & (PathFlags.Pending | PathFlags.Obsolete | PathFlags.Updated)) != 0) return;
            if (em.HasComponent<Moving>(v) && math.length(em.GetComponentData<Moving>(v).m_Velocity) > 0.5f) return;
            var pos = em.GetComponentData<Transform>(v).m_Position;
            if (math.distance(pos.xz, em.GetComponentData<Transform>(location).m_Position.xz) > OnSceneCareSystem.SceneRadius(em, location)) return; // like OnSceneCareSystem.OnScene
            // ponytail: "behind" = within one vehicle length + 6 m of a stopped group vehicle's road position, direction not checked.
            bool queued = false;
            foreach (var o in group)
            {
                if (o == v || !em.Exists(o) || !em.HasComponent<Stopped>(o)) continue;
                var road = m_Parked.TryGetValue(o, out var t) ? t.m_Position : em.GetComponentData<Transform>(o).m_Position;
                if (math.distance(road.xz, pos.xz) < Length(v) + 6f) { queued = true; break; }
            }
            if (!queued) return;
            EndPathHere(v);
            Log.Debug($"unit={m_Units.CallsignOf(v)} behind scene group, counts as arrived");
        }

        /// <summary>The vehicle's path ends where it stands: vanilla then stops it as arrived. Also used for fire engines
        /// stuck behind others near their fire (FireAlarmSystem).</summary>
        public void EndPathHere(Entity v)
        {
            var em = EntityManager;
            var lane = em.GetComponentData<CarCurrentLane>(v);
            var po = em.GetComponentData<PathOwner>(v);
            lane.m_LaneFlags = (lane.m_LaneFlags | CarLaneFlags.EndOfPath | CarLaneFlags.EndReached) & ~(CarLaneFlags.ParkingSpace | CarLaneFlags.Waypoint);
            lane.m_CurvePosition = new float3(lane.m_CurvePosition.x); // stop here
            em.SetComponentData(v, lane);
            if (em.HasBuffer<CarNavigationLane>(v)) em.GetBuffer<CarNavigationLane>(v).Clear();
            if (em.HasBuffer<PathElement>(v)) { po.m_ElementIndex = em.GetBuffer<PathElement>(v).Length; em.SetComponentData(v, po); }
        }

        /// <summary>Fire engines at a fire (FireAlarmSystem): <paramref name="follower"/> stands <paramref name="gap"/> m behind <paramref name="leader"/>.</summary>
        public void LineUpBehind(Entity follower, Entity leader, float gap) => JoinGroup(follower, leader, gap, anyDistance: true);
        public float VehicleLength(Entity e) => Length(e);

        /// <summary>
        /// Moves a stopped follower onto the leader's lane, <paramref name="gap"/> metres behind the leader's road position
        /// (also when the leader itself is parked aside). The lane is taken over too, so the follower departs from there.
        /// </summary>
        /// <param name="anyDistance">Fire engines (held by FireAlarmSystem): joins the row even from another segment far away.</param>
        private void JoinGroup(Entity follower, Entity leader, float gap, bool anyDistance = false)
        {
            var em = EntityManager;
            if (!m_Joined.Add(follower)) return;
            var road = m_Parked.TryGetValue(leader, out var parkedFrom) ? parkedFrom : em.GetComponentData<Transform>(leader);
            var queuePos = road.m_Position - math.forward(road.m_Rotation) * gap;
            if (math.distance(em.GetComponentData<Transform>(follower).m_Position.xz, queuePos.xz) < 4f) return; // already in place
            var rl = em.GetComponentData<CarCurrentLane>(leader);
            // Same road segment: drive-in distance, fine. Elsewhere (other path end of the address) it stays put.
            if (!anyDistance && TooFar(follower, queuePos) && Edge(em.GetComponentData<CarCurrentLane>(follower).m_Lane) != Edge(rl.m_Lane)) return;
            if (!em.HasComponent<Curve>(rl.m_Lane) || !em.HasBuffer<LaneObject>(rl.m_Lane)) return;

            float laneLength = math.max(1f, em.GetComponentData<Curve>(rl.m_Lane).m_Length);
            bool forward = rl.m_CurvePosition.z >= rl.m_CurvePosition.x;
            float t = math.saturate(rl.m_CurvePosition.x + (forward ? -gap : gap) / laneLength);

            var fl = em.GetComponentData<CarCurrentLane>(follower);
            if (em.HasBuffer<LaneObject>(fl.m_Lane)) NetUtils.RemoveLaneObject(em.GetBuffer<LaneObject>(fl.m_Lane), follower);
            if (em.HasBuffer<LaneObject>(fl.m_ChangeLane)) NetUtils.RemoveLaneObject(em.GetBuffer<LaneObject>(fl.m_ChangeLane), follower);
            fl.m_Lane = rl.m_Lane;
            fl.m_ChangeLane = Entity.Null;
            fl.m_CurvePosition = new float3(t); // end-of-path flags stay: still "arrived"
            em.SetComponentData(follower, fl);
            if (em.HasBuffer<CarNavigationLane>(follower)) em.GetBuffer<CarNavigationLane>(follower).Clear(); // lanes of the old approach
            NetUtils.AddLaneObject(em.GetBuffer<LaneObject>(rl.m_Lane), follower, new float2(t));

            em.SetComponentData(follower, new Transform(queuePos, road.m_Rotation));
            if (!em.HasComponent<Updated>(follower)) em.AddComponent<Updated>(follower);
            var line = $"unit={m_Units.CallsignOf(follower)} lining up behind={m_Units.CallsignOf(leader)} gap={gap:0}m";
            if (anyDistance) Log.Info(line); else Log.Debug(line);
        }

        private readonly Dictionary<Entity, CornerSpot> m_Anchors = new Dictionary<Entity, CornerSpot>(); // parked vehicle -> where it stands

        /// <summary>For ResponderDispatchSystem: it releases a held car only once the car is back on its lane.</summary>
        public bool IsParked(Entity e) => m_Parked.ContainsKey(e);

        private bool TryParkAtCorner(Entity e, float groupLength, Entity location, bool parkingOnly)
        {
            if (location == Entity.Null || !Mod.Setting.ParkAtCrossing || OnPedestrianStreet(e)) return false;
            var node = NearbyIntersection(e);
            if (node == Entity.Null) return false;
            var em = EntityManager;
            float3 from = em.HasComponent<Transform>(location) ? em.GetComponentData<Transform>(location).m_Position : em.GetComponentData<Transform>(e).m_Position;
            if (!TryCorner(node, e, Length(e), groupLength, from, parkingOnly, out var spot)) return false;
            ParkAtCorner(e, node, spot);
            return true;
        }

        private bool OnPedestrianStreet(Entity e) => EmergencyLaneSystem.IsPedestrianStreet(EntityManager, EntityManager.GetComponentData<CarCurrentLane>(e).m_Lane);

        private bool Ready(Entity e) => EntityManager.HasComponent<Stopped>(e) && (ResponderDispatchSystem.HeldAt.ContainsKey(e) || OnSceneCareSystem.OnScene(EntityManager, e));

        /// <summary>
        /// Priority: 1. sidewalk (ambulance, NEF, police only), 2. parking lane (next to it, else at the corner),
        /// 3. kerb lane of a road with 2+ lanes in its direction (stays a lane obstacle, traffic passes on the other lane),
        /// 4. pavement at an intersection corner (not fire/other), 5. stays on the road.
        /// </summary>
        private void Park(Entity e, float groupLength, Entity location)
        {
            var em = EntityManager;
            var lane = em.GetComponentData<CarCurrentLane>(e);
            var t = em.GetComponentData<Transform>(e);
            if (EmergencyLaneSystem.IsPedestrianStreet(em, lane.m_Lane))
            {
                // Edge of the walkway if there is room, else where it stands.
                if (TryFindSidewalk(lane.m_Lane, t.m_Position, true, out var psw, out var pst, out var pRoad)
                    && ParkOnSidewalk(e, Edge(lane.m_Lane), psw, pst, pRoad, t.m_Rotation, "am Rand der Fußgängerzone")) return;
                Log.Debug($"unit={m_Units.CallsignOf(e)} pedestrian zone, staying put");
                m_Parked[e] = t; m_Spots[e] = (float3.zero, 0f); // whole street is walkway: stop where it is
                return;
            }
            // The first vehicle of a call moves up a bit past the address, so the others line up behind it at the
            // address instead of beyond it. Its own spot is the fallback.
            // ponytail: fixed distance; with a long expected convoy it could scale with the dispatched units.
            var spots = location != Entity.Null
                ? new[] { t.m_Position + math.forward(t.m_Rotation) * LeaderAdvance, t.m_Position }
                : new[] { t.m_Position };
            var edge = Edge(lane.m_Lane);
            Bezier4x3 sidewalk; float st; float3 toRoad;
            // Learned from the taught spots (scene-spots-context.jsonl): ambulances, NEFs and police stand on the
            // sidewalk even where there is a parking lane; fire engines and the rest stay on the road, never the sidewalk.
            bool kerbside = Kind(e) < 3;
            if (kerbside)
                foreach (var at in spots)
                    if (TryFindSidewalk(lane.m_Lane, at, true, out sidewalk, out st, out toRoad) && ParkOnSidewalk(e, edge, sidewalk, st, toRoad, t.m_Rotation, "auf dem Gehsteig")) return;
            foreach (var at in spots)
                if (TryParkingLaneNear(e, at, out var slot)) { ParkAtCorner(e, Entity.Null, slot); return; }
            if (TryParkAtCorner(e, groupLength, location, true)) return;
            bool tram = HasTracks(edge); // a stopped car on tram tracks blocks the tram until vanilla despawns it
            if (!tram && KerbLaneOfMultiLane(lane.m_Lane, edge))
            {
                Log.Debug($"unit={m_Units.CallsignOf(e)} staying in right lane, traffic passes");
                m_Parked[e] = t; m_Spots[e] = (float3.zero, 0f); OnRoad.Add(e); // stays in the lane buffer: others change lanes
                return;
            }
            if (kerbside && TryParkAtCorner(e, groupLength, location, false)) return; // corner = pavement
            if (kerbside) foreach (var at in spots)
                if (TryFindSidewalk(lane.m_Lane, at, true, out sidewalk, out st, out toRoad) && ParkOnSidewalk(e, edge, sidewalk, st, toRoad, t.m_Rotation, "auf Gehsteig hinter Parkspur")) return;
            Log.Debug($"unit={m_Units.CallsignOf(e)} no free spot off road, staying on road{(tram ? " (tram tracks!)" : "")}");
            m_Parked[e] = t; m_Spots[e] = (float3.zero, 0f); OnRoad.Add(e); // decided: stays on the road
        }

        private bool ParkOnSidewalk(Entity e, Entity edge, Bezier4x3 sidewalk, float st, float3 toRoad, quaternion rotation, string where)
        {
            float length = Length(e);
            if (!TryFreeSpot(edge, sidewalk, st, VehicleWidth(e), length, out float3 spot, out float spotT)) return false;
            Place(e, spot, rotation, length);
            m_Anchors[e] = new CornerSpot { Pos = spot, Rot = rotation, Curve = sidewalk, LaneT = spotT, ToRoad = toRoad, Forward = math.forward(rotation), Edge = edge };
            Log.Debug($"unit={m_Units.CallsignOf(e)} parking {where}");
            return true;
        }

        /// <summary>
        /// Parks a follower in the same kind of spot as its leader (parking lane or sidewalk): queued behind it, else -
        /// crosswalk or taken places behind - in front of it.
        /// </summary>
        private bool ParkBehind(Entity e, Entity leader, CornerSpot anchor)
        {
            float length = Length(e), laneLength = math.max(1f, MathUtils.Length(anchor.Curve));
            float back = math.dot(anchor.Forward, MathUtils.Tangent(anchor.Curve, anchor.LaneT)) > 0f ? -1f : 1f; // against the leader's heading
            float behind = (Length(leader) + length) * 0.5f;
            foreach (float dir in new[] { back, -back })
            {
                string where = dir == back ? "hinter" : "vor";
                for (int k = 0; k < 6; k++) // the first free place in the queue
                {
                    float ct = anchor.LaneT + dir * (behind + k * length) / laneLength;
                    if (ct < 0.02f || ct > 0.98f) break;
                    if (anchor.ParkingLane != Entity.Null)
                    {
                        if (!TryParkingSlot(anchor.ParkingLane, anchor.Curve, ct, -anchor.ToRoad, anchor.Forward, e, out var slot) || TooFar(e, slot.Pos)) continue;
                        ParkAtCorner(e, Entity.Null, slot, $" {where} {m_Units.CallsignOf(leader)}");
                        return true;
                    }
                    if (!AwayFromEnds(ct, laneLength, length)) break; // this way the queue would reach the crosswalk
                    if (!OffRoad(anchor.Edge, MathUtils.Position(anchor.Curve, ct), VehicleWidth(e), out float3 pos) || !SpotFree(pos, length, anchor.Forward, VehicleWidth(e)) || TooFar(e, pos)) continue;
                    var along = quaternion.LookRotationSafe(anchor.Forward, math.up()); // parallel, also behind an angled leader
                    Place(e, pos, along, length);
                    m_Anchors[e] = new CornerSpot { Pos = pos, Rot = along, Curve = anchor.Curve, LaneT = ct, ToRoad = anchor.ToRoad, Forward = anchor.Forward, Edge = anchor.Edge };
                    Log.Debug($"unit={m_Units.CallsignOf(e)} parking on sidewalk {where} {m_Units.CallsignOf(leader)}");
                    return true;
                }
            }
            return false;
        }

        private void Restore(Entity e)
        {
            var em = EntityManager;
            var t = m_Parked[e];
            bool moved = m_Spots.TryGetValue(e, out var s) && s.length > 0f;
            m_Parked.Remove(e); m_Spots.Remove(e); m_Anchors.Remove(e); OnRoad.Remove(e); m_LotSlot.Remove(e); m_Taught.Remove(e);
            if (m_ParkLane.TryGetValue(e, out var parkLane))
            {
                m_ParkLane.Remove(e);
                if (em.HasBuffer<LaneObject>(parkLane)) NetUtils.RemoveLaneObject(em.GetBuffer<LaneObject>(parkLane), e);
            }
            if (!moved) return; // stayed on the road
            if (!em.Exists(e) || em.HasComponent<Deleted>(e)) return;
            // Already driving: movement systems own the transform and re-add the lane object themselves.
            if (em.HasComponent<Moving>(e)) return;
            em.SetComponentData(e, t);
            if (!em.HasComponent<Updated>(e)) em.AddComponent<Updated>(e);
            var lane = em.GetComponentData<CarCurrentLane>(e);
            if (em.HasBuffer<LaneObject>(lane.m_Lane))
            {
                var buffer = em.GetBuffer<LaneObject>(lane.m_Lane);
                NetUtils.RemoveLaneObject(buffer, e); // no duplicates
                NetUtils.AddLaneObject(buffer, e, lane.m_CurvePosition.xy);
            }
            Log.Debug($"unit={m_Units.CallsignOf(e)} leaving sidewalk, back on road");
        }

        private bool OnTramRoad(Entity v) => EntityManager.HasComponent<CarCurrentLane>(v) && HasTracks(Edge(EntityManager.GetComponentData<CarCurrentLane>(v).m_Lane));

        /// <summary>True if <paramref name="edge"/> carries tracks that a transport line (tram) runs on.</summary>
        // ponytail: scans every line segment's path per call; only runs when a unit parks.
        private bool HasTracks(Entity edge)
        {
            var em = EntityManager;
            if (edge == Entity.Null || !em.HasBuffer<SubLane>(edge)) return false;
            var tracks = new HashSet<Entity>();
            foreach (var sub in em.GetBuffer<SubLane>(edge, true))
                if (em.HasComponent<Game.Net.TrackLane>(sub.m_SubLane)) tracks.Add(sub.m_SubLane);
            if (tracks.Count == 0) return false;
            using var segs = m_RouteSegments.ToEntityArray(Unity.Collections.Allocator.Temp);
            foreach (var seg in segs)
                foreach (var pe in em.GetBuffer<PathElement>(seg, true))
                    if (tracks.Contains(pe.m_Target)) return true;
            return false;
        }

        /// <summary>
        /// True if <paramref name="carLane"/> is the outermost of 2+ car lanes running its way on <paramref name="edge"/>.
        /// ponytail: direction by tangent dot product; one-way and two-way roads alike, inner-lane vehicles are not moved.
        /// </summary>
        private bool KerbLaneOfMultiLane(Entity carLane, Entity edge)
        {
            var em = EntityManager;
            if (!em.HasComponent<Curve>(carLane) || !em.HasComponent<Curve>(edge) || !em.HasBuffer<SubLane>(edge)) return false;
            var edgeBez = em.GetComponentData<Curve>(edge).m_Bezier;
            float3 mid = MathUtils.Position(edgeBez, 0.5f), dir = MathUtils.Tangent(em.GetComponentData<Curve>(carLane).m_Bezier, 0.5f);
            int count = 0; float maxOff = -1f, ownOff = 0f;
            foreach (var sub in em.GetBuffer<SubLane>(edge, true))
            {
                var l = sub.m_SubLane;
                if (!em.HasComponent<Game.Net.CarLane>(l) || !em.HasComponent<Curve>(l)) continue;
                var bez = em.GetComponentData<Curve>(l).m_Bezier;
                if (math.dot(MathUtils.Tangent(bez, 0.5f).xz, dir.xz) <= 0f) continue;
                count++;
                MathUtils.Distance(bez, mid, out float lt);
                float off = math.distance(MathUtils.Position(bez, lt).xz, mid.xz);
                maxOff = math.max(maxOff, off);
                if (l == carLane) ownOff = off;
            }
            return count >= 2 && ownOff >= maxOff - 0.5f;
        }

        /// <summary>Sidewalk next to the vehicle; only on a side without parking spaces unless <paramref name="allowParkingSide"/>.</summary>
        private bool TryFindSidewalk(Entity carLane, float3 pos, bool allowParkingSide, out Bezier4x3 sidewalk, out float sidewalkT, out float3 toRoad)
        {
            var em = EntityManager;
            sidewalk = default; sidewalkT = 0f; toRoad = float3.zero;
            if (!em.HasComponent<Owner>(carLane)) return false;
            var edge = em.GetComponentData<Owner>(carLane).m_Owner;
            if (!em.HasComponent<Composition>(edge) || !em.HasComponent<Curve>(edge) || !em.HasBuffer<SubLane>(edge)) return false;

            float best = float.MaxValue; float3 nearest = default;
            foreach (var sub in em.GetBuffer<SubLane>(edge))
            {
                if (!em.HasComponent<PedestrianLane>(sub.m_SubLane) || !em.HasComponent<Curve>(sub.m_SubLane)) continue;
                var bez = em.GetComponentData<Curve>(sub.m_SubLane).m_Bezier;
                float d = MathUtils.Distance(bez, pos, out float t);
                if (d < best) { best = d; nearest = MathUtils.Position(bez, t); sidewalk = bez; sidewalkT = t; }
            }
            if (best > 12f) return false; // ponytail: no sidewalk near the vehicle (median lane etc.)

            var edgeBez = em.GetComponentData<Curve>(edge).m_Bezier;
            MathUtils.Distance(edgeBez, pos, out float et);
            float3 dir = MathUtils.Tangent(edgeBez, et);
            float3 off = nearest - MathUtils.Position(edgeBez, et);
            bool right = dir.x * off.z - dir.z * off.x < 0f; // Unity is left-handed: looking along +z, +x is right
            var comp = em.GetComponentData<Composition>(edge).m_Edge;
            if (!em.HasComponent<NetCompositionData>(comp)) return false;
            var side = right ? em.GetComponentData<NetCompositionData>(comp).m_Flags.m_Right : em.GetComponentData<NetCompositionData>(comp).m_Flags.m_Left;
            if (!allowParkingSide && (side & CompositionFlags.Side.ParkingSpaces) != 0) return false;

            toRoad = pos - nearest; toRoad.y = 0;
            toRoad = math.lengthsq(toRoad) > 0.01f ? math.normalize(toRoad) : float3.zero;
            return true;
        }

        /// <summary>
        /// Spot on the sidewalk next to the vehicle (fully off the carriageway, see OffRoad) that no other parked
        /// vehicle occupies. Tries right next to it first, then one vehicle length ahead/behind, then two.
        /// </summary>
        private bool TryFreeSpot(Entity edge, Bezier4x3 sidewalk, float t, float width, float length, out float3 spot, out float spotT)
        {
            float laneLength = math.max(MathUtils.Length(sidewalk), 1f);
            spotT = t;
            foreach (int step in new[] { 0, 1, -1, 2, -2, 3, -3, 4, -4 })
            {
                float ct = t + step * length / laneLength;
                spotT = ct;
                if (!AwayFromEnds(ct, laneLength, length)) continue; // stay on this sidewalk, off the crossing
                if (OffRoad(edge, MathUtils.Position(sidewalk, ct), width, out spot) && SpotFree(spot, length, MathUtils.Tangent(sidewalk, ct), width)) return true;
            }
            spot = default;
            return false;
        }

        private const float KerbMargin = 0.3f; // a vehicle on the sidewalk keeps its road-side edge this far behind the kerb

        /// <summary>
        /// Position beside <paramref name="p"/> (a point on a sidewalk of <paramref name="edge"/>) where a vehicle of
        /// <paramref name="width"/> stands fully off the carriageway: its road-side edge KerbMargin behind the kerb, the
        /// outer edge of the outermost car or parking lane on that side. Centring it on the footpath left wide vehicles
        /// half on the road, where passing cars drove through or stopped at it. False when the sidewalk is too narrow:
        /// the vehicle would reach past the lot line into a front garden.
        /// </summary>
        private bool OffRoad(Entity edge, float3 p, float width, out float3 pos)
        {
            var em = EntityManager;
            pos = p;
            if (!em.HasComponent<Curve>(edge) || !em.HasBuffer<SubLane>(edge) || !em.HasComponent<Composition>(edge)) return false;
            var comp = em.GetComponentData<Composition>(edge).m_Edge;
            if (!em.HasComponent<NetCompositionData>(comp)) return false;
            float roadHalf = em.GetComponentData<NetCompositionData>(comp).m_Width * 0.5f; // up to the lot line
            var edgeBez = em.GetComponentData<Curve>(edge).m_Bezier;
            MathUtils.Distance(edgeBez, p, out float et);
            float3 centre = MathUtils.Position(edgeBez, et);
            float3 outward = p - centre; outward.y = 0f;
            if (math.lengthsq(outward) < 0.01f) return false;
            outward = math.normalize(outward);
            float kerb = 0f;
            foreach (var sub in em.GetBuffer<SubLane>(edge, true))
            {
                var l = sub.m_SubLane;
                if (!em.HasComponent<Game.Net.CarLane>(l) && !em.HasComponent<Game.Net.ParkingLane>(l)) continue;
                if (!em.HasComponent<Curve>(l) || !em.HasComponent<PrefabRef>(l)) continue;
                var bez = em.GetComponentData<Curve>(l).m_Bezier;
                MathUtils.Distance(bez, centre, out float lt);
                float offset = math.dot(MathUtils.Position(bez, lt) - centre, outward);
                if (offset <= 0f) continue; // other side of the road
                var prefab = em.GetComponentData<PrefabRef>(l).m_Prefab;
                float half = em.HasComponent<NetLaneData>(prefab) ? em.GetComponentData<NetLaneData>(prefab).m_Width * 0.5f : 1.5f;
                kerb = math.max(kerb, offset + half);
            }
            // Narrow sidewalk: give up the kerb margin and up to 0.5 m past the lot line, then pull half onto it: refused
            // only when more than half the vehicle would stay on the road (or stood deep in a front garden - seen in game).
            // ponytail: half on, it is off the lane buffer, so passing cars clip its road-side half instead of waiting.
            float centreOff = math.min(kerb + KerbMargin + width * 0.5f, roadHalf + 0.5f - width * 0.5f);
            if (centreOff < kerb - 0.1f) return false;
            pos = centre + outward * centreOff;
            pos.y = p.y;
            return true;
        }

        private const float EndClearance = 8f; // metres kept free at both ends of a sidewalk: crosswalk and corner

        /// <summary>True if <paramref name="t"/> on a sidewalk of that length is clear of the crosswalks at its ends.</summary>
        private static bool AwayFromEnds(float t, float laneLength, float length) =>
            t * laneLength >= EndClearance + length * 0.5f && (1f - t) * laneLength >= EndClearance + length * 0.5f;

        // ---- Crossing corners: a group's leader parks at a corner of the nearest intersection ----

        private readonly Dictionary<Entity, Entity> m_ParkLane = new Dictionary<Entity, Entity>(); // vehicle -> parking lane it occupies

        /// <summary>
        /// Where a vehicle parks. Curve/LaneT is the lane it stands on (parking lane or sidewalk), Forward the direction
        /// along it the vehicle faces and ToRoad points from there to the carriageway; followers queue along Curve.
        /// </summary>
        private struct CornerSpot { public float3 Pos, ToRoad, Forward; public quaternion Rot; public Entity ParkingLane, Edge; public Bezier4x3 Curve; public float LaneT; public bool Angled; }

        /// <summary>Intersection (3+ roads) within 60 m whose road the vehicle stands on.</summary>
        private Entity NearbyIntersection(Entity e)
        {
            var em = EntityManager;
            var lane = em.GetComponentData<CarCurrentLane>(e).m_Lane;
            if (!em.HasComponent<Owner>(lane)) return Entity.Null;
            var edge = em.GetComponentData<Owner>(lane).m_Owner;
            if (!em.HasComponent<Edge>(edge)) return Entity.Null;
            var pos = em.GetComponentData<Transform>(e).m_Position;
            var ed = em.GetComponentData<Edge>(edge);
            Entity best = Entity.Null; float bestDist = 60f;
            foreach (var node in new[] { ed.m_Start, ed.m_End })
            {
                if (!em.HasComponent<Node>(node) || !em.HasBuffer<ConnectedEdge>(node) || em.GetBuffer<ConnectedEdge>(node).Length < 3) continue;
                float d = math.distance(em.GetComponentData<Node>(node).m_Position.xz, pos.xz);
                if (d < bestDist) { bestDist = d; best = node; }
            }
            return best;
        }

        /// <summary>
        /// Free corner of the intersection closest to <paramref name="from"/>: a parking lane slot, a wide sidewalk or a
        /// grass strip on one side of a connected road, just past the crosswalk. Only roads long enough for the whole
        /// group (<paramref name="groupLength"/> metres queued behind the corner) count.
        /// </summary>
        private bool TryCorner(Entity node, Entity vehicle, float length, float groupLength, float3 from, bool parkingOnly, out CornerSpot best)
        {
            var em = EntityManager;
            best = default;
            float bestScore = float.MaxValue;
            foreach (var ce in em.GetBuffer<ConnectedEdge>(node, true).ToNativeArray(Unity.Collections.Allocator.Temp))
            {
                var edge = ce.m_Edge;
                if (!em.HasComponent<Edge>(edge) || !em.HasComponent<Curve>(edge) || !em.HasComponent<Composition>(edge) || !em.HasBuffer<SubLane>(edge)) continue;
                var comp = em.GetComponentData<Composition>(edge).m_Edge;
                if (!em.HasComponent<NetCompositionData>(comp)) continue;
                var flags = em.GetComponentData<NetCompositionData>(comp).m_Flags;
                var edgeCurve = em.GetComponentData<Curve>(edge);
                bool atStart = em.GetComponentData<Edge>(edge).m_Start == node;
                // ponytail: 8 m clears a normal crosswalk; very wide junctions may need more.
                float fromNode = 8f + length * 0.5f;
                // Too short a road, or the group would reach the crosswalk at the far end.
                if (fromNode > edgeCurve.m_Length * 0.45f || 16f + groupLength > edgeCurve.m_Length) continue;
                float et = atStart ? fromNode / edgeCurve.m_Length : 1f - fromNode / edgeCurve.m_Length;
                float3 edgePos = MathUtils.Position(edgeCurve.m_Bezier, et);
                float3 tangent = math.normalizesafe(MathUtils.Tangent(edgeCurve.m_Bezier, et) * new float3(1, 0, 1));
                quaternion rot = quaternion.LookRotationSafe(atStart ? -tangent : tangent, math.up()); // facing the junction

                foreach (bool right in new[] { true, false })
                {
                    var side = right ? flags.m_Right : flags.m_Left;
                    bool parking = (side & CompositionFlags.Side.ParkingSpaces) != 0;
                    bool open = (side & (CompositionFlags.Side.WideSidewalk | CompositionFlags.Side.PrimaryBeautification)) != 0;
                    if (parkingOnly != parking) continue; // no parking lane: parallel on a wide sidewalk, else at 45 degrees
                    // Lane of that kind on that side, nearest to the corner point.
                    Entity laneEntity = Entity.Null; float laneT = 0f, laneDist = 15f; Bezier4x3 laneBez = default;
                    foreach (var sub in em.GetBuffer<SubLane>(edge, true))
                    {
                        var l = sub.m_SubLane;
                        if (!em.HasComponent<Curve>(l) || !(parking ? em.HasComponent<Game.Net.ParkingLane>(l) : em.HasComponent<PedestrianLane>(l))) continue;
                        var bez = em.GetComponentData<Curve>(l).m_Bezier;
                        float d = MathUtils.Distance(bez, edgePos, out float t);
                        float3 off = MathUtils.Position(bez, t) - edgePos;
                        if ((tangent.x * off.z - tangent.z * off.x < 0f) != right) continue; // other side of the road
                        if (d < laneDist) { laneDist = d; laneEntity = l; laneT = t; laneBez = bez; }
                    }
                    if (laneEntity == Entity.Null) continue;
                    float3 pos = MathUtils.Position(laneBez, laneT);
                    CornerSpot candidate;
                    if (parking)
                    {
                        float3 outward = pos - edgePos; outward.y = 0;
                        if (!TryParkingSlot(laneEntity, laneBez, laneT, math.normalizesafe(outward), math.forward(rot), vehicle, out candidate)) continue;
                    }
                    else
                    {
                        float3 toRoad = edgePos - pos; toRoad.y = 0;
                        toRoad = math.normalizesafe(toRoad);
                        float w = VehicleWidth(vehicle);
                        if (open && OffRoad(edge, pos, w, out var par) && SpotFree(par, length, math.forward(rot), w))
                            candidate = new CornerSpot { Pos = par, Rot = rot, Curve = laneBez, LaneT = laneT, ToRoad = toRoad, Forward = math.forward(rot), Edge = edge };
                        else if (AngledOnSidewalk(edge, pos, math.forward(rot), -toRoad, length, w, out var ap, out var ar))
                            candidate = new CornerSpot { Pos = ap, Rot = ar, Curve = laneBez, LaneT = laneT, ToRoad = toRoad, Forward = math.forward(rot), Edge = edge, Angled = true };
                        else continue;
                    }
                    if (TooFar(vehicle, candidate.Pos)) continue;
                    float score = math.distance(candidate.Pos, from);
                    if (score < bestScore) { bestScore = score; best = candidate; }
                }
            }
            return bestScore < float.MaxValue;
        }

        /// <summary>
        /// 45 degrees, nose toward the junction and into the sidewalk: rear road-side corner at the kerb, or - narrow
        /// sidewalk - nose at the lot line with at most half the vehicle on the road. <paramref name="p"/> is on the sidewalk.
        /// </summary>
        private bool AngledOnSidewalk(Entity edge, float3 p, float3 forward, float3 outward, float length, float width, out float3 pos, out quaternion rot)
        {
            var em = EntityManager;
            pos = default; rot = default;
            if (!OffRoad(edge, p, 0f, out float3 kerbPt)) return false; // width 0: the point KerbMargin behind the kerb
            float roadHalf = em.GetComponentData<NetCompositionData>(em.GetComponentData<Composition>(edge).m_Edge).m_Width * 0.5f;
            float kerbOff = MathUtils.Distance(em.GetComponentData<Curve>(edge).m_Bezier, kerbPt, out _);
            float a = math.radians(45f), body = length - 1.5f; // Length() adds a 1.5 m gap
            float extent = body * 0.5f * math.sin(a) + width * 0.5f * math.cos(a); // half the footprint across the road
            float into = math.min(extent, roadHalf - 0.3f - kerbOff - extent); // centre outward from kerbPt
            if (into < -KerbMargin) return false; // centre would be on the road
            outward.y = 0f; forward.y = 0f;
            var dir = math.normalizesafe(math.normalizesafe(forward) * math.cos(a) + math.normalizesafe(outward) * math.sin(a));
            pos = kerbPt + math.normalizesafe(outward) * into; pos.y = p.y;
            rot = quaternion.LookRotationSafe(dir, math.up());
            return SpotFree(pos, length, dir, width);
        }

        /// <summary>
        /// Free metres of the parking lane before/after t. Each occupant counts with its real length (a fire engine is
        /// ~10 m; counted as 5 m, an ambulance was parked half under one - seen in game), at least ~5 m.
        /// </summary>
        private (float before, float after) ParkingGap(Entity parkingLane, float t, float laneLength)
        {
            var em = EntityManager;
            float before = t * laneLength, after = (1f - t) * laneLength;
            if (!em.HasBuffer<LaneObject>(parkingLane)) return (0f, 0f);
            foreach (var o in em.GetBuffer<LaneObject>(parkingLane, true))
            {
                float d = ((o.m_CurvePosition.x + o.m_CurvePosition.y) * 0.5f - t) * laneLength;
                float half = 2.5f;
                if (m_Spots.TryGetValue(o.m_LaneObject, out var s) && s.length > 0f) half = math.max(half, s.length * 0.5f);
                else if (em.Exists(o.m_LaneObject) && em.HasComponent<PrefabRef>(o.m_LaneObject)) half = math.max(half, Length(o.m_LaneObject) * 0.5f);
                if (d >= 0f) after = math.min(after, d - half);
                else before = math.min(before, -d - half);
            }
            return (math.max(0f, before), math.max(0f, after));
        }

        /// <summary>
        /// Spot in a parking lane near t: parallel if the gap is long enough, else nose first at an angle, front on the
        /// pavement and the rear inside the parking lane, so nothing sticks out into traffic.
        /// <paramref name="forward"/> is the parking direction along the lane, <paramref name="outward"/> points to the pavement.
        /// </summary>
        private bool TryParkingSlot(Entity parkingLane, Bezier4x3 bez, float t, float3 outward, float3 forward, Entity e, out CornerSpot spot, float search = 6f)
        {
            spot = default;
            float laneLength = math.max(1f, MathUtils.Length(bez));
            float length = Length(e) - 1.5f, width = VehicleWidth(e);
            var em = EntityManager;
            var lanePrefab = em.GetComponentData<PrefabRef>(parkingLane).m_Prefab;
            float half = (em.HasComponent<NetLaneData>(lanePrefab) ? em.GetComponentData<NetLaneData>(lanePrefab).m_Width : 2.5f) * 0.5f;
            // Outer edge of the pavement: half the road's full width (sidewalks included) from its centre line.
            Entity edge = em.HasComponent<Owner>(parkingLane) ? em.GetComponentData<Owner>(parkingLane).m_Owner : Entity.Null;
            bool hasEdge = em.HasComponent<Curve>(edge) && em.HasComponent<Composition>(edge)
                && em.HasComponent<NetCompositionData>(em.GetComponentData<Composition>(edge).m_Edge);
            float roadHalf = hasEdge ? em.GetComponentData<NetCompositionData>(em.GetComponentData<Composition>(edge).m_Edge).m_Width * 0.5f : 0f;
            // Nearest gap first: 0, +3, -3, +6, -6 ... up to search metres either way (a lane lined with parked cars has few gaps).
            for (int i = 0; i <= 2 * (int)(search / 3f); i++)
            {
                float ct = t + (i == 0 ? 0f : (i % 2 == 1 ? 1f : -1f) * ((i + 1) / 2) * 3f) / laneLength;
                if (ct < 0.02f || ct > 0.98f) continue;
                var (before, after) = ParkingGap(parkingLane, ct, laneLength);
                float gap = before + after;
                float centreT = math.clamp(ct + (after - before) * 0.5f / laneLength, 0.02f, 0.98f); // middle of the gap
                float3 p = MathUtils.Position(bez, centreT);
                if (gap >= length + 1f && SpotFree(p, length + 1.5f, forward, width))
                {
                    spot = new CornerSpot { Pos = p, Rot = quaternion.LookRotationSafe(forward, math.up()), ParkingLane = parkingLane, Curve = bez, LaneT = centreT, ToRoad = -outward, Forward = forward };
                    return true;
                }
                // Pavement depth from the parking lane centre outward (0.3 m off the lot line).
                float room = hasEdge ? roadHalf - MathUtils.Distance(em.GetComponentData<Curve>(edge).m_Bezier, p, out _) - 0.3f : float.MaxValue;
                foreach (float degrees in new[] { 40f, 55f, 70f, 90f })
                {
                    float a = math.radians(degrees);
                    if (length * math.cos(a) + width * math.sin(a) + 0.5f > gap) continue; // footprint along the lane
                    float3 dir = math.normalize(forward * math.cos(a) + outward * math.sin(a));
                    // Push the nose onto the pavement until the rear corner on the road side stays 0.2 m inside the
                    // parking lane: sticking into the driving lane, it blocks passing traffic.
                    float reach = length * 0.5f + (width * 0.5f * math.cos(a) - half + 0.2f) / math.sin(a);
                    // Front corner on the pavement side must stay on the pavement, not in the lot behind it.
                    if ((reach + length * 0.5f) * math.sin(a) + width * 0.5f * math.cos(a) > room) continue;
                    float3 pos = p - forward * (reach * math.cos(a)) + dir * reach;
                    if (!SpotFree(pos, length + 1.5f, dir, width)) continue;
                    spot = new CornerSpot { Pos = pos, Rot = quaternion.LookRotationSafe(dir, math.up()), ParkingLane = parkingLane, Curve = bez, LaneT = centreT, ToRoad = -outward, Forward = forward, Angled = true };
                    return true;
                }
            }
            return false;
        }

        /// <summary>Parking lane next to the vehicle's own road (mid-block), within 8 m.</summary>
        private const float LeaderAdvance = 10f; // metres the first vehicle of a call parks past where it stopped

        private bool TryParkingLaneNear(Entity e, float3 at, out CornerSpot spot)
        {
            var em = EntityManager;
            spot = default;
            var carLane = em.GetComponentData<CarCurrentLane>(e).m_Lane;
            if (em.HasComponent<Game.Net.ParkingLane>(carLane) || !em.HasComponent<Owner>(carLane)) return false; // vanilla already parked it
            var edge = em.GetComponentData<Owner>(carLane).m_Owner;
            if (!em.HasComponent<Curve>(edge) || !em.HasBuffer<SubLane>(edge)) return false;
            var tr = em.GetComponentData<Transform>(e);
            Entity best = Entity.Null; float bestDist = 8f, bestT = 0f; Bezier4x3 bestBez = default;
            foreach (var sub in em.GetBuffer<SubLane>(edge, true))
            {
                if (!em.HasComponent<Game.Net.ParkingLane>(sub.m_SubLane) || !em.HasComponent<Curve>(sub.m_SubLane)) continue;
                var bez = em.GetComponentData<Curve>(sub.m_SubLane).m_Bezier;
                float d = MathUtils.Distance(bez, at, out float t);
                if (d < bestDist) { bestDist = d; best = sub.m_SubLane; bestT = t; bestBez = bez; }
            }
            if (best == Entity.Null) return false;
            var edgeBez = em.GetComponentData<Curve>(edge).m_Bezier;
            float3 p = MathUtils.Position(bestBez, bestT);
            MathUtils.Distance(edgeBez, p, out float et);
            float3 outward = p - MathUtils.Position(edgeBez, et); outward.y = 0f;
            float3 forward = math.forward(tr.m_Rotation); forward.y = 0f;
            float3 laneDir = MathUtils.Tangent(bestBez, bestT); laneDir.y = 0f;
            laneDir = math.normalizesafe(laneDir) * math.sign(math.dot(laneDir, forward) + 1e-4f); // keep the own heading
            return TryParkingSlot(best, bestBez, bestT, math.normalizesafe(outward), laneDir, e, out spot, 18f); // 10 m advance + 18 m stays under MaxJump
        }

        private float VehicleWidth(Entity e)
        {
            var em = EntityManager;
            var prefab = em.GetComponentData<PrefabRef>(e).m_Prefab;
            if (!em.HasComponent<ObjectGeometryData>(prefab)) return 2f;
            var b = em.GetComponentData<ObjectGeometryData>(prefab).m_Bounds;
            return b.max.x - b.min.x;
        }

        /// <param name="fwd">Direction the vehicle would face there; <paramref name="width"/> its width (static obstacles).</param>
        private bool SpotFree(float3 pos, float length, float3 fwd, float width)
        {
            foreach (var other in m_Spots.Values)
                if (other.length > 0f && math.distance(other.spot.xz, pos.xz) < (length + other.length) * 0.5f) return false;
            // Vehicles standing in the lane count too: nothing parks on the sidewalk right beside them.
            foreach (var v in OnRoad)
                if (EntityManager.Exists(v) && math.distance(EntityManager.GetComponentData<Transform>(v).m_Position.xz, pos.xz) < (length + Length(v)) * 0.5f) return false;
            return !Obstructed(pos, length, fwd, width);
        }

        private const float BusStopClear = 10f; // metres kept free before/after a bus stop: the bus pulls in (bay or kerb) there

        /// <summary>Collects static objects whose bounds touch a box.</summary>
        internal struct Near : INativeQuadTreeIterator<Entity, QuadTreeBoundsXZ>
        {
            public Bounds2 Box; public List<Entity> Found;
            public bool Intersect(QuadTreeBoundsXZ b) => MathUtils.Intersect(b.m_Bounds.xz, Box);
            public void Iterate(QuadTreeBoundsXZ b, Entity e) { if (MathUtils.Intersect(b.m_Bounds.xz, Box)) Found.Add(e); }
        }

        /// <summary>
        /// A bus stop (its bay or kerb stretch), a tree trunk or a vanilla parked car in the footprint of a vehicle at
        /// <paramref name="pos"/> facing <paramref name="fwd"/>. Footprints are axis-aligned to the vehicle.
        /// ponytail: parked cars are treated as parallel to us; an angled one is approximated by its own box.
        /// </summary>
        /// <summary>For EmergencyLaneSystem.ParkAside: a bus stop, tree or parked car in that footprint.</summary>
        public bool SpotBlocked(float3 pos, float length, float3 fwd, float width) => Obstructed(pos, length, fwd, width);

        private bool Obstructed(float3 pos, float length, float3 fwd, float width)
        {
            var em = EntityManager;
            fwd.y = 0f; fwd = math.normalizesafe(fwd, new float3(0, 0, 1));
            float3 right = new float3(fwd.z, 0f, -fwd.x);
            float reach = length * 0.5f + BusStopClear;
            var it = new Near { Box = new Bounds2(pos.xz - reach, pos.xz + reach), Found = new List<Entity>() };
            var tree = m_Search.GetStaticSearchTree(readOnly: true, out var deps);
            deps.Complete();
            tree.Iterate(ref it);
            foreach (var o in it.Found)
            {
                if (!em.Exists(o) || em.HasComponent<Deleted>(o) || !em.HasComponent<Transform>(o)) continue;
                float3 d = em.GetComponentData<Transform>(o).m_Position - pos;
                float along = math.abs(math.dot(d, fwd)), side = math.abs(math.dot(d, right));
                float halfLen = 0.5f, halfWidth = 0.5f; // tree trunk
                if (em.HasComponent<Game.Routes.BusStop>(o)) { halfLen = BusStopClear; halfWidth = 4f; } // bay or kerb lane beside the stop, not the far side
                else if (em.HasComponent<ParkedCar>(o))
                {
                    var prefab = em.GetComponentData<PrefabRef>(o).m_Prefab;
                    var size = em.HasComponent<ObjectGeometryData>(prefab) ? em.GetComponentData<ObjectGeometryData>(prefab).m_Size : new float3(2f, 1.5f, 4.5f);
                    halfLen = size.z * 0.5f; halfWidth = size.x * 0.5f;
                }
                else if (!em.HasComponent<Game.Objects.Tree>(o)) continue;
                if (along < length * 0.5f + halfLen && side < width * 0.5f + halfWidth) return true;
            }
            return false;
        }

        private void ParkAtCorner(Entity e, Entity node, CornerSpot spot, string behind = "")
        {
            var em = EntityManager;
            Place(e, spot.Pos, spot.Rot, Length(e));
            m_Anchors[e] = spot;
            if (spot.ParkingLane != Entity.Null)
            {
                // Our full length, so vanilla cars looking for a spot do not park on top of us either.
                float half = Length(e) * 0.5f / math.max(1f, MathUtils.Length(spot.Curve));
                NetUtils.AddLaneObject(em.GetBuffer<LaneObject>(spot.ParkingLane), e, new float2(math.saturate(spot.LaneT - half), math.saturate(spot.LaneT + half)));
                m_ParkLane[e] = spot.ParkingLane;
            }
            string where = spot.Angled ? "angled, nose on sidewalk" : spot.ParkingLane == Entity.Null ? "on sidewalk/verge" : "in parking lane";
            Log.Debug($"unit={m_Units.CallsignOf(e)} parking {(node != Entity.Null ? "at junction " : "")}{where}{behind}");
        }

        /// <summary>Moves a stopped vehicle off its lane to <paramref name="pos"/>; other cars no longer see it as obstacle.</summary>
        private void Place(Entity e, float3 pos, quaternion rot, float length)
        {
            var em = EntityManager;
            var lane = em.GetComponentData<CarCurrentLane>(e);
            m_Parked[e] = em.GetComponentData<Transform>(e);
            m_Spots[e] = (pos, length);
            em.SetComponentData(e, new Transform(pos, rot));
            if (!em.HasComponent<Updated>(e)) em.AddComponent<Updated>(e);
            if (em.HasBuffer<LaneObject>(lane.m_Lane)) NetUtils.RemoveLaneObject(em.GetBuffer<LaneObject>(lane.m_Lane), e);
            if (em.HasBuffer<LaneObject>(lane.m_ChangeLane)) NetUtils.RemoveLaneObject(em.GetBuffer<LaneObject>(lane.m_ChangeLane), e);
        }

        // Parking teleports the vehicle; beyond this it visibly vanishes and reappears somewhere else.
        private const float MaxJump = 30f;
        private Entity Edge(Entity lane) => EntityManager.HasComponent<Owner>(lane) ? EntityManager.GetComponentData<Owner>(lane).m_Owner : Entity.Null;
        private bool TooFar(Entity e, float3 pos) => math.distance(EntityManager.GetComponentData<Transform>(e).m_Position.xz, pos.xz) > MaxJump;

        /// <summary>Vehicle length plus a small gap.</summary>
        private float Length(Entity e)
        {
            var em = EntityManager;
            var prefab = em.GetComponentData<PrefabRef>(e).m_Prefab;
            return (em.HasComponent<ObjectGeometryData>(prefab) ? em.GetComponentData<ObjectGeometryData>(prefab).m_Size.z : 6f) + 1.5f;
        }
    }

    /// <summary>
    /// Runs SidewalkParkingSystem.SyncSearchTree at ModificationEnd, every frame (paused too): after vanilla's
    /// Vehicles.InitializeSystem (Modification5) has dropped Updated vehicles from the tree, before the click raycast,
    /// and after Deleted is tagged but before Cleanup destroys the vehicle.
    /// </summary>
    public partial class ParkedClickSystem : GameSystemBase
    {
        private SidewalkParkingSystem m_Parking;
        protected override void OnCreate() { base.OnCreate(); m_Parking = World.GetOrCreateSystemManaged<SidewalkParkingSystem>(); }
        protected override void OnUpdate() => m_Parking.SyncSearchTree();
    }

    /// <summary>Spot editor (SidewalkParkingSystem.Teach) in the tool phase: runs paused and draws into this frame's overlay.</summary>
    public partial class SpotEditorSystem : GameSystemBase
    {
        private SidewalkParkingSystem m_Parking;
        protected override void OnCreate() { base.OnCreate(); m_Parking = World.GetOrCreateSystemManaged<SidewalkParkingSystem>(); }
        protected override void OnUpdate() => m_Parking.Teach();
    }
}
