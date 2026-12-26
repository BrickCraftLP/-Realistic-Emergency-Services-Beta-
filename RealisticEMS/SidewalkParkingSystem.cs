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
                VehicleOps.Unlist(em, kv.Value, kv.Key);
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
            bool Aside(Entity e) => em.Exists(e) && !m_Manoeuvres.ContainsKey(e) && !em.HasComponent<Deleted>(e) && !em.HasComponent<Moving>(e)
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
            s_This = this;
            m_Units = World.GetOrCreateSystemManaged<UnitNamingSystem>();
            m_Search = World.GetOrCreateSystemManaged<Game.Objects.SearchSystem>();
            m_NetSearch = World.GetOrCreateSystemManaged<Game.Net.SearchSystem>();
            m_Prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
            m_Raycast = World.GetOrCreateSystemManaged<Game.Tools.ToolRaycastSystem>();
            m_Info = World.GetOrCreateSystemManaged<Game.UI.InGame.SelectedInfoUISystem>();
            m_RouteSegments = GetEntityQuery(ComponentType.ReadOnly<Game.Routes.Segment>(), ComponentType.ReadOnly<PathElement>(), ComponentType.Exclude<Deleted>());
        }
        private EntityQuery m_RouteSegments;
        private Game.Net.SearchSystem m_NetSearch;

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            OnRoad.Clear(); m_Waiting.Clear(); m_Manoeuvres.Clear(); m_LotSlot.Clear(); m_Parked.Clear(); m_Spots.Clear(); m_Taught.Clear(); m_Anchors.Clear(); m_Leader.Clear(); m_ParkLane.Clear(); m_Joined.Clear(); m_InTree.Clear(); m_Lots.Clear(); m_Leaving.Clear(); m_Released.Clear(); m_DroveUp.Clear();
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
            if ((m_Tick & 4095) == 0)
            {
                m_Lots.Clear(); // lots and roads may have changed
                foreach (var v in m_DroveUp.Keys.Where(v => !EntityManager.Exists(v)).ToList()) m_DroveUp.Remove(v);
            }
            if ((++m_Tick & 15) == 0) UpdateGroups(); // every 16 frames
            DriveManoeuvres(); // last: UpdateGroups works with the end positions
        }

        private void UpdateGroups()
        {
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
            // Care is over: the patient boards where the ambulance stands, then it drives out. It still belongs to the call until then.
            foreach (var v in m_Parked.Keys) if (Boarding(v)) Add(v, CallOf(v));
            m_Groups = groups;
            foreach (var kv in groups) foreach (var v in kv.Value) ArriveIfQueued(v, kv.Key);

            foreach (var e in new List<Entity>(m_Parked.Keys))
                if (!parking || !members.Contains(e) && !AtFire(e, out _) || !em.Exists(e) || em.HasComponent<Deleted>(e) || em.HasComponent<Moving>(e)) Try(e, "restore", () => Leave(e));
                else if (m_Leaving.ContainsKey(e) && !(m_Manoeuvres.TryGetValue(e, out var under) && under.Leaving)) LetGo(e); // needed here after all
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
                if (parking && !m_Parked.ContainsKey(leader) && Ready(leader) && DriveUp(leader, kv.Key, kv.Value)) { m_Leader.Remove(kv.Key); continue; } // the others stand elsewhere (lot)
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
                        if (DriveUp(f, kv.Key, kv.Value)) continue;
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

        private readonly Dictionary<Entity, Entity> m_DroveUp = new Dictionary<Entity, Entity>(); // vehicle -> call it was sent on to the others at

        /// <summary>
        /// Vanilla's ways to one address can end hundreds of metres apart (other side of the block, other end of a big site).
        /// Too far to line up (JoinGroup): it drives on, by road, to the call's parked vehicle nearest to the address.
        /// Once per call: where it stops then, it parks.
        /// </summary>
        private bool DriveUp(Entity v, Entity location, List<Entity> group)
        {
            var em = EntityManager;
            if (m_DroveUp.TryGetValue(v, out var at) && at == location || !em.HasComponent<Transform>(location)
                || !em.HasComponent<CarCurrentLane>(v) || !em.HasComponent<PathOwner>(v)) return false;
            var here = em.GetComponentData<Transform>(v).m_Position;
            var call = em.GetComponentData<Transform>(location).m_Position;
            var best = Entity.Null;
            float bestDist = OnSceneCareSystem.SceneRadius(em, location) - 20f, gap = 0f; // it has to count as on scene there
            foreach (var o in group)
            {
                if (o == v || !Ready(o) || m_Leaving.ContainsKey(o) || !em.HasComponent<CarCurrentLane>(o)) continue;
                bool parked = m_Parked.TryGetValue(o, out var road);
                if (!parked && (Mod.Setting.ParkOnSidewalk || !m_Joined.Contains(o) && !m_Leader.ContainsValue(o))) continue;
                if (!parked) road = em.GetComponentData<Transform>(o);
                float d = math.distance(road.m_Position.xz, here.xz);
                if (d <= MaxJump * 1.5f) return false; // already beside one of them
                float c = math.distance(road.m_Position.xz, call.xz);
                if (c < bestDist) { bestDist = c; best = o; gap = d; }
            }
            if (best == Entity.Null) return false;

            m_DroveUp[v] = location;
            var type = Game.Vehicles.CarTypes.Ambulance;
            if (ResponderDispatchSystem.HeldAt.ContainsKey(v))
            {
                type = em.HasComponent<Game.Vehicles.PoliceCar>(v) ? Game.Vehicles.CarTypes.Police : Game.Vehicles.CarTypes.FireTruck;
                if (!World.GetOrCreateSystemManaged<ResponderDispatchSystem>().ReleaseToDriveUp(v)) return false;
            }
            else
            {
                var a = em.GetComponentData<Ambulance>(v);
                a.m_State &= ~AmbulanceFlags.AtTarget; // else vanilla neither starts it nor plans
                em.SetComponentData(v, a);
                ResponderDispatchSystem.ReleaseVehicle(em, v);
                AmbulanceStuckGuardSystem.ByRoad.Add(v); // no route: back to the address instead of home
            }
            World.GetOrCreateSystemManaged<AmbulanceStuckGuardSystem>().RequestByRoad(v, best, type);
            Log.Info($"unit={m_Units.CallsignOf(v)} stopped {gap:0}m from unit={m_Units.CallsignOf(best)} of the same call, driving up to it");
            return true;
        }

        /// <summary>One bad vehicle must not skip the whole module tick: log it, forget it, go on.</summary>
        private void Try(Entity e, string what, System.Action action)
        {
            try { action(); }
            catch (System.Exception ex)
            {
                Log.Warn(ex, $"sidewalk {what} failed entity={e.Index}:{e.Version}, forgetting it");
                m_Parked.Remove(e); m_Spots.Remove(e); m_Anchors.Remove(e); OnRoad.Remove(e); m_LotSlot.Remove(e); m_Taught.Remove(e); m_Manoeuvres.Remove(e);
                LetGo(e);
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
            if (FireAlarmSystem.Scenes.TryGetValue(location, out var fire) && fire.Watch != Entity.Null) return group; // the fire watch may stand there
            var (lot, lotLength, fromEnd) = Lot(location);
            if (lotLength < 6f) return group; // no lot (most homes)
            float deep = math.min(lotLength, LotDepth);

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
                if (used < deep && used + len > deep) used = deep; // street end full: go on further in
                if (used + len > lotLength) break; // full: the rest park by the road
                onLot.Add(v);
                float at = LotPlace(used, len, deep); // metres from the street end
                if (fromEnd) at = lotLength - at;
                used += len;
                if (m_LotSlot.ContainsKey(v) || !Ready(v)) continue;
                bool byRoad = m_Parked.TryGetValue(v, out var stopped); // parked by the road before the lot was free
                if (!byRoad) stopped = em.GetComponentData<Transform>(v);
                float t = math.saturate(at / lotLength);
                float3 pos = MathUtils.Position(lot, t), dir = MathUtils.Tangent(lot, t); dir.y = 0f;
                var rot = quaternion.LookRotationSafe(math.normalizesafe(dir, new float3(0, 0, 1)), math.up());
                // Lot of a big site, far from where it stopped, or parked cars in the way there (looked at again every ~4 s).
                if (math.distance(stopped.m_Position.xz, pos.xz) > MaxJump * 1.5f || byRoad && (m_Tick & 255) >= 16
                    || !Reachable(v, new Transform(pos, rot), lamps: false)) { onLot.Remove(v); continue; }
                if (byRoad) Restore(v);
                Place(v, pos, rot, len);
                m_LotSlot[v] = onLot.Count;
                Log.Debug($"unit={m_Units.CallsignOf(v)} parking on the property, slot {onLot.Count}");
            }
            return group.Where(v => !onLot.Contains(v)).ToList();
        }

        private readonly Dictionary<Entity, (Bezier4x3 lane, float length, bool fromEnd)> m_Lots = new Dictionary<Entity, (Bezier4x3, float, bool)>(); // renewed every ~70 s

        /// <summary>
        /// The longest drivable lane of a property, only the part that lies on it: a driveway's lane can run on across the
        /// street, and vehicles lined up along it stood right across the road. fromEnd: its end is the one at the street.
        /// </summary>
        private (Bezier4x3 lane, float length, bool fromEnd) Lot(Entity location)
        {
            if (m_Lots.TryGetValue(location, out var lot)) return lot;
            var em = EntityManager;
            var road = em.GetComponentData<Game.Buildings.Building>(location).m_RoadEdge;
            // The street in front and those joining it (corner lots).
            var edges = new HashSet<Entity>();
            if (em.HasComponent<Edge>(road))
            {
                edges.Add(road);
                var ends = em.GetComponentData<Edge>(road);
                foreach (var node in new[] { ends.m_Start, ends.m_End })
                    if (em.HasBuffer<ConnectedEdge>(node)) foreach (var ce in em.GetBuffer<ConnectedEdge>(node, true)) edges.Add(ce.m_Edge);
            }
            edges.RemoveWhere(x => !em.HasComponent<Curve>(x) || !em.HasComponent<Composition>(x) || !em.HasComponent<NetCompositionData>(em.GetComponentData<Composition>(x).m_Edge));
            foreach (var sub in em.GetBuffer<SubLane>(location, true))
            {
                var l = sub.m_SubLane;
                if (!(em.HasComponent<Game.Net.CarLane>(l) || em.HasComponent<Game.Net.ParkingLane>(l)) || !em.HasComponent<Curve>(l)) continue;
                var c = em.GetComponentData<Curve>(l);
                if (c.m_Length <= lot.length) continue;
                var clear = new bool[(int)math.ceil(c.m_Length) + 1]; // about every metre
                for (int i = 0; i < clear.Length; i++) clear[i] = !OnStreet(edges, MathUtils.Position(c.m_Bezier, i / (float)(clear.Length - 1)));
                var (from, to) = LongestRun(clear);
                if (to <= from) continue;
                var part = MathUtils.Cut(c.m_Bezier, new float2(from, to) / (clear.Length - 1));
                float length = MathUtils.Length(part);
                if (length > lot.length) (lot.lane, lot.length) = (part, length);
            }
            if (em.HasComponent<Curve>(road))
            {
                var bez = em.GetComponentData<Curve>(road).m_Bezier;
                lot.fromEnd = MathUtils.Distance(bez, lot.lane.d, out _) < MathUtils.Distance(bez, lot.lane.a, out _);
            }
            return m_Lots[location] = lot;
        }

        /// <summary>On the carriageway or sidewalk of one of these roads.</summary>
        private bool OnStreet(HashSet<Entity> edges, float3 p)
        {
            foreach (var edge in edges)
            {
                var bez = EntityManager.GetComponentData<Curve>(edge).m_Bezier;
                MathUtils.Distance(bez, p, out float t);
                float3 off = p - MathUtils.Position(bez, t);
                if (math.length(off.xz) < LotLine(edge, t, off)) return true;
            }
            return false;
        }

        /// <summary>First and last index of the longest run of true; (0, -1) if there is none.</summary>
        private static (int from, int to) LongestRun(bool[] ok)
        {
            var best = (from: 0, to: -1);
            for (int i = 0, start = 0; i < ok.Length; i++)
            {
                if (!ok[i]) { start = i + 1; continue; }
                if (i - start > best.to - best.from) best = (start, i);
            }
            return best;
        }

        /// <summary>
        /// The engine left for the fire watch clears the street: onto the property, else a parking space, the sidewalk or a
        /// corner nearby, never reaching into a lane or standing at a bus stop (SpotFree). False: no such spot right now.
        /// </summary>
        public bool ParkFireWatch(Entity e, Entity building)
        {
            var em = EntityManager;
            if (!Mod.Setting.ParkOnSidewalk || m_Parked.ContainsKey(e)) return true;
            if (!em.HasComponent<CarCurrentLane>(e) || !em.HasComponent<Stopped>(e) || !em.HasComponent<Game.Buildings.Building>(building)) return false;
            m_HalfOnOk = false; m_MaxOnRoad = 0.05f;
            try
            {
                var t = em.GetComponentData<Transform>(e);
                float length = Length(e), width = VehicleWidth(e);
                if (em.HasBuffer<SubLane>(building))
                {
                    var (lot, lotLength, fromEnd) = Lot(building);
                    for (float at = length * 0.5f; at + length * 0.5f <= lotLength; at += 3f)
                    {
                        float ct = (fromEnd ? lotLength - at : at) / lotLength;
                        float3 pos = MathUtils.Position(lot, ct), dir = MathUtils.Tangent(lot, ct); dir.y = 0f;
                        dir = math.normalizesafe(dir, new float3(0, 0, 1));
                        var rot = quaternion.LookRotationSafe(dir, math.up());
                        m_OwnLot = building; // this lane is on it
                        bool free = !TooFar(e, pos) && SpotFree(pos, length, dir, width);
                        m_OwnLot = Entity.Null;
                        if (!free || !Reachable(e, new Transform(pos, rot))) continue;
                        Place(e, pos, rot, length);
                        return true;
                    }
                }
                if (TryParkingLaneNear(e, t.m_Position, out var slot)) { ParkAtCorner(e, Entity.Null, slot); return true; }
                var lane = em.GetComponentData<CarCurrentLane>(e).m_Lane;
                if (TryFindSidewalk(lane, t.m_Position, true, out var sidewalk, out var st, out var toRoad)
                    && ParkOnSidewalk(e, Edge(lane), sidewalk, st, toRoad, t.m_Rotation, "on the sidewalk (fire watch)")) return true;
                return TryParkAtCorner(e, length, building, true) || TryParkAtCorner(e, length, building, false);
            }
            finally { m_MaxOnRoad = MaxOnRoad; }
        }

        private const float LotDepth = 25f; // metres the first vehicle drives in at most (further it would jump instead of drive)

        /// <summary>Centre of a vehicle on the lot lane, from the street: the first drives in, the next stand behind it towards the street; then the part beyond.</summary>
        private static float LotPlace(float used, float len, float deep) => used < deep ? deep - used - len * 0.5f : used + len * 0.5f;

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
            foreach (var kv in FireAlarmSystem.Scenes) // the fire watch: vanilla may have sent it home already, its target is the station then
                if (kv.Value.Watch == v) { fire = kv.Key; return !kv.Value.EnginesReleased && EntityManager.HasComponent<Stopped>(v); }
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
            LetWait();
            var em = EntityManager;
            var aside = new HashSet<Entity>();
            foreach (var kv in m_Spots) if (kv.Value.length > 0f && em.Exists(kv.Key) && !em.HasComponent<Moving>(kv.Key) && !m_Manoeuvres.ContainsKey(kv.Key)) aside.Add(kv.Key);
            if (aside.Count == 0) return;
            foreach (var v in aside)
            {
                OffLane(v);
            }
            using var cars = Blocked().ToEntityArray(Unity.Collections.Allocator.Temp);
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

        /// <summary>
        /// Takes a stopped vehicle off its lanes. Vanilla marked that stretch as blocked when it stopped and looks at it again
        /// only when told to: without that cars and buses turned round at an ambulance that had long left the road.
        /// </summary>
        private void OffLane(Entity v)
        {
            var em = EntityManager;
            var cl = em.GetComponentData<CarCurrentLane>(v);
            foreach (var lane in new[] { cl.m_Lane, cl.m_ChangeLane })
            {
                if (!em.HasBuffer<LaneObject>(lane)) continue;
                bool listed = false;
                foreach (var o in em.GetBuffer<LaneObject>(lane, true)) listed |= o.m_LaneObject == v;
                if (!listed) continue;
                VehicleOps.Unlist(em, lane, v);
                if (!em.HasComponent<PathfindUpdated>(lane)) em.AddComponent<PathfindUpdated>(lane);
            }
        }

        private const int WaitMax = 2700; // ~45 s, then vanilla may look for another way
        private readonly Dictionary<Entity, (int since, int seen)> m_Waiting = new Dictionary<Entity, (int, int)>(); // car -> behind a unit it can soon pass

        /// <summary>
        /// Cars and buses behind a unit that is just pulling off the road, or that stands on a road where the others pass it
        /// (EmergencyLaneSystem.PassOnRoadObstacles), wait instead of turning round. Vanilla marks them "blocked" when it plans
        /// them and acts on it the next time, 16 frames later: this runs once in between.
        /// </summary>
        private void LetWait()
        {
            var em = EntityManager;
            foreach (var car in m_Waiting.Where(w => m_Tick - w.Value.seen > 600).Select(w => w.Key).ToList()) m_Waiting.Remove(car);
            var units = new HashSet<Entity>(m_Manoeuvres.Keys);
            foreach (var v in OnRoad) if (em.Exists(v) && em.HasComponent<CarCurrentLane>(v) && CanBePassed(em.GetComponentData<CarCurrentLane>(v).m_Lane)) units.Add(v);
            if (units.Count == 0) return;
            using var cars = Blocked().ToEntityArray(Unity.Collections.Allocator.Temp);
            using var blockers = m_Blocked.ToComponentDataArray<Blocker>(Unity.Collections.Allocator.Temp);
            for (int i = 0; i < cars.Length; i++)
            {
                if (!units.Contains(blockers[i].m_Blocker)) continue;
                int since = m_Waiting.TryGetValue(cars[i], out var w) ? w.since : m_Tick;
                m_Waiting[cars[i]] = (since, m_Tick);
                var cl = em.GetComponentData<CarCurrentLane>(cars[i]);
                if (m_Tick - since > WaitMax || (cl.m_LaneFlags & CarLaneFlags.IsBlocked) == 0) continue;
                cl.m_LaneFlags &= ~(CarLaneFlags.IsBlocked | CarLaneFlags.UpdateOptimalLane);
                em.SetComponentData(cars[i], cl);
            }
        }

        private EntityQuery Blocked()
        {
            if (m_Blocked == default) m_Blocked = GetEntityQuery(ComponentType.ReadOnly<Car>(), ComponentType.ReadOnly<Blocker>(), ComponentType.ReadWrite<CarCurrentLane>(),
                ComponentType.ReadOnly<Moving>(), ComponentType.Exclude<Deleted>());
            return m_Blocked;
        }

        /// <summary>The road has another car lane, in either direction, to get round a vehicle on this one.</summary>
        private bool CanBePassed(Entity carLane)
        {
            var em = EntityManager;
            var edge = Edge(carLane);
            if (!em.HasComponent<Edge>(edge) || !em.HasBuffer<SubLane>(edge)) return false;
            foreach (var sub in em.GetBuffer<SubLane>(edge, true))
                if (sub.m_SubLane != carLane && em.HasComponent<Game.Net.CarLane>(sub.m_SubLane) && !em.HasComponent<MasterLane>(sub.m_SubLane)) return true;
            return false;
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
            if (!anyDistance && math.distance(em.GetComponentData<Transform>(follower).m_Position.xz, queuePos.xz) > MaxJump * 1.5f) return; // parks where it is
            if (!em.HasComponent<Curve>(rl.m_Lane) || !em.HasBuffer<LaneObject>(rl.m_Lane)) return;

            float laneLength = math.max(1f, em.GetComponentData<Curve>(rl.m_Lane).m_Length);
            bool forward = rl.m_CurvePosition.z >= rl.m_CurvePosition.x;
            float t = math.saturate(rl.m_CurvePosition.x + (forward ? -gap : gap) / laneLength);

            var fl = em.GetComponentData<CarCurrentLane>(follower);
            OffLane(follower);
            fl.m_Lane = rl.m_Lane;
            fl.m_ChangeLane = Entity.Null;
            fl.m_CurvePosition = new float3(t); // end-of-path flags stay: still "arrived"
            em.SetComponentData(follower, fl);
            if (em.HasBuffer<CarNavigationLane>(follower)) em.GetBuffer<CarNavigationLane>(follower).Clear(); // lanes of the old approach
            NetUtils.AddLaneObject(em.GetBuffer<LaneObject>(rl.m_Lane), follower, new float2(t));

            var from = Shown(follower);
            em.SetComponentData(follower, new Transform(queuePos, road.m_Rotation));
            StartManoeuvre(follower, from, new Transform(queuePos, road.m_Rotation));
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
        /// Priority: 1. ambulance, NEF, police: a gap in the parking lane, else the sidewalk, 2. parking lane (next to it, else at the corner),
        /// 3. pavement at an intersection corner, then a tight place on the sidewalk (not fire/other), 4. kerb lane of a road with
        /// 2+ lanes in its direction (stays a lane obstacle, traffic passes on the other lane), 5. stays on the road.
        /// </summary>
        private void Park(Entity e, float groupLength, Entity location)
        {
            var em = EntityManager;
            var lane = em.GetComponentData<CarCurrentLane>(e);
            var t = em.GetComponentData<Transform>(e);
            m_HalfOnOk = EmergencyLaneSystem.IsPedestrianStreet(em, lane.m_Lane);
            m_TramRoad = HasTracks(Edge(lane.m_Lane)); // a stopped vehicle on tram tracks blocks the tram until vanilla despawns it
            if (EmergencyLaneSystem.IsPedestrianStreet(em, lane.m_Lane))
            {
                // Side of the street if there is room (rather near its end than in the middle), else where it stands.
                try
                {
                    foreach (float clear in new[] { EndClearance, EndClearanceTight })
                    {
                        m_EndClear = clear;
                        if (TryFindSidewalk(lane.m_Lane, t.m_Position, true, out var psw, out var pst, out var pRoad)
                            && ParkOnSidewalk(e, Edge(lane.m_Lane), psw, pst, pRoad, t.m_Rotation, "am Rand der Fußgängerzone")) return;
                    }
                }
                finally { m_EndClear = EndClearance; }
                if (!m_TramRoad)
                {
                    Log.Debug($"unit={m_Units.CallsignOf(e)} pedestrian zone, staying put");
                    m_Parked[e] = t; m_Spots[e] = (float3.zero, 0f); // whole street is walkway: stop where it is
                    return;
                }
            }
            // The first vehicle of a call moves up a bit past the address, so the others line up behind it at the
            // address instead of beyond it. Its own spot is the fallback.
            // ponytail: fixed distance; with a long expected convoy it could scale with the dispatched units.
            var spots = location != Entity.Null
                ? new[] { t.m_Position + math.forward(t.m_Rotation) * LeaderAdvance, t.m_Position }
                : new[] { t.m_Position };
            var edge = Edge(lane.m_Lane);
            Bezier4x3 sidewalk; float st; float3 toRoad;
            // A gap in the parking lane long enough to stand in, also between bikes: clear of the traffic and of the pedestrians.
            // Otherwise as learned from the taught spots (scene-spots-context.jsonl): ambulances, NEFs and police on the
            // sidewalk, before nosing into a short gap; fire engines and the rest stay on the road, on the sidewalk only to clear tram tracks.
            bool kerbside = Kind(e) < 3 || m_TramRoad;
            if (kerbside)
                foreach (var at in spots)
                    if (TryParkingLaneNear(e, at, out var gap) && !gap.Angled) { ParkAtCorner(e, Entity.Null, gap); return; }
            if (kerbside)
                foreach (var at in spots)
                    if (TryFindSidewalk(lane.m_Lane, at, true, out sidewalk, out st, out toRoad) && ParkOnSidewalk(e, edge, sidewalk, st, toRoad, t.m_Rotation, "auf dem Gehsteig")) return;
            foreach (var at in spots)
                if (TryParkingLaneNear(e, at, out var slot)) { ParkAtCorner(e, Entity.Null, slot); return; }
            if (TryParkAtCorner(e, groupLength, location, true)) return;
            if (kerbside && TryParkAtCorner(e, groupLength, location, false)) return; // corner = pavement
            // Rather close to the end of the sidewalk, or past a lamp post on the way there, than in the way of everyone (a bus could not get round it).
            if (kerbside)
            {
                m_EndClear = EndClearanceTight;
                try
                {
                    foreach (bool any in new[] { false, true })
                    foreach (var at in spots)
                    {
                        m_AnyWay = any;
                        if (TryFindSidewalk(lane.m_Lane, at, true, out sidewalk, out st, out toRoad) && ParkOnSidewalk(e, edge, sidewalk, st, toRoad, t.m_Rotation, "on the sidewalk near its end")) return;
                    }
                }
                finally { m_EndClear = EndClearance; m_AnyWay = false; }
            }
            if (!m_TramRoad && KerbLaneOfMultiLane(lane.m_Lane, edge))
            {
                Log.Info($"unit={m_Units.CallsignOf(e)} no free spot off road, staying in right lane, traffic passes edge={edge.Index}");
                m_Parked[e] = t; m_Spots[e] = (float3.zero, 0f); OnRoad.Add(e); // stays in the lane buffer: others change lanes
                return;
            }
            Log.Info($"unit={m_Units.CallsignOf(e)} no free spot off road, staying on road edge={edge.Index}");
            if (m_TramRoad) Log.Info($"unit={m_Units.CallsignOf(e)} no place clear of the tram tracks, trams wait edge={edge.Index}");
            m_Parked[e] = t; m_Spots[e] = (float3.zero, 0f); OnRoad.Add(e); // decided: stays on the road
        }

        private bool ParkOnSidewalk(Entity e, Entity edge, Bezier4x3 sidewalk, float st, float3 toRoad, quaternion rotation, string where)
        {
            float length = Length(e);
            if (!TryFreeSpot(e, rotation, edge, sidewalk, st, VehicleWidth(e), length, out float3 spot, out float spotT)) return false;
            rotation = Along(sidewalk, spotT, rotation);
            float over = m_OverKerb;
            Place(e, spot, rotation, length);
            m_Anchors[e] = new CornerSpot { Pos = spot, Rot = rotation, Curve = sidewalk, LaneT = spotT, ToRoad = toRoad, Forward = math.forward(rotation), Edge = edge };
            Log.Info($"unit={m_Units.CallsignOf(e)} parking {where} off_kerb={-over:0.0}m edge={edge.Index}");
            if (over > 0.1f) Log.Info($"unit={m_Units.CallsignOf(e)} narrow verge, stands {over:0.0}m in the lane edge={edge.Index}");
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
            m_HalfOnOk = OnPedestrianStreet(e);
            // Driving in forwards, behind or in front of the leader, comes before pulling past a spot and reversing into it.
            foreach (bool forwards in new[] { true, false })
            foreach (float dir in new[] { back, -back })
            {
                string where = dir == back ? "hinter" : "vor";
                for (int k = 0; k < 6; k++) // the first free place in the queue
                {
                    float ct = anchor.LaneT + dir * (behind + (dir == back ? 0f : PullIn) + k * length) / laneLength;
                    if (ct < 0.02f || ct > 0.98f) break;
                    if (anchor.ParkingLane != Entity.Null)
                    {
                        if (!TryParkingSlot(anchor.ParkingLane, anchor.Curve, ct, -anchor.ToRoad, anchor.Forward, e, out var slot) || TooFar(e, slot.Pos) || Forwards(e, slot.Pos, slot.Rot) != forwards) continue;
                        if (slot.Angled && !ResponderDispatchSystem.Standby.Contains(e)) continue; // Park looks for a straight spot first
                        ParkAtCorner(e, Entity.Null, slot, $" {where} {m_Units.CallsignOf(leader)}");
                        return true;
                    }
                    if (!AwayFromEnds(ct, laneLength, length)) break; // this way the queue would reach the crosswalk
                    var along = Along(anchor.Curve, ct, quaternion.LookRotationSafe(anchor.Forward, math.up())); // parallel, also behind an angled leader
                    if (Forwards(e, MathUtils.Position(anchor.Curve, ct), along) != forwards) continue;
                    float3 pos = default;
                    bool found = false;
                    foreach (float inset in Insets)
                    {
                        m_Inset = inset;
                        found = OffRoad(anchor.Edge, MathUtils.Position(anchor.Curve, ct), VehicleWidth(e), out pos) && SpotFree(pos, length, anchor.Forward, VehicleWidth(e))
                            && !TooFar(e, pos) && Reachable(e, new Transform(pos, along));
                        if (found) break;
                    }
                    m_Inset = 0f;
                    if (!found) continue;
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
            var from = moved && em.Exists(e) ? Shown(e) : t;
            m_Manoeuvres.Remove(e);
            LetGo(e);
            m_Parked.Remove(e); m_Spots.Remove(e); m_Anchors.Remove(e); OnRoad.Remove(e); m_LotSlot.Remove(e); m_Taught.Remove(e);
            if (m_ParkLane.TryGetValue(e, out var parkLane))
            {
                m_ParkLane.Remove(e);
                VehicleOps.Unlist(em, parkLane, e);
            }
            if (!moved) return; // stayed on the road
            if (!em.Exists(e) || em.HasComponent<Deleted>(e)) return;
            // Already driving: movement systems own the transform and re-add the lane object themselves.
            if (em.HasComponent<Moving>(e)) return;
            em.SetComponentData(e, t);
            StartManoeuvre(e, from, t); // nothing to do after Leave; a vehicle that moves to another spot drives on from here
            if (!em.HasComponent<Updated>(e)) em.AddComponent<Updated>(e);
            var lane = em.GetComponentData<CarCurrentLane>(e);
            VehicleOps.Relist(em, lane.m_Lane, e, lane.m_CurvePosition.xy);
            Log.Debug($"unit={m_Units.CallsignOf(e)} leaving sidewalk, back on road");
        }

        // ---- Driving to the spot and back ----

        /// <summary>
        /// A stopped vehicle on its way to a spot or back to its lane. It stays in its lane's list, so traffic waits meanwhile.
        /// Back/Track: the way beside parked cars (ParkingPath), instead of the plain curves over From, Mid and To.
        /// Lane/LaneT: leaving, where it is on the road again. Roads: whose traffic it waits for.
        /// </summary>
        private class Manoeuvre
        {
            public Transform From, Mid, To, Now; public bool TwoLegs, Leaving, Waits; public int Frame, First, Second, Started, Waited; public float Axle;
            public Transform[] Back, Track; public Entity Lane; public float LaneT; public Entity[] Roads = new Entity[0];
        }
        private readonly Dictionary<Entity, Manoeuvre> m_Manoeuvres = new Dictionary<Entity, Manoeuvre>();

        private const float DriveMax = 100f; // metres; only a taught spot can be further away
        private const float ManoeuvreSpeed = 4f; // m/s on average
        private const float ReverseSpeed = 2.5f;
        private const float PullIn = 4f; // metres more room in front of a parked unit, to swing in ahead of it

        /// <summary>Where the vehicle is seen; its Transform may already hold the end position during UpdateGroups.</summary>
        private Transform Shown(Entity e) => m_Manoeuvres.TryGetValue(e, out var m) ? m.Now : EntityManager.GetComponentData<Transform>(e);

        /// <summary>False when it is already there or too far away to drive (then it is moved at once, as before).</summary>
        private bool StartManoeuvre(Entity e, Transform from, Transform to)
        {
            m_Manoeuvres.Remove(e);
            float d = math.distance(from.m_Position.xz, to.m_Position.xz);
            if (d < 0.5f || d > DriveMax) return false;
            // The last one, through whatever is there: only taught spots and rows on the road, all others were checked (Reachable).
            Begin(e, WayTo(e, from, to, lamps: true) ?? WayTo(e, from, to, lamps: false) ?? Plan(from, to, Axle(e)));
            return true;
        }

        private void Begin(Entity e, Manoeuvre m)
        {
            m.Started = m_Tick;
            if (m.Roads.Length == 0) m.Roads = new[] { Edge(EntityManager.GetComponentData<CarCurrentLane>(e).m_Lane) };
            m_Manoeuvres[e] = m;
        }

        /// <summary>One curve, forwards or backwards. A spot right beside the vehicle: pull forward first, then back into it.</summary>
        private static Manoeuvre Plan(Transform from, Transform to, float axle)
        {
            float3 fwd = math.forward(from.m_Rotation), d = to.m_Position - from.m_Position;
            float along = math.dot(d, fwd), side = math.length((d - fwd * along).xz);
            var m = new Manoeuvre { From = from, Mid = from, To = to, Now = from, Axle = axle, TwoLegs = side > 1f && along < side * 1.5f && along > -side * 2f };
            if (m.TwoLegs) m.Mid = new Transform(from.m_Position + fwd * (along + side * 2f), from.m_Rotation);
            int Frames(Transform a, Transform b) => (int)math.max(30f, math.distance(a.m_Position, b.m_Position)
                / (math.dot(b.m_Position - a.m_Position, fwd) < 0f ? ReverseSpeed : ManoeuvreSpeed) * 60f);
            m.First = m.TwoLegs ? Frames(from, m.Mid) : 0;
            m.Second = Frames(m.Mid, to);
            return m;
        }

        private static Transform PoseAt(Manoeuvre m, int frame) =>
            m.Track != null ? frame < m.First ? ParkingPath.At(m.Back, math.smoothstep(0f, m.First, frame)) : ParkingPath.At(m.Track, math.smoothstep(0f, m.Second, frame - m.First))
            : frame < m.First ? Curve2(m.From, m.Mid, frame / (float)m.First, m.Axle, m.Leaving)
            : Curve2(m.Mid, m.To, math.saturate((frame - m.First) / (float)m.Second), m.Axle, m.Leaving);

        /// <summary>
        /// Smooth way between two poses, leaving and arriving in the direction the vehicle faces; backwards when the target
        /// lies behind. The rear axle follows it and the nose swings, as on a real car: led by its middle, the tail slid
        /// sideways. A long way starts straight along the lane and turns in at the end; leaving, it turns out at once.
        /// </summary>
        private static Transform Curve2(Transform a, Transform b, float t, float axle, bool leaving)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            t = math.smoothstep(0f, 1f, t);
            float3 fa = math.forward(a.m_Rotation), fb = math.forward(b.m_Rotation);
            float3 start = a.m_Position - fa * axle, end = b.m_Position - fb * axle, d = end - start;
            float along = math.dot(d, fa), sign = along < 0f ? -1f : 1f;
            float straight = leaving ? 0f : math.max(0f, math.abs(along) - math.max(6f, math.length((d - fa * along).xz) * 2.5f));
            float3 turn = start + fa * (straight * sign);
            float rest = math.distance(turn, end), gone = t * (straight + rest);
            if (gone < straight) return new Transform(a.m_Position + fa * (gone * sign), a.m_Rotation);
            float reach = rest / 3f * sign;
            t = math.saturate((gone - straight) / math.max(0.01f, rest));
            var bez = new Bezier4x3(turn, turn + fa * reach, end - fb * reach, end);
            float3 heading = math.normalizesafe(MathUtils.Tangent(bez, t) * sign, fa);
            return new Transform(MathUtils.Position(bez, t) + heading * axle, quaternion.LookRotationSafe(heading, math.up()));
        }

        /// <summary>Metres from the vehicle's middle back to its rear axle.</summary>
        // ponytail: a share of the length, not the prefab's wheel positions
        private float Axle(Entity e) => (Length(e) - 1.5f) * 0.3f;

        /// <summary>The way there is one curve ahead, without reversing.</summary>
        private bool Forwards(Entity e, float3 spot, quaternion rotation)
        {
            var from = Shown(e);
            return !Plan(from, new Transform(spot, rotation), Axle(e)).TwoLegs && math.dot(spot - from.m_Position, math.forward(from.m_Rotation)) > 0f;
        }

        /// <summary>There is a way there that touches no parked car or standing unit and, with <paramref name="lamps"/>, no lamp post, tree or shelter.</summary>
        private bool Reachable(Entity e, Transform to, bool lamps = true)
        {
            var from = Shown(e);
            return math.distance(from.m_Position.xz, to.m_Position.xz) < 0.5f || WayTo(e, from, to, lamps) != null;
        }

        private ParkingPath.Box Body(Entity v, Transform t) => ParkingPath.Body(t, VehicleWidth(v), Length(v) - 1.5f); // Length() adds a 1.5 m gap

        private readonly List<ParkingPath.Box> m_Near = new List<ParkingPath.Box>(); // what stands around m_NearOf, collected at m_NearTick
        private readonly HashSet<Entity> m_NearSeen = new HashSet<Entity>();
        private (Entity of, int tick, float radius) m_NearFor;
        private (List<LaneStep> way, float run, float end) m_WayIn; // LanesAhead of m_WayFor
        private (Entity lane, int tick) m_WayFor;

        /// <summary>
        /// What is in the way of <paramref name="e"/>. Left out: what it touches where it stands (it often stops slanted at
        /// the kerb); it could not move at all.
        /// </summary>
        /// <param name="to">Only what is between the two; none: all collected.</param>
        private List<ParkingPath.Box> InWay(Entity e, Transform from, bool lamps, Transform? to = null)
        {
            var em = EntityManager;
            var boxes = new List<ParkingPath.Box>();
            var own = Body(e, from);
            float3 middle = to is Transform there ? (from.m_Position + there.m_Position) * 0.5f : from.m_Position;
            float reach = to == null ? float.MaxValue : math.distance(from.m_Position.xz, middle.xz) + own.HalfLength * 2f + 8f;
            void Add(in ParkingPath.Box b) { if ((lamps || !b.Soft) && math.distance(b.Pos.xz, middle.xz) < reach + b.HalfWidth + b.HalfLength && !ParkingPath.Hits(own, b)
                && !(b.Lot && to is Transform goal && ParkingPath.Hits(Body(e, goal), b))) boxes.Add(b); } // a lot it is meant to stand on
            foreach (var b in m_Near) Add(b);
            bool Close(Entity v, float3 at) => v != e && em.Exists(v) && math.distance(at.xz, from.m_Position.xz) < DriveMax * 1.5f;
            foreach (var kv in m_Spots) // our own units, where they are going to stand; those leaving are waited for on the way (TrafficInWay)
            {
                if (kv.Value.length <= 0f || !Close(kv.Key, kv.Value.spot)) continue;
                bool moves = m_Manoeuvres.TryGetValue(kv.Key, out var m);
                if (!moves || !m.Leaving) Add(Body(kv.Key, moves ? m.To : em.GetComponentData<Transform>(kv.Key)));
            }
            foreach (var v in OnRoad) if (em.Exists(v) && Close(v, em.GetComponentData<Transform>(v).m_Position)) Add(Body(v, em.GetComponentData<Transform>(v)));
            return boxes;
        }

        /// <summary>Adds what stands in that square to m_Near.</summary>
        private void Collect(float3 centre, float radius)
        {
            var em = EntityManager;
            var it = new Near { Box = new Bounds2(centre.xz - radius, centre.xz + radius), Found = new List<Entity>() };
            var tree = m_Search.GetStaticSearchTree(readOnly: true, out var deps);
            deps.Complete();
            tree.Iterate(ref it);
            foreach (var o in it.Found)
                if (m_NearSeen.Add(o) && em.Exists(o) && !em.HasComponent<Deleted>(o) && em.HasComponent<Transform>(o) && Footprint(o, out var size))
                {
                    bool lot = em.HasComponent<Game.Buildings.Building>(o);
                    var box = ParkingPath.Body(em.GetComponentData<Transform>(o), size.x, size.y, soft: !lot && !em.HasComponent<ParkedCar>(o));
                    box.Lot = lot;
                    m_Near.Add(box);
                }
        }

        /// <summary>Straight there (Plan) if nothing is in the way, else along the lane to the gap nearest to the place and from there along the sidewalk. Null: neither.</summary>
        private Manoeuvre WayTo(Entity e, Transform from, Transform to, bool lamps)
        {
            float radius = math.max(45f, math.distance(from.m_Position.xz, to.m_Position.xz) + 10f);
            if (m_NearFor.of != e || m_NearFor.tick != m_Tick || m_NearFor.radius < radius) // many places are tried per vehicle
            {
                m_Near.Clear(); m_NearSeen.Clear();
                Collect(from.m_Position, radius);
                m_NearFor = (e, m_Tick, radius);
            }
            var boxes = InWay(e, from, lamps, to);
            var direct = Plan(from, to, Axle(e));
            if (Clear(e, direct, boxes)) return direct;

            var lane = EntityManager.GetComponentData<CarCurrentLane>(e).m_Lane;
            if (!EntityManager.HasComponent<EdgeLane>(lane)) return null;
            if (m_WayFor != (lane, m_Tick)) { m_WayIn = LanesAhead(lane, DriveMax); m_WayFor = (lane, m_Tick); }
            var (way, run, _) = m_WayIn;
            float axle = Axle(e);
            if (!Locate(way, from, axle, out float u0, out var a) || math.abs(a.x) > 1.2f || !Locate(way, to, axle, out float u1, out var b) || u1 > run) return null;
            var body = Body(e, from);
            if (!ParkingPath.In(Along(way), u0, u1, b, axle, body.HalfWidth * 2f, body.HalfLength * 2f, boxes, out float turn, out float over)) return null;
            return Track(way, null, ParkingPath.Poses(Along(way), u0, u1, float2.zero, b, turn, over, axle, from, to), axle);
        }

        /// <summary>
        /// Back onto the road without touching parked cars: beside the road up to the next driveway, free parking space or
        /// junction, and out there; reversing a little first if a car stands right in front. Null: no way now, or it does
        /// not stand along its lane (on a lot, nose in).
        /// </summary>
        private Manoeuvre WayOut(Entity e, Transform from)
        {
            var em = EntityManager;
            var cl = em.GetComponentData<CarCurrentLane>(e);
            if ((cl.m_LaneFlags & CarLaneFlags.EndReached) == 0 || cl.m_ChangeLane != Entity.Null || !em.HasComponent<EdgeLane>(cl.m_Lane) || !em.HasComponent<Curve>(cl.m_Lane)) return null;
            float axle = Axle(e);
            var body = Body(e, from);
            float width = body.HalfWidth * 2f, length = body.HalfLength * 2f;
            var (way, run, end) = LanesAhead(cl.m_Lane, em.GetComponentData<Curve>(cl.m_Lane).m_Length + DriveMax);
            if (!Locate(way, from, axle, out float u0, out var side) || math.abs(side.x) < 1f) return null;
            var line = Along(way);
            run = math.min(run, u0 + DriveMax);
            m_Near.Clear(); m_NearSeen.Clear(); m_NearFor = default;
            for (float u = math.max(0f, u0 - 10f); u < math.min(end, run + 30f); u += 15f) { line(u, out var p, out _); Collect(p, 18f); }
            foreach (bool lamps in new[] { true, false })
            {
                var boxes = InWay(e, from, lamps);
                foreach (float back in new[] { 0f, 4f, 8f })
                {
                    float start = u0 - back;
                    if (start < 0f) break;
                    Transform[] reverse = null;
                    if (back > 0f)
                    {
                        reverse = ParkingPath.Poses(line, u0, start, side, side, 0f, 1f, axle, from, null);
                        if (System.Array.Exists(reverse, p => !ParkingPath.Free(ParkingPath.Body(p, width, length), boxes))) break;
                    }
                    if (!ParkingPath.Out(line, start, run, end, side, axle, width, length, boxes, out float turn, out float over)) continue;
                    var track = ParkingPath.Poses(line, start, turn + over, side, float2.zero, turn, over, axle, reverse == null ? from : reverse[reverse.Length - 1], null);
                    var m = Track(way, reverse, track, axle);
                    var last = way[StepAt(way, turn + over + axle)];
                    var wait = way[StepAt(way, turn)];
                    if (!em.HasBuffer<LaneObject>(last.Lane) || !em.HasBuffer<LaneObject>(wait.Lane)) continue;
                    m.Lane = last.Lane; m.LaneT = math.clamp((turn + over + axle - last.Start) / last.Length, 0f, 0.98f);
                    // Listed where it turns in: traffic stops before that point, what is ahead of it drives on and clears the lane.
                    // Vanilla lists an Updated vehicle on the lane it is on, so that is where it "is" until it arrives.
                    OffLane(e);
                    cl.m_Lane = wait.Lane;
                    cl.m_CurvePosition = new float3(math.clamp((turn - wait.Start) / wait.Length, 0f, 0.98f)); // end-of-path flags stay, as in JoinGroup
                    em.SetComponentData(e, cl);
                    Log.Debug($"unit={m_Units.CallsignOf(e)} driving out after={turn - u0:0}m reversing={back:0}m past_lamps={!lamps} edge={Edge(wait.Lane).Index}");
                    return m;
                }
            }
            return null;
        }

        private static Manoeuvre Track(List<LaneStep> way, Transform[] back, Transform[] track, float axle)
        {
            int Frames(Transform[] poses, float speed) => (int)math.max(30f, poses.Length * 0.5f / speed * 60f); // a pose every half metre
            var first = back == null ? track[0] : back[0];
            return new Manoeuvre { From = first, Mid = track[0], To = track[track.Length - 1], Now = first, Axle = axle, Back = back, Track = track,
                First = back == null ? 0 : Frames(back, ReverseSpeed), Second = Frames(track, ManoeuvreSpeed), Roads = way.Select(w => w.Road).Distinct().ToArray() };
        }

        private bool Clear(Entity e, Manoeuvre m, List<ParkingPath.Box> boxes)
        {
            int n = math.max(8, (int)(math.distance(m.From.m_Position, m.Mid.m_Position) + math.distance(m.Mid.m_Position, m.To.m_Position)));
            for (int i = 1; i <= n; i++)
                if (!ParkingPath.Free(Body(e, PoseAt(m, (m.First + m.Second) * i / n)), boxes)) return false;
            return true;
        }

        // ---- The lanes ahead as one line ----

        private struct LaneStep { public Entity Lane, Road; public Bezier4x3 Curve; public float Start, Length; }

        /// <summary>
        /// The lane and those straight on from it, up to about <paramref name="metres"/>. run: how far the same sidewalk goes on
        /// beside them, up to the next junction or another kind of road; the way goes on a bit further, to turn onto the road there.
        /// </summary>
        private (List<LaneStep> way, float run, float end) LanesAhead(Entity lane, float metres)
        {
            var em = EntityManager;
            var way = new List<LaneStep>();
            float run = 0f, end = 0f;
            bool walk = true;
            Entity street = Edge(lane);
            while (lane != Entity.Null && way.Count < 16)
            {
                var c = em.GetComponentData<Curve>(lane);
                var road = Edge(lane);
                if (em.HasBuffer<ConnectedEdge>(road)) walk &= em.GetBuffer<ConnectedEdge>(road, true).Length < 3;
                else if (em.HasComponent<PrefabRef>(road) && em.HasComponent<PrefabRef>(street)) walk &= em.GetComponentData<PrefabRef>(road).m_Prefab == em.GetComponentData<PrefabRef>(street).m_Prefab;
                way.Add(new LaneStep { Lane = lane, Road = road, Curve = c.m_Bezier, Start = end, Length = math.max(0.1f, c.m_Length) });
                end += math.max(0.1f, c.m_Length);
                if (walk) run = end;
                if (end >= (walk ? metres : math.min(metres, run + 30f))) break;
                lane = StraightOn(lane, road, way);
            }
            return (way, run, end);
        }

        /// <summary>The car lane that goes on from the end of this one with the least turning; Null at a dead end.</summary>
        private Entity StraightOn(Entity lane, Entity road, List<LaneStep> way)
        {
            var em = EntityManager;
            if (!em.HasComponent<Lane>(lane)) return Entity.Null;
            var owners = new List<Entity>();
            void Around(Entity node) { if (em.HasBuffer<ConnectedEdge>(node)) foreach (var ce in em.GetBuffer<ConnectedEdge>(node, true)) if (ce.m_Edge != road) owners.Add(ce.m_Edge); }
            if (em.HasComponent<Edge>(road))
            {
                var ends = em.GetComponentData<Edge>(road);
                owners.Add(ends.m_Start); owners.Add(ends.m_End);
                Around(ends.m_Start); Around(ends.m_End);
            }
            else Around(road);
            var from = em.GetComponentData<Lane>(lane).m_EndNode;
            var bez = em.GetComponentData<Curve>(lane).m_Bezier;
            float2 dir = math.normalizesafe(MathUtils.Tangent(bez, 1f).xz);
            Entity best = Entity.Null; float bestDot = 0.3f; // sharper turns are another street
            foreach (var owner in owners)
            {
                if (!em.HasBuffer<SubLane>(owner)) continue;
                foreach (var sub in em.GetBuffer<SubLane>(owner, true))
                {
                    var l = sub.m_SubLane;
                    if (!em.HasComponent<Game.Net.CarLane>(l) || em.HasComponent<MasterLane>(l) || !em.HasComponent<Lane>(l) || !em.HasComponent<Curve>(l) || !em.HasBuffer<LaneObject>(l)
                        || !em.GetComponentData<Lane>(l).m_StartNode.EqualsIgnoreCurvePos(from) || way.Exists(w => w.Lane == l)) continue;
                    var prefab = em.GetComponentData<PrefabRef>(l).m_Prefab;
                    if (!em.HasComponent<CarLaneData>(prefab) || (em.GetComponentData<CarLaneData>(prefab).m_RoadTypes & RoadTypes.Car) == 0) continue; // a bike lane
                    float dot = math.dot(dir, math.normalizesafe(MathUtils.Tangent(em.GetComponentData<Curve>(l).m_Bezier, 1f).xz));
                    if (dot > bestDot) { bestDot = dot; best = l; }
                }
            }
            return best;
        }

        private static int StepAt(List<LaneStep> way, float u)
        {
            int i = way.Count - 1;
            while (i > 0 && way[i].Start > u) i--;
            return i;
        }

        private static ParkingPath.Line Along(List<LaneStep> way) => (float u, out float3 pos, out float3 dir) =>
        {
            var s = way[StepAt(way, u)];
            float t = math.saturate((u - s.Start) / s.Length);
            pos = MathUtils.Position(s.Curve, t);
            dir = MathUtils.Tangent(s.Curve, t);
        };

        /// <summary>Where the vehicle's rear axle is beside those lanes. False: it does not stand along them.</summary>
        private static bool Locate(List<LaneStep> way, Transform t, float axle, out float u, out float2 side)
        {
            float3 fwd = math.forward(t.m_Rotation), p = t.m_Position - fwd * axle;
            float best = float.MaxValue;
            u = 0f; side = default;
            bool along = false;
            foreach (var s in way)
            {
                float d = EmergencyLaneSystem.Nearest(s.Curve, p, out float at);
                if (d >= best) continue;
                best = d;
                float3 off = p - MathUtils.Position(s.Curve, at), dir = MathUtils.Tangent(s.Curve, at);
                u = s.Start + at * s.Length;
                side = new float2(math.dot(off, ParkingPath.Right(dir)), off.y);
                float2 flat = math.normalizesafe(dir.xz);
                along = math.dot(flat, math.normalizesafe(fwd.xz)) > 0.94f && math.abs(math.dot(off.xz, flat)) < 1f; // 20 degrees
            }
            return along;
        }

        private const int TrafficWait = 1800; // ~30 s, then it goes on: two of them may be waiting for each other

        /// <summary>
        /// Something moves or queues where the vehicle is about to drive: another car on these roads, or one of our units that set
        /// out before it. Not what it touches already.
        /// </summary>
        private bool TrafficInWay(Entity e, Manoeuvre m)
        {
            var em = EntityManager;
            ParkingPath.Box now = Body(e, m.Now), soon = Body(e, PoseAt(m, m.Frame + 20)), then = Body(e, PoseAt(m, m.Frame + 45));
            bool In(in ParkingPath.Box b) => (ParkingPath.Hits(soon, b) || ParkingPath.Hits(then, b)) && !ParkingPath.Hits(now, b);
            foreach (var kv in m_Manoeuvres)
                if (kv.Key != e && em.Exists(kv.Key) && (kv.Value.Started < m.Started || kv.Value.Started == m.Started && kv.Key.Index < e.Index) && In(Body(kv.Key, kv.Value.Now))) return true;
            foreach (var road in m.Roads)
            {
                if (!em.HasBuffer<SubLane>(road)) continue;
                foreach (var sub in em.GetBuffer<SubLane>(road, true))
                {
                    if (!em.HasBuffer<LaneObject>(sub.m_SubLane) || !em.HasComponent<Game.Net.CarLane>(sub.m_SubLane) && !em.HasComponent<Game.Net.TrackLane>(sub.m_SubLane)) continue;
                    foreach (var o in em.GetBuffer<LaneObject>(sub.m_SubLane, true))
                    {
                        var v = o.m_LaneObject;
                        if (v == e || !em.Exists(v) || !em.HasComponent<Transform>(v) || !em.HasComponent<PrefabRef>(v) || m_Manoeuvres.ContainsKey(v)) continue;
                        if (In(Body(v, em.GetComponentData<Transform>(v)))) return true;
                    }
                }
            }
            return false;
        }

        /// <summary>Every frame: moves the vehicles on their way one step. Updated makes vanilla draw them there and keeps them listed on their lane.</summary>
        private void DriveManoeuvres()
        {
            if (m_Manoeuvres.Count == 0) return;
            var em = EntityManager;
            foreach (var e in new List<Entity>(m_Manoeuvres.Keys))
            {
                var m = m_Manoeuvres[e];
                // Driving already: vanilla steers it back into its lane from here.
                if (!em.Exists(e) || em.HasComponent<Deleted>(e) || em.HasComponent<Moving>(e) || !em.HasComponent<CarCurrentLane>(e)) { m_Manoeuvres.Remove(e); continue; }
                if (m.Waited < TrafficWait)
                {
                    if (((m_Tick + e.Index) & 3) == 0) m.Waits = TrafficInWay(e, m);
                    if (m.Waits) { m.Waited++; continue; }
                }
                m.Now = PoseAt(m, ++m.Frame);
                em.SetComponentData(e, m.Now);
                if (!em.HasComponent<Updated>(e)) em.AddComponent<Updated>(e);
                if (m.Frame < m.First + m.Second) continue;
                m_Manoeuvres.Remove(e);
                if (m.Leaving) { Try(e, "restore", () => { OntoLane(e, m); Restore(e); }); continue; }
                if (!m_Spots.TryGetValue(e, out var s) || s.length <= 0f) continue; // stands on the road
                OffLane(e);
            }
        }

        /// <summary>Its ambulance crew is done and vanilla waits for the patient to get in.</summary>
        private bool Boarding(Entity v)
        {
            var em = EntityManager;
            if (!em.Exists(v) || em.HasComponent<Deleted>(v) || !em.HasComponent<Stopped>(v) || !em.HasComponent<Ambulance>(v) || !em.HasComponent<CarCurrentLane>(v) || !em.HasComponent<PathOwner>(v)) return false;
            var a = em.GetComponentData<Ambulance>(v);
            return a.m_TargetPatient != Entity.Null && (a.m_State & (AmbulanceFlags.Transporting | AmbulanceFlags.Returning)) == 0
                && VehicleUtils.PathEndReached(em.GetComponentData<CarCurrentLane>(v)) && !VehicleUtils.RequireNewPath(em.GetComponentData<PathOwner>(v));
        }

        private const int LeaveWait = 2700; // ~45 s for a way out to open up
        private readonly Dictionary<Entity, (int since, int next, bool held)> m_Leaving = new Dictionary<Entity, (int, int, bool)>();

        private static SidewalkParkingSystem s_This;
        private readonly HashSet<Entity> m_Released = new HashSet<Entity>(); // freed by others while parked aside: still held, by us now

        /// <summary>For ReleaseVehicle: a vehicle parked aside stays held until it has driven out (Leave), which then frees it.</summary>
        public static bool KeepUntilOut(Entity v)
        {
            if (s_This == null || !s_This.m_Spots.TryGetValue(v, out var s) || s.length <= 0f) return false;
            s_This.m_Released.Add(v);
            return true;
        }

        /// <summary>Ends the hold of a vehicle on its way out (Leave). The path end stays as it is: vanilla or the owner of the call decides what is next.</summary>
        private void LetGo(Entity e)
        {
            bool released = m_Released.Remove(e);
            if (m_Leaving.TryGetValue(e, out var w)) m_Leaving.Remove(e);
            if ((w.held || released) && EntityManager.Exists(e) && !EntityManager.HasComponent<Deleted>(e) && EntityManager.HasComponent<TripSource>(e)) EntityManager.RemoveComponent<TripSource>(e);
        }

        /// <summary>
        /// Back to the lane: drives there and is restored (Restore) on arrival. Counts as parked until then. Vanilla is kept off it
        /// meanwhile: it would start it at once and steer straight for the lane, through the parked cars.
        /// </summary>
        private void Leave(Entity e)
        {
            var em = EntityManager;
            if (m_Manoeuvres.TryGetValue(e, out var m) && m.Leaving && em.Exists(e) && !em.HasComponent<Moving>(e)) return; // on its way
            bool aside = m_Spots.TryGetValue(e, out var s) && s.length > 0f && em.Exists(e) && !em.HasComponent<Deleted>(e) && !em.HasComponent<Moving>(e) && em.HasComponent<CarCurrentLane>(e);
            if (!aside) { Restore(e); return; }
            if (!m_Leaving.TryGetValue(e, out var w))
            {
                w = (m_Tick, m_Tick, !em.HasComponent<TripSource>(e));
                if (w.held) ResponderDispatchSystem.HoldVehicle(em, e, 7200); // the timer only counts if we lose track of it (~2 min)
                m_Leaving[e] = w;
            }
            if (m_Tick < w.next) return;
            var from = Shown(e);
            var way = WayOut(e, from) ?? DirectOut(e, from, m_Tick - w.since > LeaveWait);
            if (way == null) { m_Leaving[e] = (w.since, m_Tick + 60, w.held); return; } // e.g. the unit in front has to leave first
            way.Leaving = true;
            m_Parked[e] = way.To;
            Begin(e, way);
            var lane = em.GetComponentData<CarCurrentLane>(e);
            VehicleOps.Relist(em, lane.m_Lane, e, lane.m_CurvePosition.xy); // traffic lets it out
        }

        /// <summary>Straight to its lane, a bit further on or where it stopped, if no car stands in between. <paramref name="anyway"/>: it has waited long enough.</summary>
        private Manoeuvre DirectOut(Entity e, Transform from, bool anyway)
        {
            var em = EntityManager;
            m_Near.Clear(); m_NearSeen.Clear(); m_NearFor = default;
            Collect(from.m_Position, 45f);
            var boxes = InWay(e, from, lamps: false);
            var cl = em.GetComponentData<CarCurrentLane>(e);
            var back = Plan(from, m_Parked[e], Axle(e));
            back.Lane = cl.m_Lane; back.LaneT = cl.m_CurvePosition.x;
            var ahead = JoinAhead(e, from, out var join, out float t) ? Plan(from, join, Axle(e)) : null;
            if (ahead != null) { ahead.Lane = cl.m_Lane; ahead.LaneT = t; }
            var way = ahead != null && Clear(e, ahead, boxes) ? ahead : Clear(e, back, boxes) ? back : null;
            if (way == null && anyway)
            {
                way = ahead ?? back;
                Log.Info($"unit={m_Units.CallsignOf(e)} no way out between the parked cars, leaving anyway edge={Edge(cl.m_Lane).Index}");
            }
            if (way != ahead || way == null) return way;
            VehicleOps.Unlist(em, cl.m_Lane, e);
            cl.m_CurvePosition = new float3(t); // like JoinGroup: end-of-path flags stay
            em.SetComponentData(e, cl);
            return way;
        }

        /// <summary>It is on the road again: from here on it is where its way out ended.</summary>
        private void OntoLane(Entity e, Manoeuvre m)
        {
            var em = EntityManager;
            var cl = em.GetComponentData<CarCurrentLane>(e);
            if (m.Lane == cl.m_Lane && m.LaneT == cl.m_CurvePosition.x || !em.HasBuffer<LaneObject>(m.Lane) || em.HasComponent<Deleted>(m.Lane)) return;
            OffLane(e);
            cl.m_Lane = m.Lane;
            cl.m_CurvePosition = new float3(m.LaneT);
            em.SetComponentData(e, cl);
            if (em.HasBuffer<CarNavigationLane>(e)) em.GetBuffer<CarNavigationLane>(e).Clear(); // lanes of the old approach
            // A route asked for meanwhile starts at the old place.
            if (!em.HasComponent<PathOwner>(e)) return;
            var po = em.GetComponentData<PathOwner>(e);
            if ((po.m_State & (PathFlags.Pending | PathFlags.Updated)) == 0) return;
            po.m_State |= PathFlags.Obsolete;
            em.SetComponentData(e, po);
        }

        /// <summary>A place on its lane a bit further on, instead of reversing to where it stopped, if nobody is there and it has no new path yet.</summary>
        private bool JoinAhead(Entity e, Transform from, out Transform join, out float t)
        {
            var em = EntityManager;
            join = default; t = 0f;
            var cl = em.GetComponentData<CarCurrentLane>(e);
            if ((cl.m_LaneFlags & CarLaneFlags.EndReached) == 0 || cl.m_ChangeLane != Entity.Null || !em.HasComponent<Curve>(cl.m_Lane) || !em.HasBuffer<LaneObject>(cl.m_Lane) || !em.HasComponent<EdgeLane>(cl.m_Lane)) return false;
            if (em.HasComponent<PathOwner>(e) && (em.GetComponentData<PathOwner>(e).m_State & (PathFlags.Pending | PathFlags.Updated)) != 0) return false;
            var curve = em.GetComponentData<Curve>(cl.m_Lane);
            float length = math.max(1f, curve.m_Length), room = Length(e) / length;
            MathUtils.Distance(curve.m_Bezier, from.m_Position, out float at);
            float3 dir = MathUtils.Tangent(curve.m_Bezier, at);
            if (math.dot(dir, math.forward(m_Parked[e].m_Rotation)) <= 0f || math.dot(dir, math.forward(from.m_Rotation)) <= 0f) return false; // driven against the curve, or turned round
            t = at + 9f / length;
            if (t > 0.95f || t <= cl.m_CurvePosition.x) return false;
            foreach (var o in em.GetBuffer<LaneObject>(cl.m_Lane, true))
                if (o.m_LaneObject != e && o.m_CurvePosition.y > t - room && o.m_CurvePosition.x < t + room) return false;
            join = new Transform(MathUtils.Position(curve.m_Bezier, t), quaternion.LookRotationSafe(MathUtils.Tangent(curve.m_Bezier, t), math.up()));
            return true;
        }

        public static void SelfCheck()
        {
            ParkingPath.SelfCheck();
            var kerb = new Bezier4x3(new float3(0, 0, 0), new float3(0, 0, 10), new float3(0, 0, 20), new float3(0, 0, 30));
            float3 north = new float3(0, 0, 1);
            if (Touches(kerb, new float3(3f, 0, 15), north, 2.5f, 2.4f) || !Touches(kerb, new float3(2f, 0, 15), north, 2.5f, 2.4f)
                || !Touches(kerb, new float3(3f, 0, 15), math.normalize(new float3(-1, 0, 1)), 2.5f, 2.4f) || Touches(kerb, new float3(0f, 8f, 15), north, 2.5f, 2.4f))
                throw new System.Exception("SidewalkParking self-check failed: tram track");
            foreach (float yaw in new[] { 0.3f, -0.3f, 2.9f })
                if (math.abs(math.forward(Along(kerb, 0.5f, quaternion.RotateY(yaw))).x) > 0.01f || math.dot(math.forward(Along(kerb, 0.5f, quaternion.RotateY(yaw))), math.forward(quaternion.RotateY(yaw))) < 0.9f)
                    throw new System.Exception("SidewalkParking self-check failed: not parallel to the kerb");
            if (LotPlace(1f, 7f, 12f) != 7.5f || LotPlace(1f, 7f, 25f) <= LotPlace(8f, 7f, 25f) || LotPlace(25f, 7f, 25f) != 28.5f) throw new System.Exception("SidewalkParking self-check failed: lot order");
            void Expect(bool ok, string what) { if (!ok) throw new System.Exception("SidewalkParking self-check failed: " + what); }
            // 5 m sidewalk: fully behind the kerb, also with an inset, and still on it. 1 m: as far off the road as allowed.
            Expect(FromCentre(3f, 8f, 2.4f, 0f, PastLot) - 1.2f >= 3f && FromCentre(3f, 8f, 2.4f, 1.5f, PastLot) + 1.2f <= 8f && math.abs(FromCentre(3f, 4f, 2.4f, 0f, PastLot) - 3.7f) < 0.01f, "off the road on a wide sidewalk");
            // Driveway lane running across the street to the far side: only the part on the property counts.
            Expect(LongestRun(new[] { true, false, false, true, true, true }) == (3, 5) && LongestRun(new[] { false, false }) == (0, -1), "lot lane cut at the street");
            var a = new Transform(float3.zero, quaternion.identity);
            foreach (var at in new[] { new float3(4, 0, 10), new float3(4, 0, 0), new float3(-4, 0, 2), new float3(4, 0, -9), new float3(0, 0, 12), new float3(4, 0, 25), new float3(0.3f, 0, 20) })
            {
                var b = new Transform(at, quaternion.identity);
                const float axle = 1.8f;
                var m = Plan(a, b, axle);
                int n = m.First + m.Second;
                Expect(math.distance(PoseAt(m, n).m_Position, at) < 0.01f, "arrives");
                var prev = a;
                for (int f = 1; f <= n; f++)
                {
                    var p = PoseAt(m, f);
                    float3 step = p.m_Position - prev.m_Position, fwd = math.forward(p.m_Rotation);
                    Expect(math.length(step) < 0.3f, $"no jump at {at}");
                    Expect(fwd.z > 0.6f, $"does not turn sideways at {at}");
                    float3 roll = step - (fwd - math.forward(prev.m_Rotation)) * axle; // the rear axle's step
                    Expect(math.length(roll) < 0.01f || math.abs(math.dot(math.normalize(roll), fwd)) > 0.99f, $"rear axle rolls, does not slide at {at}");
                    Expect(at.z < 20f || f > n / 3 || math.abs(p.m_Position.x) < 0.01f, $"starts straight at {at}");
                    prev = p;
                }
            }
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
            bool pedestrian = EmergencyLaneSystem.IsPedestrianStreet(em, carLane);
            var middle = em.GetComponentData<Curve>(edge).m_Bezier;
            foreach (var sub in em.GetBuffer<SubLane>(edge))
            {
                if (!em.HasComponent<PedestrianLane>(sub.m_SubLane) || !em.HasComponent<Curve>(sub.m_SubLane)) continue;
                var bez = em.GetComponentData<Curve>(sub.m_SubLane).m_Bezier;
                float d = MathUtils.Distance(bez, pos, out float t);
                if (pedestrian && MathUtils.Distance(middle, MathUtils.Position(bez, t), out _) < 1f) continue; // walkway down the middle: on neither side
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

        /// <summary>Parallel to the sidewalk there, in the direction the vehicle faces: as it stopped, often at an angle, its nose or tail stuck out into the lane.</summary>
        private static quaternion Along(Bezier4x3 sidewalk, float t, quaternion heading)
        {
            float3 dir = MathUtils.Tangent(sidewalk, math.saturate(t)), fwd = math.forward(heading);
            dir.y = 0f; fwd.y = 0f;
            dir = math.normalizesafe(dir, math.normalizesafe(fwd, new float3(0, 0, 1)));
            return quaternion.LookRotationSafe(math.dot(dir, fwd) < 0f ? -dir : dir, math.up());
        }

        /// <summary>
        /// Spot on the sidewalk next to the vehicle (fully off the carriageway, see OffRoad) that no other parked
        /// vehicle occupies. Tries right next to it first, then one vehicle length ahead/behind, then two.
        /// </summary>
        private bool TryFreeSpot(Entity e, quaternion rotation, Entity edge, Bezier4x3 sidewalk, float t, float width, float length, out float3 spot, out float spotT)
        {
            float laneLength = math.max(MathUtils.Length(sidewalk), 1f);
            spotT = t;
            try
            {
            // Spots it can simply drive into forwards first (also further from the kerb), then those it has to reverse into.
            foreach (bool forwards in new[] { true, false })
            foreach (float inset in Insets)
            {
            m_Inset = inset;
            foreach (int step in new[] { 0, 1, -1, 2, -2, 3, -3, 4, -4 })
            {
                float ct = t + step * length / laneLength;
                spotT = ct;
                if (!AwayFromEnds(ct, laneLength, length)) continue; // stay on this sidewalk, off the crossing
                if (OffRoad(edge, MathUtils.Position(sidewalk, ct), width, out spot) && SpotFree(spot, length, MathUtils.Tangent(sidewalk, ct), width)
                    && Forwards(e, spot, Along(sidewalk, ct, rotation)) == forwards && !TooFar(e, spot) && Reachable(e, new Transform(spot, Along(sidewalk, ct, rotation)), lamps: !m_AnyWay)) return true;
            }
            }
            }
            finally { m_Inset = 0f; }
            spot = default;
            return false;
        }

        /// <summary>Metres from the edge curve to the lot line on the side of <paramref name="outward"/>. A road with more lanes one way is not centred on its curve.</summary>
        private float LotLine(Entity edge, float et, float3 outward)
        {
            var c = EntityManager.GetComponentData<NetCompositionData>(EntityManager.GetComponentData<Composition>(edge).m_Edge);
            float3 dir = MathUtils.Tangent(EntityManager.GetComponentData<Curve>(edge).m_Bezier, et);
            bool right = dir.x * outward.z - dir.z * outward.x < 0f;
            return c.m_Width * 0.5f + (right ? -c.m_MiddleOffset : c.m_MiddleOffset);
        }

        private const float GrassMargin = 0.6f; // parked parallel: road-side edge this far behind the kerb, grass strips included, where there is room
        private float m_OverKerb; // metres the last OffRoad position still reaches into the lane
        private const float PastLot = 0.9f;   // metres a vehicle may reach past the lot line where the sidewalk is too narrow for it: fully off the lane counts more
        private const float PastLotTram = 2f; // the same as a last resort beside tram tracks
        private const float MaxOnRoad = 0.4f; // metres a vehicle parked aside may reach into the outer lane
        private bool m_PedestrianEdge; // the last OffRoad was on a pedestrian street
        private float m_Inset;         // metres further from the kerb (pedestrian street: from its side), tried when something stands there
        private static readonly float[] Insets = { 0f, 0.5f, 1f, 1.5f, 2f, 3f };
        private float m_MaxOnRoad = MaxOnRoad; // for the vehicle being parked now
        private bool m_TramRoad; // the vehicle being parked now stands on a road with a tram line
        private bool m_HalfOnOk; // the vehicle being parked now may stand half on the road
        private const float KerbMargin = 0.3f; // a vehicle on the sidewalk keeps its road-side edge this far behind the kerb

        /// <summary>
        /// Position beside <paramref name="p"/> (a point on a sidewalk of <paramref name="edge"/>) where a vehicle of
        /// <paramref name="width"/> stands fully off the carriageway: its road-side edge KerbMargin behind the kerb, the
        /// outer edge of the outermost car, parking or track lane on that side. Centring it on the footpath left wide vehicles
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
            var edgeBez = em.GetComponentData<Curve>(edge).m_Bezier;
            MathUtils.Distance(edgeBez, p, out float et);
            float3 centre = MathUtils.Position(edgeBez, et);
            float3 outward = p - centre; outward.y = 0f;
            if (math.lengthsq(outward) < 0.01f) return false;
            outward = math.normalize(outward);
            float roadHalf = LotLine(edge, et, outward);
            float kerb = 0f;
            m_PedestrianEdge = false;
            foreach (var sub in em.GetBuffer<SubLane>(edge, true))
            {
                var l = sub.m_SubLane;
                // Tracks too: where they run outside the car lanes, the "sidewalk" began on them.
                bool car = em.HasComponent<Game.Net.CarLane>(l) || em.HasComponent<Game.Net.ParkingLane>(l);
                if (!car && !em.HasComponent<Game.Net.TrackLane>(l)) continue;
                // Only lanes along the road: one into a driveway crosses the sidewalk, which then counted as road there.
                if (!em.HasComponent<EdgeLane>(l) || !em.HasComponent<Curve>(l) || !em.HasComponent<PrefabRef>(l)) continue;
                m_PedestrianEdge |= car && EmergencyLaneSystem.IsPedestrianStreet(em, l);
                var bez = em.GetComponentData<Curve>(l).m_Bezier;
                MathUtils.Distance(bez, centre, out float lt);
                float offset = math.dot(MathUtils.Position(bez, lt) - centre, outward);
                if (offset <= 0f) continue; // other side of the road
                var prefab = em.GetComponentData<PrefabRef>(l).m_Prefab;
                float half = em.HasComponent<NetLaneData>(prefab) ? em.GetComponentData<NetLaneData>(prefab).m_Width * 0.5f : 1.5f;
                kerb = math.max(kerb, offset + half);
            }
            if (m_PedestrianEdge && width > 0f)
            {
                // No kerb there: all the way to the side of the street (m_Inset: less far, past a lamp or tree), in its own half.
                float side = roadHalf - KerbMargin - width * 0.5f - m_Inset;
                if (side < width * 0.5f) return false;
                m_OverKerb = 0f;
                pos = centre + outward * side;
                pos.y = p.y;
                return true;
            }
            // Narrow sidewalk: give up the kerb margin and up to PastLot past the lot line. Still sticking out further than
            // passing cars leave free beside them: no spot, the vehicle stays on the road and the others overtake it.
            // m_HalfOnOk (pedestrian streets): half on the sidewalk is still better than in the way.
            float centreOff = FromCentre(kerb, roadHalf, width, m_Inset, m_AnyWay && m_TramRoad ? PastLotTram : PastLot);
            if (m_Inset > 0f && centreOff > roadHalf - width * 0.5f) return false;
            if (centreOff < kerb - 0.1f || !m_HalfOnOk && kerb - (centreOff - width * 0.5f) > m_MaxOnRoad) return false;
            m_OverKerb = kerb - (centreOff - width * 0.5f);
            pos = centre + outward * centreOff;
            pos.y = p.y;
            return true;
        }

        /// <summary>Metres from the road's centre to the vehicle's: behind the kerb, <paramref name="inset"/> further where trees or lamps stand along it, at most <paramref name="past"/> over the lot line.</summary>
        private static float FromCentre(float kerb, float roadHalf, float width, float inset, float past) =>
            math.min(kerb + (width > 0f ? GrassMargin : KerbMargin) + width * 0.5f, roadHalf + past - width * 0.5f) + inset;

        private const float EndClearance = 8f; // metres kept free at both ends of a sidewalk: crosswalk and corner
        private const float EndClearanceTight = 1f; // v2, when the vehicle would have to stay on the road otherwise
        private float m_EndClear = EndClearance;
        private bool m_AnyWay; // drives there past lamp posts and trees (never through cars): better than staying on the road

        /// <summary>True if <paramref name="t"/> on a sidewalk of that length is clear of the crosswalks at its ends.</summary>
        private bool AwayFromEnds(float t, float laneLength, float length) =>
            t * laneLength >= m_EndClear + length * 0.5f && (1f - t) * laneLength >= m_EndClear + length * 0.5f;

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
                        if (!em.HasComponent<Curve>(l) || !(parking ? RealParking(l) : em.HasComponent<PedestrianLane>(l))) continue;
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
                    if (TooFar(vehicle, candidate.Pos) || !Reachable(vehicle, new Transform(candidate.Pos, candidate.Rot))) continue;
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
            float kerbOff = MathUtils.Distance(em.GetComponentData<Curve>(edge).m_Bezier, kerbPt, out float et);
            float roadHalf = LotLine(edge, et, outward);
            float a = math.radians(45f), body = length - 1.5f; // Length() adds a 1.5 m gap
            float extent = body * 0.5f * math.sin(a) + width * 0.5f * math.cos(a); // half the footprint across the road
            float into = math.min(extent, roadHalf - 0.3f - kerbOff - extent); // centre outward from kerbPt
            if (into < -KerbMargin || !m_HalfOnOk && into < extent - m_MaxOnRoad) return false; // sticks out into the lane
            outward.y = 0f; forward.y = 0f;
            var dir = math.normalizesafe(math.normalizesafe(forward) * math.cos(a) + math.normalizesafe(outward) * math.sin(a));
            pos = kerbPt + math.normalizesafe(outward) * into; pos.y = p.y;
            rot = quaternion.LookRotationSafe(dir, math.up());
            return SpotFree(pos, length, dir, width);
        }

        /// <summary>
        /// Free metres of the parking lane before/after t. Each occupant counts with its real length (a fire engine is
        /// ~10 m; counted as 5 m, an ambulance was parked half under one - seen in game), a bike only with its own.
        /// </summary>
        private (float before, float after) ParkingGap(Entity parkingLane, float t, float laneLength)
        {
            var em = EntityManager;
            float before = t * laneLength, after = (1f - t) * laneLength;
            if (!em.HasBuffer<LaneObject>(parkingLane)) return (0f, 0f);
            foreach (var o in em.GetBuffer<LaneObject>(parkingLane, true))
            {
                float d = ((o.m_CurvePosition.x + o.m_CurvePosition.y) * 0.5f - t) * laneLength;
                float half = 2.5f; // unknown
                if (m_Spots.TryGetValue(o.m_LaneObject, out var s) && s.length > 0f) half = s.length * 0.5f;
                else if (em.Exists(o.m_LaneObject) && em.HasComponent<PrefabRef>(o.m_LaneObject)) half = Length(o.m_LaneObject) * 0.5f;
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
            // Every straight spot in reach comes before standing at an angle, those it can drive into forwards first.
            foreach (var (angled, ahead) in new[] { (false, true), (false, false), (true, false) })
            for (int i = 0; i <= 2 * (int)(search / 3f); i++)
            {
                float ct = t + (i == 0 ? 0f : (i % 2 == 1 ? 1f : -1f) * ((i + 1) / 2) * 3f) / laneLength;
                if (ct < 0.02f || ct > 0.98f) continue;
                var (before, after) = ParkingGap(parkingLane, ct, laneLength);
                float gap = before + after;
                float centreT = math.clamp(ct + (after - before) * 0.5f / laneLength, 0.02f, 0.98f); // middle of the gap
                float3 p = MathUtils.Position(bez, centreT);
                if (!angled) p += outward * math.max(0f, width * 0.5f - half); // wider than the lane: over the kerb, not into traffic
                if (!angled)
                {
                    var straight = new Transform(p, quaternion.LookRotationSafe(forward, math.up()));
                    if (gap < length + 1f || ahead && !Forwards(e, p, straight.m_Rotation) || !SpotFree(p, length + 1.5f, forward, width) || search > 6f && TooFar(e, p) || !Reachable(e, straight)) continue;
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
                    if (!SpotFree(pos, length + 1.5f, dir, width) || !Reachable(e, new Transform(pos, quaternion.LookRotationSafe(dir, math.up())))) continue;
                    spot = new CornerSpot { Pos = pos, Rot = quaternion.LookRotationSafe(dir, math.up()), ParkingLane = parkingLane, Curve = bez, LaneT = centreT, ToRoad = -outward, Forward = forward, Angled = true };
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// A parking lane one can stand in. Roads without parking spaces have an invisible one of no width right at the kerb
        /// (vanilla: stopping there): centred on that, half the vehicle stood in the road beside the widest sidewalk.
        /// </summary>
        private bool RealParking(Entity lane) => EntityManager.HasComponent<Game.Net.ParkingLane>(lane)
            && (EntityManager.GetComponentData<Game.Net.ParkingLane>(lane).m_Flags & ParkingLaneFlags.VirtualLane) == 0;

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
                if (!RealParking(sub.m_SubLane) || !em.HasComponent<Curve>(sub.m_SubLane)) continue;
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

        private float VehicleWidth(Entity e) => VehicleOps.Width(EntityManager, e);

        /// <param name="fwd">Direction the vehicle would face there; <paramref name="width"/> its width (static obstacles).</param>
        private bool SpotFree(float3 pos, float length, float3 fwd, float width)
        {
            foreach (var other in m_Spots.Values)
                if (other.length > 0f && math.distance(other.spot.xz, pos.xz) < (length + other.length) * 0.5f) return false;
            // Vehicles standing in the lane count too: nothing parks on the sidewalk right beside them.
            foreach (var v in OnRoad)
                if (EntityManager.Exists(v) && math.distance(EntityManager.GetComponentData<Transform>(v).m_Position.xz, pos.xz) < (length + Length(v)) * 0.5f) return false;
            // Beside tram tracks a lamp post in the way is the lesser evil, once nothing else is left.
            return !OnTrack(pos, length, fwd, width) && !Obstructed(pos, length, fwd, width, solids: !(m_AnyWay && m_TramRoad));
        }

        private const float TramHalf = 1.25f; // half a tram's width

        /// <summary>A tram or train on any track there, of this road or another one, would hit the vehicle.</summary>
        private bool OnTrack(float3 pos, float length, float3 fwd, float width)
        {
            var em = EntityManager;
            fwd.y = 0f; fwd = math.normalizesafe(fwd, new float3(0, 0, 1));
            float reach = length * 0.5f + 3f, half = math.max(0f, (length - 1.5f - width) * 0.5f); // Length() adds a 1.5 m gap
            var it = new Near { Box = new Bounds2(pos.xz - reach, pos.xz + reach), Found = new List<Entity>() };
            var tree = m_NetSearch.GetNetSearchTree(readOnly: true, out var deps);
            deps.Complete();
            tree.Iterate(ref it);
            foreach (var net in it.Found)
            {
                if (!em.Exists(net) || em.HasComponent<Deleted>(net) || !em.HasBuffer<SubLane>(net)) continue;
                foreach (var sub in em.GetBuffer<SubLane>(net, true))
                    if (em.HasComponent<Game.Net.TrackLane>(sub.m_SubLane) && em.HasComponent<Curve>(sub.m_SubLane)
                        && Touches(em.GetComponentData<Curve>(sub.m_SubLane).m_Bezier, pos, fwd, half, width * 0.5f + TramHalf)) return true;
            }
            return false;
        }

        /// <summary>The track comes closer than <paramref name="clear"/> to the vehicle's middle line (<paramref name="half"/> metres either way). Not one in a tunnel or on a bridge.</summary>
        private static bool Touches(Bezier4x3 track, float3 pos, float3 fwd, float half, float clear)
        {
            for (int i = -2; i <= 2; i++)
            {
                float3 p = pos + fwd * (half * i * 0.5f);
                MathUtils.Distance(track.xz, p.xz, out float t);
                float3 q = MathUtils.Position(track, t);
                if (math.abs(q.y - p.y) < 3f && math.distance(q.xz, p.xz) < clear) return true;
            }
            return false;
        }

        /// <summary>A fire engine at work on a road with a tram line makes way for the trams, if there is room beside the tracks.</summary>
        public void ParkOffTracks(Entity e)
        {
            if (!Mod.Setting.ParkOnSidewalk || m_Parked.ContainsKey(e) || !EntityManager.HasComponent<Stopped>(e) || !OnTramRoad(e)) return;
            Try(e, "park", () => Park(e, 0f, Entity.Null));
        }

        private Entity m_OwnLot; // building whose lot a spot may be on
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
        /// <paramref name="emptyStopOk"/>: a bus stop without a bus is no obstacle. <paramref name="stops"/>: bus stops are
        /// collected there instead (the caller watches them); only a shelter standing in the footprint still blocks.
        public bool SpotBlocked(float3 pos, float length, float3 fwd, float width, bool emptyStopOk = false, List<Entity> stops = null) =>
            Obstructed(pos, length, fwd, width, emptyStopOk, stops);

        /// <summary>No bus at the stop or just taking it and, with <paramref name="nobodyWaiting"/>, no passengers waiting there.</summary>
        public static bool StopEmpty(EntityManager em, Entity stop, bool nobodyWaiting)
        {
            if (em.HasComponent<Game.Routes.BoardingVehicle>(stop))
            {
                var b = em.GetComponentData<Game.Routes.BoardingVehicle>(stop);
                if (b.m_Vehicle != Entity.Null || b.m_Testing != Entity.Null) return false;
            }
            if (nobodyWaiting && em.HasBuffer<Game.Routes.ConnectedRoute>(stop))
                foreach (var r in em.GetBuffer<Game.Routes.ConnectedRoute>(stop, true))
                    if (em.HasComponent<Game.Routes.WaitingPassengers>(r.m_Waypoint) && em.GetComponentData<Game.Routes.WaitingPassengers>(r.m_Waypoint).m_Count > 0) return false;
            return true;
        }

        private bool Obstructed(float3 pos, float length, float3 fwd, float width, bool emptyStopOk = false, List<Entity> stops = null, bool solids = false)
        {
            var em = EntityManager;
            fwd.y = 0f; fwd = math.normalizesafe(fwd, new float3(0, 0, 1));
            float3 right = new float3(fwd.z, 0f, -fwd.x);
            foreach (var gate in EmergencyLaneSystem.Entrances) // nobody parks or pulls over in front of a hospital
                if (math.abs(math.dot(gate - pos, fwd)) < length * 0.5f + 5f && math.abs(math.dot(gate - pos, right)) < 14f && math.abs(gate.y - pos.y) < 5f) return true;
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
                if (em.HasComponent<Game.Routes.BusStop>(o))
                {
                    if (emptyStopOk && StopEmpty(em, o, nobodyWaiting: false)) continue;
                    halfLen = BusStopClear; halfWidth = 4f; // bay or kerb lane beside the stop, not the far side
                    if (stops != null)
                    {
                        if (along < length * 0.5f + halfLen && side < width * 0.5f + halfWidth && !stops.Contains(o)) stops.Add(o);
                        var stopPrefab = em.GetComponentData<PrefabRef>(o).m_Prefab;
                        if (!em.HasComponent<ObjectGeometryData>(stopPrefab)) continue;
                        var body = em.GetComponentData<ObjectGeometryData>(stopPrefab).m_Size;
                        if (math.min(body.x, body.z) < 1f) continue; // a sign post, no shelter
                        var facing = math.forward(em.GetComponentData<Transform>(o).m_Rotation);
                        float c = math.abs(math.dot(facing, fwd)), s = math.abs(math.dot(facing, right));
                        halfLen = (body.z * c + body.x * s) * 0.5f; halfWidth = (body.z * s + body.x * c) * 0.5f;
                    }
                }
                else if (!em.HasComponent<Game.Objects.Tree>(o))
                {
                    bool lot = em.HasComponent<Game.Buildings.Building>(o); // a building's lot ends where the sidewalk does
                    if (lot ? o == m_OwnLot || math.abs(d.y) > 4f : !em.HasComponent<ParkedCar>(o) && (!solids || math.abs(d.y) > 4f)) continue;
                    if (!Footprint(o, out var size)) continue;
                    // As it stands: motorcycles and cars in angled spaces are not parallel to us.
                    var facing = math.forward(em.GetComponentData<Transform>(o).m_Rotation);
                    float c = math.abs(math.dot(facing, fwd)), s = math.abs(math.dot(facing, right));
                    halfLen = (size.y * c + size.x * s) * 0.5f; halfWidth = (size.y * s + size.x * c) * 0.5f;
                }
                if (along < length * 0.5f + halfLen && side < width * 0.5f + halfWidth) return true;
            }
            return false;
        }

        /// <summary>
        /// Width and length on the ground of a parked car, tree trunk, lamp post, sign, bench, bin, shelter or building lot.
        /// False for extensions, markings, manholes and things hanging overhead.
        /// </summary>
        private bool Footprint(Entity o, out float2 size)
        {
            var em = EntityManager;
            size = new float2(1f, 1f); // tree trunk
            if (em.HasComponent<Game.Objects.Tree>(o)) return true;
            if (!em.HasComponent<PrefabRef>(o)) return false;
            var prefab = em.GetComponentData<PrefabRef>(o).m_Prefab;
            if (em.HasComponent<Game.Buildings.Building>(o))
            {
                if (!em.HasComponent<BuildingData>(prefab)) return false;
                size = (float2)em.GetComponentData<BuildingData>(prefab).m_LotSize * 8f - 1f; // half a metre of slack each side
                return true;
            }
            bool known = em.HasComponent<ObjectGeometryData>(prefab);
            var g = known ? em.GetComponentData<ObjectGeometryData>(prefab) : default;
            if (em.HasComponent<ParkedCar>(o)) { size = known ? g.m_Size.xz : new float2(2f, 4.5f); return true; }
            if (!known || em.HasComponent<Game.Buildings.Extension>(o)) return false;
            if (g.m_Bounds.max.y < 0.4f || g.m_Bounds.min.y > 2.5f) return false;
            size = ((g.m_Flags & Game.Objects.GeometryFlags.Standing) != 0 ? g.m_LegSize : g.m_Size).xz; // a lamp's pole, not its arm
            return true;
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
            Log.Info($"unit={m_Units.CallsignOf(e)} parking {(node != Entity.Null ? "at junction " : "")}{where}{behind}");
        }

        /// <summary>Moves a stopped vehicle off its lane to <paramref name="pos"/>; other cars no longer see it as obstacle.</summary>
        private void Place(Entity e, float3 pos, quaternion rot, float length)
        {
            var em = EntityManager;
            var from = Shown(e);
            m_Parked[e] = em.GetComponentData<Transform>(e);
            m_Spots[e] = (pos, length);
            if (StartManoeuvre(e, from, new Transform(pos, rot))) return; // leaves its lane when it is there
            em.SetComponentData(e, new Transform(pos, rot));
            if (!em.HasComponent<Updated>(e)) em.AddComponent<Updated>(e);
            OffLane(e);
        }

        // Parking teleports the vehicle; beyond this it visibly vanishes and reappears somewhere else.
        private const float MaxJump = 30f;
        private Entity Edge(Entity lane) => EntityManager.HasComponent<Owner>(lane) ? EntityManager.GetComponentData<Owner>(lane).m_Owner : Entity.Null;
        private bool TooFar(Entity e, float3 pos) => math.distance(EntityManager.GetComponentData<Transform>(e).m_Position.xz, pos.xz) > MaxJump;

        /// <summary>Vehicle length plus a small gap.</summary>
        private float Length(Entity e) => VehicleOps.Length(EntityManager, e, 6f) + 1.5f;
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
