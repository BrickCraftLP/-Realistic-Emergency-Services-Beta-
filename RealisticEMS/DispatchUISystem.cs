using Colossal.Entities;
using Colossal.UI.Binding;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Game.Rendering;
using Game.UI;
using Game.UI.InGame;
using Game.Vehicles;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Ambulance = Game.Vehicles.Ambulance;
using Hospital = Game.Buildings.Hospital;
using PoliceCar = Game.Vehicles.PoliceCar;
using FireEngine = Game.Vehicles.FireEngine;
using Transform = Game.Objects.Transform;

namespace RealisticEMS
{
    /// <summary>Dispatch statistics history, one int per element; lives on the city entity so it is saved with the city (layout: DispatchUISystem.Persist).</summary>
    public struct EmsHistory : IBufferElementData, Colossal.Serialization.Entities.ISerializable
    {
        public int v;
        public static implicit operator EmsHistory(int x) => new EmsHistory { v = x };
        public void Serialize<TWriter>(TWriter writer) where TWriter : Colossal.Serialization.Entities.IWriter => writer.Write(v);
        public void Deserialize<TReader>(TReader reader) where TReader : Colossal.Serialization.Entities.IReader => reader.Read(out v);
    }

    /// <summary>
    /// Feeds the "Leitstelle" popup (UI/src/mods/ems-panel.tsx). C# builds one JSON snapshot, the UI only renders it.
    /// Bindings: realisticEMS.open (bool), realisticEMS.state (snapshot), realisticEMS.roads (map geometry), triggers realisticEMS.toggle, realisticEMS.debugCall(kind, count).
    /// </summary>
    public partial class DispatchUISystem : UISystemBase
    {
        private const string Group = "realisticEMS";
        private ValueBinding<bool> m_SpotEditor, m_Debug, m_Open, m_Intro, m_News, m_NewsBug, m_TourDone;
        private ValueBinding<string> m_UiStore;
        private RawValueBinding m_State, m_RoadsBinding, m_Settings, m_BuildingsBinding, m_GroundBinding, m_Naming;
        private EntityQuery m_Ambulances, m_Hospitals, m_Roads, m_Police, m_Fire, m_Healthy, m_Buildings, m_Trees, m_Parks;
        private int m_RoadCount = -1;
        private bool m_Map3dOpen;
        private ValueBinding<string> m_Crash;
        private WaterSystem m_Water;
        private const int GroundN = 256; private const float GroundCell = 14336f / GroundN; // whole playable map, 56 m cells // buildings are only collected while the 3D map is open
        private NameSystem m_NameSystem;
        private UnitNamingSystem m_Units;
        private ResponderDispatchSystem m_Responders;
        private SimulationSystem m_Sim;
        private TimeSystem m_Time;
        private float m_GroundAt = float.MinValue;
        private string m_Ground; // last ground grid, reused for 30 s
        private uint m_PushedFrame;
        private int m_PausedPushes, m_HomePush, m_RoadSeen;
        private float m_NextPush; private const float PushSeconds = 0.5f;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_NameSystem = World.GetOrCreateSystemManaged<NameSystem>();
            m_Units = World.GetOrCreateSystemManaged<UnitNamingSystem>();
            m_Responders = World.GetOrCreateSystemManaged<ResponderDispatchSystem>();
            m_Sim = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_Time = World.GetOrCreateSystemManaged<TimeSystem>();
            m_Ambulances = GetEntityQuery(ComponentType.ReadOnly<Ambulance>(), ComponentType.ReadOnly<Owner>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Hospitals = GetEntityQuery(ComponentType.ReadOnly<Hospital>(), ComponentType.ReadOnly<PrefabRef>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Police = GetEntityQuery(ComponentType.ReadOnly<PoliceCar>(), ComponentType.ReadOnly<Owner>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Fire = GetEntityQuery(ComponentType.ReadOnly<FireEngine>(), ComponentType.ReadOnly<Owner>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            AddBinding(m_Open = new ValueBinding<bool>(Group, "open", false));
            m_Roads = GetEntityQuery(ComponentType.ReadOnly<Game.Net.Edge>(), ComponentType.ReadOnly<Game.Net.Curve>(), ComponentType.ReadOnly<Game.Net.Road>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            AddBinding(m_State = new RawValueBinding(Group, "state", Write));
            CreateCityStats();
            CreateCallLog();
            CreateFireAao();
            CreateCallCurves();
            CreatePolice(); // POL app: polState + setApp (PoliceBoard.cs)
            AddBinding(m_RoadsBinding = new RawValueBinding(Group, "roads", WriteRoads));
            AddBinding(m_Debug = new ValueBinding<bool>(Group, "debug", false));
            // 3D map (map3d.tsx): every building as a block. Only recomputed when the user presses Refresh.
            m_Buildings = GetEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<Transform>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            AddBinding(m_BuildingsBinding = new RawValueBinding(Group, "buildings", WriteBuildings));
            m_Trees = GetEntityQuery(ComponentType.ReadOnly<Game.Objects.Tree>(), ComponentType.ReadOnly<Transform>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Parks = GetEntityQuery(ComponentType.ReadOnly<Game.Buildings.Park>(), ComponentType.ReadOnly<Transform>(), ComponentType.ReadOnly<PrefabRef>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Water = World.GetOrCreateSystemManaged<WaterSystem>();
            AddBinding(m_GroundBinding = new RawValueBinding(Group, "ground", WriteGround));
            AddBinding(new TriggerBinding(Group, "refreshMap3d", () => { m_Map3dOpen = true; m_BuildingsBinding.Update(); m_GroundBinding.Update(); m_RoadsBinding.Update(); }));
            AddBinding(new TriggerBinding(Group, "closeMap3d", () => { m_Map3dOpen = false; m_BuildingsBinding.Update(); m_GroundBinding.Update(); })); // sends [] so the UI drops the data
            AddBinding(new TriggerBinding(Group, "toggle", () => { m_Debug.Update(DebugUnlocked); m_Open.Update(!m_Open.value); if (m_Open.value) PushApp(); m_RoadCount = -1; }));
            m_Healthy = GetEntityQuery(ComponentType.ReadOnly<Citizen>(), ComponentType.ReadOnly<CurrentBuilding>(), ComponentType.Exclude<HealthProblem>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            AddBinding(new TriggerBinding<string, int>(Group, "debugCall", DebugCall));
            AddBinding(new TriggerBinding<string>(Group, "debugFire", DebugFire));
            AddBinding(new TriggerBinding(Group, "debugSign", DebugSign));
            AddBinding(m_SpotEditor = new ValueBinding<bool>(Group, "spotEditor", false));
            AddBinding(new TriggerBinding(Group, "toggleSpotEditor", () => { SidewalkParkingSystem.Editor = DebugUnlocked && !SidewalkParkingSystem.Editor; m_SpotEditor.Update(SidewalkParkingSystem.Editor); }));
            AddBinding(new TriggerBinding<string>(Group, "debugAccident", DebugAccident));
            AddBinding(new TriggerBinding<string>(Group, "debugCrime", DebugCrime));
            AddBinding(new TriggerBinding<int, int>(Group, "jumpTo", JumpTo));
            AddBinding(new TriggerBinding<int, int, string>(Group, "renameEntity", RenameEntity));
            AddBinding(new TriggerBinding<int, int, string>(Group, "setStationSign", SetStationSign));
            AddBinding(new TriggerBinding<int, int>(Group, "generateStationSign", GenerateStationSign));
            // Callsigns page: one naming rule per station kind (0 police, 1 ambulance, 2 fire) with a live preview
            AddBinding(m_Naming = new RawValueBinding(Group, "naming", w =>
            {
                var units = World.GetOrCreateSystemManaged<UnitNamingSystem>();
                w.ArrayBegin(3u);
                for (int k = 0; k < 3; k++)
                {
                    w.TypeBegin("NameRule");
                    w.PropertyName("rule"); w.Write(UnitNamingSystem.RuleOf(k));
                    w.PropertyName("type"); w.Write(UnitNamingSystem.TypeName(k));
                    w.PropertyName("preview"); w.Write(units.Preview(k));
                    w.TypeEnd();
                }
                w.ArrayEnd();
            }));
            AddBinding(new TriggerBinding<int, string>(Group, "setNameRule", (k, rule) => { UnitNamingSystem.SetRule(k, rule); m_Naming.Update(); }));
            AddBinding(new TriggerBinding(Group, "refreshNaming", () => m_Naming.Update()));
            AddBinding(new TriggerBinding(Group, "renameAllStations", () => { World.GetOrCreateSystemManaged<UnitNamingSystem>().RenameAll(); PushApp(); }));
            AddBinding(m_Settings = new RawValueBinding(Group, "settings", WriteSettings));
            AddBinding(new TriggerBinding<string, int>(Group, "setSetting", SetSetting));
            // Setup screen (intro.tsx): opens on the first game load, again from the Dashboard.
            AddBinding(m_Intro = new ValueBinding<bool>(Group, "intro", false));
            AddBinding(m_UiStore = new ValueBinding<string>(Group, "uiStore", Mod.Setting.UiStore ?? "{}"));
            AddBinding(new TriggerBinding<string>(Group, "setUiStore", v => { Mod.Setting.UiStore = v; Mod.Setting.ApplyAndSave(); m_UiStore.Update(v); }));
            AddBinding(m_TourDone = new ValueBinding<bool>(Group, "tourDone", Mod.Setting.TourDone));
            AddBinding(new TriggerBinding<bool>(Group, "setTourDone", v => { Mod.Setting.TourDone = v; Mod.Setting.ApplyAndSave(); m_TourDone.Update(v); }));
            AddBinding(new TriggerBinding(Group, "openIntro", () => { m_Settings.Update(); m_Intro.Update(true); }));
            AddBinding(new TriggerBinding(Group, "closeIntro", () =>
            {
                m_Intro.Update(false);
                if (!Mod.Setting.IntroSeen) { Mod.Setting.IntroSeen = true; Mod.Setting.ApplyAndSave(); }
                if (NewsDue) m_News.Update(true); // news.tsx follows the setup screen
            }));
            // "What's new" screen (news.tsx): once per version, after the setup screen or straight on game load.
            AddBinding(m_News = new ValueBinding<bool>(Group, "news", false));
            AddBinding(m_NewsBug = new ValueBinding<bool>(Group, "newsBug", false)); // true: open straight on the bug report page
            AddBinding(new TriggerBinding(Group, "openNews", () => { m_NewsBug.Update(false); m_News.Update(true); }));
            AddBinding(new TriggerBinding(Group, "openBugReport", OpenBugReport));
            OpenBugReportHook = OpenBugReport;
            // Crash notification (crash.tsx): name of the module that just failed, "" = hidden. Set from Guard, so it
            // still shows when this system itself is the one failing.
            AddBinding(m_Crash = new ValueBinding<string>(Group, "crash", ""));
            AddBinding(new TriggerBinding(Group, "dismissCrash", () => m_Crash.Update("")));
            Guard.Critical += OnCritical;
            AddBinding(new TriggerBinding(Group, "debugCrash", () => { if (DebugUnlocked) m_Crash.Update("HospitalSelection"); })); // Debug page: preview only, nothing fails
            AddBinding(new TriggerBinding(Group, "closeNews", () =>
            {
                m_News.Update(false);
                m_NewsBug.Update(false);
                if (NewsDue) { Mod.Setting.LastSeenVersion = Mod.Version; Mod.Setting.ApplyAndSave(); }
            }));
            // Fixed URLs only: the UI cannot ask for an arbitrary address.
            AddBinding(new TriggerBinding(Group, "openIssues", () => UnityEngine.Application.OpenURL("https://github.com/BrickCraftLP/Realistic-EMS-CS2/issues")));
            AddBinding(new TriggerBinding(Group, "openReleases", () => UnityEngine.Application.OpenURL("https://github.com/BrickCraftLP/Realistic-EMS-CS2/releases")));
            AddBinding(new TriggerBinding(Group, "openArthaix", () => UnityEngine.Application.OpenURL("https://mods.paradoxplaza.com/authors/arthaix/cities_skylines_2")));
            AddBinding(new TriggerBinding(Group, "openBugDiscord", () => UnityEngine.Application.OpenURL("https://discord.gg/w4QpAV9GT4")));
            AddBinding(new TriggerBinding(Group, "openCaddy", () => UnityEngine.Application.OpenURL("https://mods.paradoxplaza.com/mods/171515/Windows"))); // recommended asset, What's new
            AddBinding(new TriggerBinding(Group, "openDiscord",() => UnityEngine.Application.OpenURL("https://discord.gg/w4QpAV9GT4")));
            VehicleStateSection.Install(World);
        }

        private void OnCritical(string module) => m_Crash.Update(module);

        protected override void OnDestroy()
        {
            Guard.Critical -= OnCritical; OpenBugReportHook = null; // static: would keep this system alive
            base.OnDestroy();
        }

        /// <summary>Opens the bug report page (news.tsx); set while the UI system exists, used by Setting.ReportBugs.</summary>
        internal static System.Action OpenBugReportHook;
        private void OpenBugReport() { m_NewsBug.Update(true); m_News.Update(true); }

        protected override void OnGameLoadingComplete(Colossal.Serialization.Entities.Purpose purpose, Game.GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            if (mode != Game.GameMode.Game) return;
            if (!Mod.Setting.IntroSeen) { m_Settings.Update(); m_Intro.Update(true); }
            else if (NewsDue) m_News.Update(true);
        }

        /// <summary>Calls tab: select the vehicle and let the orbit camera follow it.</summary>
        private void JumpTo(int index, int version)
        {
            var e = new Entity { Index = index, Version = version };
            if (!EntityManager.Exists(e)) return;
            World.GetExistingSystemManaged<SelectedInfoUISystem>()?.SetSelection(e);
            var cam = World.GetExistingSystemManaged<CameraUpdateSystem>();
            if (cam?.orbitCameraController == null) return;
            cam.orbitCameraController.followedEntity = e;
            cam.orbitCameraController.TryMatchPosition(cam.activeCameraController);
            cam.activeCameraController = cam.orbitCameraController;
        }

        /// <summary>Operations page: a vehicle gets its own saved call sign (UnitCallsign, empty = automatic again); a building its custom name.</summary>
        private void RenameEntity(int index, int version, string name)
        {
            var e = new Entity { Index = index, Version = version };
            if (!EntityManager.Exists(e)) return;
            name = (name ?? "").Trim();
            if (name.Length > 28) name = name.Substring(0, 28);
            if (EntityManager.HasComponent<Game.Vehicles.Vehicle>(e))
            {
                if (name.Length == 0) { if (EntityManager.HasComponent<UnitCallsign>(e)) EntityManager.RemoveComponent<UnitCallsign>(e); }
                else EntityManager.AddComponentData(e, new UnitCallsign { m_Name = name.Length > 14 ? name.Substring(0, 14) : name });
                UnitNamingSystem.RenameUnit(e);
            }
            else if (name.Length > 0) World.GetOrCreateSystemManaged<NameSystem>().SetCustomName(e, name);
            PushApp();
        }

        /// <summary>Operations page: station call sign (same rules as the building panel's StationCallsignSection).</summary>
        private void SetStationSign(int index, int version, string sign)
        {
            var e = new Entity { Index = index, Version = version };
            if (!EntityManager.Exists(e) || !StationCallsignSection.IsStation(EntityManager, e)) return;
            if (string.IsNullOrWhiteSpace(sign)) { if (EntityManager.HasComponent<StationCallsign>(e)) EntityManager.RemoveComponent<StationCallsign>(e); }
            else if (StationCallsign.TryParse(sign, out var parsed) && !World.GetOrCreateSystemManaged<UnitNamingSystem>().Taken(sign, e)) EntityManager.AddComponentData(e, parsed);
            else return;
            UnitNamingSystem.RenameStation(e);
            PushApp();
        }

        /// <summary>Operations page: generated call sign for one station.</summary>
        private void GenerateStationSign(int index, int version)
        {
            var e = new Entity { Index = index, Version = version };
            if (!EntityManager.Exists(e) || !StationCallsignSection.IsStation(EntityManager, e)) return;
            World.GetOrCreateSystemManaged<UnitNamingSystem>().GenerateFor(e);
            PushApp();
        }

        /// <summary>Opens the dispatch window (FirePlanSystem shows its result there).</summary>
        public void Open() { m_Debug.Update(DebugUnlocked); m_Open.Update(true); m_State.Update(); m_RoadCount = -1; }

        private static bool NewsDue => Mod.Setting.LastSeenVersion != Mod.Version;

        /// <summary>
        /// Debug tab: makes random citizens inside a building sick or injured, the same event vanilla's health system raises.
        /// kind: "sick", "injured", "critical", "door" (locked door), a code like "09E01" or a protocol like "25" (random code of it).
        /// </summary>
        internal static bool DebugUnlocked => Mod.Setting.DebugPassword == Setting.DebugPasswordValue;

        private void DebugCall(string kind, int count)
        {
            if (!DebugUnlocked) return;
            var flags = (kind == "injured" ? HealthProblemFlags.Injured : HealthProblemFlags.Sick) | HealthProblemFlags.RequireTransport;
            // Determinant 00 is the "Aufwertung" (override) row, not a real call.
            var codes = kind.Length == 5 ? Ampds.Codes.Where(c => c.ToString().Replace("-", "") == kind).ToList()
                : kind.Length == 2 && int.TryParse(kind, out var protocol) ? Ampds.Codes.Where(c => c.Protocol == protocol && c.Determinant != 0).ToList()
                : null;
            if (codes != null && codes.Count == 0) { Log.Warn($"debug: no call code matches kind={kind}"); return; }
            using var citizens = m_Healthy.ToEntityArray(Allocator.Temp);
            var rnd = new System.Random();
            for (int i = 0; i < count && citizens.Length > 0; i++)
            {
                var target = citizens[rnd.Next(citizens.Length)];
                if (codes != null) Ampds.Forced[target] = codes[rnd.Next(codes.Count)];
                if (kind == "door") ResponderDispatchSystem.ForceLocked.Add(target);
                if (kind == "critical") // low health -> Classify picks Delta/Echo codes
                {
                    var c = EntityManager.GetComponentData<Citizen>(target);
                    c.m_Health = 5;
                    EntityManager.SetComponentData(target, c);
                }
                var e = EntityManager.CreateEntity(ComponentType.ReadWrite<Game.Common.Event>(), ComponentType.ReadWrite<Game.Events.AddHealthProblem>());
                EntityManager.SetComponentData(e, new Game.Events.AddHealthProblem { m_Event = Entity.Null, m_Target = target, m_Flags = flags });
            }
            Log.Info($"debug: raised calls count={count} kind={kind} candidates={citizens.Length}");
        }

        /// <summary>
        /// Debug tab, fires: "selected" ignites the selected building, a FireAlarmSystem.Level name ignites a random
        /// building of that level and jumps there, "alarm" escalates all scenes, "out" lets all fires die down.
        /// </summary>
        private void DebugFire(string kind)
        {
            if (!DebugUnlocked) return;
            var alarms = World.GetOrCreateSystemManaged<FireAlarmSystem>();
            if (kind == "alarm") { foreach (var b in FireAlarmSystem.Scenes.Keys) FireAlarmSystem.ForceEscalate.Add(b); return; }
            if (kind == "out")
            {
                foreach (var b in FireAlarmSystem.Scenes.Keys)
                {
                    if (!EntityManager.TryGetComponent<Game.Events.OnFire>(b, out var f)) continue;
                    f.m_Intensity = 0f; // vanilla FireSimulationSystem puts it out
                    EntityManager.SetComponentData(b, f);
                }
                return;
            }
            if (kind == "selected")
            {
                var sel = World.GetExistingSystemManaged<SelectedInfoUISystem>()?.selectedEntity ?? Entity.Null;
                if (!alarms.Ignite(sel)) Log.Warn($"fire_debug: selection {sel.Index} is not an intact building");
                return;
            }
            if (!System.Enum.TryParse<FireAlarmSystem.Level>(kind, out var level)) { Log.Warn($"fire_debug: unknown kind={kind}"); return; }
            using var q = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Game.Events.OnFire>(), ComponentType.Exclude<Game.Common.Destroyed>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>(),
                ComponentType.Exclude<Game.Objects.Attached>());
            using var all = q.ToEntityArray(Allocator.Temp);
            var rnd = new System.Random();
            for (int tries = 0; tries < 2000 && all.Length > 0; tries++)
            {
                var b = all[rnd.Next(all.Length)];
                if (EntityManager.HasComponent<Owner>(b) || alarms.Classify(b) != level) continue; // sub-buildings belong to their main building
                if (alarms.Ignite(b)) JumpTo(b.Index, b.Version);
                return;
            }
            Log.Warn($"fire_debug: no building of level={level}");
        }

        /// <summary>
        /// Debug tab, accidents: "selected" starts a vanilla traffic accident on the selected road segment (or the one the
        /// selected vehicle drives on), "highway" on a random highway segment with cars on it, and jumps there. Same
        /// event vanilla RoadSafetySystem creates: a TrafficAccident event targeting the road; vanilla picks the car.
        /// </summary>
        private void DebugAccident(string kind)
        {
            if (!DebugUnlocked) return;
            if (kind == "clear") { HighwayCrashSystem.ClearAll = true; return; }
            // "highway:Pileup" / "selected:Truck": crash class for the next highway crash ("Random" = by weight).
            var parts = kind.Split(':');
            kind = parts[0];
            HighwayCrashSystem.NextKind = parts.Length > 1 && System.Enum.TryParse<HighwayCrashSystem.Kind>(parts[1], out var k) ? k : (HighwayCrashSystem.Kind?)null;
            var em = EntityManager;
            Entity edge = Entity.Null;
            if (kind == "selected")
            {
                var sel = World.GetExistingSystemManaged<SelectedInfoUISystem>()?.selectedEntity ?? Entity.Null;
                if (em.HasComponent<Game.Net.Edge>(sel)) edge = sel;
                else if (em.TryGetComponent<CarCurrentLane>(sel, out var cl) && em.TryGetComponent<Owner>(cl.m_Lane, out var o) && em.HasComponent<Game.Net.Edge>(o.m_Owner)) edge = o.m_Owner;
                if (edge == Entity.Null || !HasCars(edge)) { Log.Warn($"accident_debug: selection {sel.Index} is no road segment with cars on it"); return; }
            }
            else
            {
                using var q = em.CreateEntityQuery(ComponentType.ReadOnly<Game.Net.Edge>(), ComponentType.ReadOnly<Game.Net.Road>(), ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
                using var all = q.ToEntityArray(Allocator.Temp);
                var rnd = new System.Random();
                for (int tries = 0; tries < 5000 && all.Length > 0 && edge == Entity.Null; tries++)
                {
                    var e = all[rnd.Next(all.Length)];
                    if (em.TryGetComponent<RoadData>(em.GetComponentData<PrefabRef>(e).m_Prefab, out var rd) && (rd.m_Flags & Game.Prefabs.RoadFlags.UseHighwayRules) != 0 && HasCars(e)) edge = e;
                }
                if (edge == Entity.Null) { Log.Warn("accident_debug: no highway segment with cars"); return; }
            }
            var ev = StartAccident(em, edge);
            if (ev == Entity.Null) { Log.Warn("accident_debug: no road accident event prefab"); return; }
            Log.Info($"accident_debug kind={kind} edge={edge.Index} event={ev.Index}");
            JumpTo(edge.Index, edge.Version);
        }

        /// <summary>
        /// Debug tab, crime: starts a vanilla crime event on a citizen, the same event CrimeCheckSystem raises. The citizen plans it, walks
        /// to a crime scene, police are dispatched, arrest, prison van (PoliceDispatchSystem). "random" picks any citizen inside a
        /// building, "selected" the selected citizen (or a random one inside the selected building); both jump to the criminal.
        /// </summary>
        private void DebugCrime(string kind)
        {
            if (!DebugUnlocked) return;
            var em = EntityManager;
            bool instant = kind.EndsWith(":now"); // skip the walk: the crime happens in the building the citizen stands in
            if (instant) kind = kind.Substring(0, kind.Length - 4);
            Entity target = Entity.Null;
            if (kind == "selected")
            {
                var sel = World.GetExistingSystemManaged<SelectedInfoUISystem>()?.selectedEntity ?? Entity.Null;
                if (em.TryGetComponent<Game.Creatures.Resident>(sel, out var r)) sel = r.m_Citizen;
                if (em.HasComponent<Citizen>(sel)) target = sel;
                else if (em.HasComponent<Game.Buildings.Building>(sel))
                {
                    using var inside = m_Healthy.ToEntityArray(Allocator.Temp);
                    foreach (var c in inside) if (em.GetComponentData<CurrentBuilding>(c).m_CurrentBuilding == sel) { target = c; break; }
                }
                if (target == Entity.Null) { Log.Warn($"crime_debug: selection {sel.Index} is no citizen or building with citizens"); return; }
            }
            else
            {
                using var all = m_Healthy.ToEntityArray(Allocator.Temp);
                if (all.Length == 0) { Log.Warn("crime_debug: no citizen"); return; }
                target = all[new System.Random().Next(all.Length)];
            }
            var ev = StartCrime(em, target, instant);
            if (ev == Entity.Null) return;
            Log.Info($"crime_debug: criminal={target.Index} event={ev.Index} instant={instant}");
            JumpTo(target.Index, target.Version);
        }

        /// <summary>Vanilla crime event on this citizen (what CrimeCheckSystem raises). instant: no planning or walk, the crime opens in the
        /// building the citizen stands in. Also used by ManhuntSystem to catch an escaped criminal.</summary>
        internal static Entity StartCrime(EntityManager em, Entity target, bool instant)
        {
            var prefab = Entity.Null;
            using (var pq = em.CreateEntityQuery(ComponentType.ReadOnly<EventData>(), ComponentType.ReadOnly<CrimeData>(), ComponentType.Exclude<Locked>()))
            using (var prefabs = pq.ToEntityArray(Allocator.Temp))
                foreach (var p in prefabs)
                    if (em.GetComponentData<CrimeData>(p).m_RandomTargetType == EventTargetType.Citizen) { prefab = p; break; }
            if (prefab == Entity.Null) { Log.Warn("crime: no crime event prefab"); return Entity.Null; }
            using var created = new NativeArray<Entity>(1, Allocator.Temp); // array overload, see NefDispatchSystem.Spawn
            em.CreateEntity(em.GetComponentData<EventData>(prefab).m_Archetype, created);
            var ev = created[0];
            em.SetComponentData(ev, new PrefabRef(prefab));
            em.GetBuffer<Game.Events.TargetElement>(ev).Add(new Game.Events.TargetElement(target));
            if (instant) m_Instant.Add((target, ev, 0));
            return ev;
        }

        private static readonly List<(Entity citizen, Entity ev, int tries)> m_Instant = new List<(Entity, Entity, int)>();

        /// <summary>Once vanilla made the citizen a criminal of our event (Planning), skip planning and the walk: a plain Robber who
        /// is "at the crime" in the current building, so CriminalSystem opens the crime scene right there.</summary>
        private void ApplyInstantCrime()
        {
            if (m_Instant.Count == 0) return;
            var em = EntityManager;
            for (int i = m_Instant.Count - 1; i >= 0; i--)
            {
                var (c, ev, tries) = m_Instant[i];
                if (!em.Exists(c) || !em.Exists(ev) || tries > 600) { m_Instant.RemoveAt(i); continue; }
                if (!em.TryGetComponent(c, out Criminal cr) || cr.m_Event != ev) { m_Instant[i] = (c, ev, tries + 1); continue; }
                cr.m_Flags &= ~(CriminalFlags.Planning | CriminalFlags.Preparing);
                cr.m_Flags |= CriminalFlags.Robber;
                em.SetComponentData(c, cr);
                var trips = em.GetBuffer<TripNeeded>(c);
                for (int t = trips.Length - 1; t >= 0; t--) if (trips[t].m_Purpose == Purpose.Crime) trips.RemoveAt(t);
                var tp = new TravelPurpose { m_Purpose = Purpose.Crime };
                if (em.HasComponent<TravelPurpose>(c)) em.SetComponentData(c, tp); else em.AddComponentData(c, tp);
                m_Instant.RemoveAt(i);
            }
        }

        /// <summary>Starts a vanilla traffic accident on this road segment (the event RoadSafetySystem creates; vanilla picks the car).
        /// Also used by CallVolumeSystem for extra rush-hour crashes. Entity.Null if the game has no road accident prefab.</summary>
        internal static Entity StartAccident(EntityManager em, Entity edge)
        {
            var prefab = Entity.Null;
            using (var pq = em.CreateEntityQuery(ComponentType.ReadOnly<EventData>(), ComponentType.ReadOnly<TrafficAccidentData>(), ComponentType.Exclude<Locked>()))
            using (var prefabs = pq.ToEntityArray(Allocator.Temp))
                foreach (var p in prefabs)
                    if (em.GetComponentData<TrafficAccidentData>(p).m_RandomSiteType == Game.Prefabs.EventTargetType.Road) { prefab = p; break; }
            if (prefab == Entity.Null) return Entity.Null;
            using var created = new NativeArray<Entity>(1, Allocator.Temp); // array overload, see NefDispatchSystem.Spawn
            em.CreateEntity(em.GetComponentData<EventData>(prefab).m_Archetype, created);
            var ev = created[0];
            em.SetComponentData(ev, new PrefabRef(prefab));
            em.GetBuffer<Game.Events.TargetElement>(ev).Add(new Game.Events.TargetElement(edge));
            return ev;
        }

        /// <summary>A car drives on one of the segment's lanes (vanilla needs one to crash).</summary>
        private bool HasCars(Entity edge) => HasCars(EntityManager, edge);
        internal static bool HasCars(EntityManager em, Entity edge)
        {
            if (!em.TryGetBuffer<Game.Net.SubLane>(edge, true, out var lanes)) return false;
            foreach (var l in lanes)
                if (em.HasComponent<Game.Net.CarLane>(l.m_SubLane) && em.TryGetBuffer<Game.Net.LaneObject>(l.m_SubLane, true, out var objs) && objs.Length > 0) return true;
            return false;
        }

        // Debug tab, arrow board: selected road maintenance truck -> signal animation step (0 off, 1, 2, 3 = both flags).
        private Entity m_SignCar;
        private int m_SignStep;
        private static readonly CarFlags SignalMask = CarFlags.SignalAnimation1 | CarFlags.SignalAnimation2;

        /// <summary>Cycles the selected road maintenance truck's arrow board: off, SignalAnimation1, 2, both. Vanilla
        /// clears the flags when the truck is not working, so OnUpdate reapplies them every frame.</summary>
        private void DebugSign()
        {
            if (!DebugUnlocked) return;
            var sel = World.GetExistingSystemManaged<SelectedInfoUISystem>()?.selectedEntity ?? Entity.Null;
            if (sel == Entity.Null || !EntityManager.HasComponent<Game.Vehicles.MaintenanceVehicle>(sel) || !EntityManager.HasComponent<Car>(sel))
            { Log.Warn($"sign_debug: selection {sel.Index} is not a maintenance truck"); return; }
            m_SignStep = sel == m_SignCar ? (m_SignStep + 1) % 4 : 1;
            m_SignCar = sel;
            ApplySign();
            Log.Info($"sign_debug car={sel.Index} step={m_SignStep}");
        }

        private void ApplySign()
        {
            if (m_SignCar == Entity.Null) return;
            if (!EntityManager.TryGetComponent<Car>(m_SignCar, out var c)) { m_SignCar = Entity.Null; return; }
            var want = (c.m_Flags & ~SignalMask) | (m_SignStep == 0 ? 0 : CarFlags.Working)
                | ((m_SignStep & 1) != 0 ? CarFlags.SignalAnimation1 : 0) | ((m_SignStep & 2) != 0 ? CarFlags.SignalAnimation2 : 0);
            if (want == c.m_Flags) return;
            c.m_Flags = want;
            EntityManager.SetComponentData(m_SignCar, c);
            if (!EntityManager.HasComponent<EffectsUpdated>(m_SignCar)) EntityManager.AddComponent<EffectsUpdated>(m_SignCar);
            if (m_SignStep == 0) m_SignCar = Entity.Null;
        }

        /// <summary>Settings page: every writable bool/int/enum of Setting, with slider bounds. Labels come from the locale IDs.
        /// Enums are sent as their index (max = last index); the settings tab skips them, the setup screen reads them.</summary>
        private static IEnumerable<System.Reflection.PropertyInfo> EditableSettings() => typeof(Setting).GetProperties()
            .Where(p => p.CanRead && p.CanWrite && p.DeclaringType == typeof(Setting) && (p.PropertyType == typeof(bool) || p.PropertyType == typeof(int) || p.PropertyType.IsEnum));

        private void WriteSettings(IJsonWriter w)
        {
            var s = Mod.Setting;
            var props = EditableSettings().ToList();
            w.ArrayBegin((uint)props.Count);
            foreach (var p in props)
            {
                var slider = (Game.Settings.SettingsUISliderAttribute)System.Attribute.GetCustomAttribute(p, typeof(Game.Settings.SettingsUISliderAttribute));
                w.TypeBegin("Setting");
                w.PropertyName("name"); w.Write(p.Name);
                w.PropertyName("label"); w.Write(s.GetOptionLabelLocaleID(p.Name));
                w.PropertyName("desc"); w.Write(s.GetOptionDescLocaleID(p.Name));
                w.PropertyName("bool"); w.Write(p.PropertyType == typeof(bool));
                w.PropertyName("value"); w.Write(System.Convert.ToInt32(p.GetValue(s)));
                w.PropertyName("min"); w.Write(slider != null ? (int)slider.min : 0);
                w.PropertyName("max"); w.Write(slider != null ? (int)slider.max : p.PropertyType.IsEnum ? System.Enum.GetValues(p.PropertyType).Length - 1 : 1);
                w.PropertyName("step"); w.Write(slider != null ? (int)slider.step : 1);
                w.TypeEnd();
            }
            w.ArrayEnd();
        }

        private void SetSetting(string name, int value)
        {
            var en = typeof(Setting).GetProperty(name);
            if (en != null && en.CanWrite && en.PropertyType.IsEnum) // enums (CallMix, CallVolume) are not in EditableSettings; the intro sends their index
            {
                en.SetValue(Mod.Setting, System.Enum.ToObject(en.PropertyType, math.clamp(value, 0, System.Enum.GetValues(en.PropertyType).Length - 1)));
                Mod.Setting.ApplyAndSave();
                m_Settings.Update();
                return;
            }
            var p =EditableSettings().FirstOrDefault(x => x.Name == name);
            if (p == null) { Log.Warn($"Settings: unknown option {name}"); return; }
            var slider = (Game.Settings.SettingsUISliderAttribute)System.Attribute.GetCustomAttribute(p, typeof(Game.Settings.SettingsUISliderAttribute));
            if (slider != null) value = math.clamp(value, (int)slider.min, (int)slider.max);
            p.SetValue(Mod.Setting, p.PropertyType == typeof(bool) ? (object)(value != 0) : value);
            Mod.Setting.ApplyAndSave();
            m_Settings.Update();
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            base.OnUpdate();
            ApplySign();
            ApplyInstantCrime();
            uint now = m_Sim.frameIndex;
            if (now - m_LastTrack >= TrackFrames) { m_LastTrack = now; Track(now); PolTrack(now); FireTrack(now); }
            if (now - m_LastSample >= SampleFrames) { m_LastSample = now; Sample(); PolSample(); FireSample(); Persist(); }
            m_Debug.Update(DebugUnlocked); // live: unlocks without reopening the window
            if (!m_Open.value || UnityEngine.Time.unscaledTime < m_NextPush) return;
            m_NextPush = UnityEngine.Time.unscaledTime + PushSeconds; // wall clock, not frames: a fast PC would otherwise re-render the whole panel more often
            m_CityStats.Update();
            // Paused: nothing moves, so only every 4th push (building or bulldozing a station while paused still shows up).
            if (now != m_PushedFrame || ++m_PausedPushes >= 4) { m_PushedFrame = now; m_PausedPushes = 0; PushApp(false); }
            // ponytail: road count as change signal; a moved road with same count is missed until the panel is reopened.
            int roads = m_Roads.CalculateEntityCount();
            if (roads != m_RoadCount && (m_RoadCount < 0 || roads == m_RoadSeen)) { m_RoadCount = roads; m_RoadsBinding.Update(); } // not while the count still changes (player building)
            m_RoadSeen = roads;
        }

        /// <summary>Flat int array, 10 per road edge: bezier a, b, c, d as x, z (meters), width (m), 1 = highway. Drawn by KarteTab / Map3D.</summary>
        private void WriteRoads(IJsonWriter w)
        {
            using var curves = m_Roads.ToComponentDataArray<Game.Net.Curve>(Allocator.Temp);
            using var prefabs = m_Roads.ToComponentDataArray<PrefabRef>(Allocator.Temp);
            var em = EntityManager;
            var known = new Dictionary<Entity, (int width, int highway)>();
            w.ArrayBegin((uint)curves.Length * 10);
            for (int i = 0; i < curves.Length; i++)
            {
                var b = curves[i].m_Bezier;
                var prefab = prefabs[i].m_Prefab;
                if (!known.TryGetValue(prefab, out var road))
                    known[prefab] = road = (em.TryGetComponent<NetGeometryData>(prefab, out var ng) ? (int)ng.m_DefaultWidth : 8,
                        em.TryGetComponent<RoadData>(prefab, out var rd) && (rd.m_Flags & Game.Prefabs.RoadFlags.UseHighwayRules) != 0 ? 1 : 0);
                w.Write((int)b.a.x); w.Write((int)b.a.z); w.Write((int)b.b.x); w.Write((int)b.b.z);
                w.Write((int)b.c.x); w.Write((int)b.c.z); w.Write((int)b.d.x); w.Write((int)b.d.z);
                w.Write(road.width); w.Write(road.highway);
            }
            w.ArrayEnd();
        }

        // 7 ints per building: x, z, halfWidth, halfDepth, height, yaw in centidegrees, kind (0 = generic, 1 = hospital, 2 = EMS depot).
        private void WriteBuildings(IJsonWriter w)
        {
            if (!m_Map3dOpen) { w.ArrayBegin(0u); w.ArrayEnd(); return; }
            using var ents = m_Buildings.ToEntityArray(Allocator.Temp);
            var em = EntityManager;
            var list = new List<int>(ents.Length * 7);
            foreach (var e in ents)
            {
                var prefab = em.GetComponentData<PrefabRef>(e).m_Prefab;
                if (!em.HasComponent<ObjectGeometryData>(prefab)) continue;
                var size = em.GetComponentData<ObjectGeometryData>(prefab).m_Size;
                var t = em.GetComponentData<Transform>(e);
                var f = math.mul(t.m_Rotation, new float3(0, 0, 1));
                int kind = !em.HasComponent<Hospital>(e) ? 0 : em.HasBuffer<Patient>(e) ? 1 : 2; // depot = hospital without beds, as DepotOnlyDispatchSystem; // ponytail: no zone colours yet, add a kind when wanted
                list.Add((int)t.m_Position.x); list.Add((int)t.m_Position.z);
                list.Add(math.max(1, (int)(size.x / 2))); list.Add(math.max(1, (int)(size.z / 2)));
                list.Add(math.max(3, (int)size.y)); // flat props still get a visible block
                list.Add((int)(math.degrees(math.atan2(f.x, f.z)) * 100)); list.Add(kind);
            }
            w.ArrayBegin((uint)list.Count);
            foreach (var v in list) w.Write(v);
            w.ArrayEnd();
        }

        // Ground grid for the 3D map: one char per cell, row-major from (-7168, -7168): '0' land, '1' water, '2' green (forest / park).
        private void WriteGround(IJsonWriter w)
        {
            if (!m_Map3dOpen) { w.Write(""); return; }
            if (m_Ground != null && UnityEngine.Time.unscaledTime - m_GroundAt < 30f) { w.Write(m_Ground); return; }
            var cells = new char[GroundN * GroundN];
            for (int i = 0; i < cells.Length; i++) cells[i] = '0';
            int Cell(float x, float z) { int cx = (int)((x + 7168f) / GroundCell), cz = (int)((z + 7168f) / GroundCell); return cx < 0 || cz < 0 || cx >= GroundN || cz >= GroundN ? -1 : cz * GroundN + cx; }
            // Greenery: cells with a few trees become forest, park lots are filled.
            var trees = new byte[cells.Length];
            using (var tt = m_Trees.ToComponentDataArray<Transform>(Allocator.Temp))
                foreach (var t in tt) { int c = Cell(t.m_Position.x, t.m_Position.z); if (c >= 0 && trees[c] < 255 && ++trees[c] == 4) cells[c] = '2'; }
            using (var parks = m_Parks.ToEntityArray(Allocator.Temp))
                foreach (var e in parks)
                {
                    var p = EntityManager.GetComponentData<Transform>(e).m_Position;
                    var pf = EntityManager.GetComponentData<PrefabRef>(e).m_Prefab;
                    float r = EntityManager.HasComponent<ObjectGeometryData>(pf) ? math.cmax(EntityManager.GetComponentData<ObjectGeometryData>(pf).m_Size.xz) / 2 : GroundCell / 2;
                    for (float x = p.x - r; x <= p.x + r; x += GroundCell / 2)
                        for (float z = p.z - r; z <= p.z + r; z += GroundCell / 2) { int c = Cell(x, z); if (c >= 0) cells[c] = '2'; }
                }
            // Water wins over green. ponytail: point sample per cell centre, finer grid if shorelines look too blocky.
            var water = m_Water.GetSurfaceData(out var deps);
            deps.Complete();
            for (int cz = 0; cz < GroundN; cz++)
                for (int cx = 0; cx < GroundN; cx++)
                {
                    var pos = new float3(-7168f + (cx + 0.5f) * GroundCell, 0, -7168f + (cz + 0.5f) * GroundCell);
                    if (WaterUtils.SampleDepth(ref water, pos) > 0.5f) cells[cz * GroundN + cx] = '1';
                }
            m_GroundAt = UnityEngine.Time.unscaledTime;
            w.Write(m_Ground = new string(cells));
        }

        private void Pos(IJsonWriter w, Entity e)
        {
            var p = EntityManager.HasComponent<Transform>(e) ? EntityManager.GetComponentData<Transform>(e).m_Position : default;
            Prop(w, "x", (int)p.x); Prop(w, "z", (int)p.z);
        }

        private string Name(Entity e) => e == Entity.Null || !EntityManager.Exists(e) ? "-" : m_NameSystem.GetRenderedLabelName(e);

        // AtTarget alone is not enough: the on-scene hold clears it, so also ask OnSceneCareSystem.OnScene.
        internal static string Status(EntityManager em, Entity e, Ambulance a, bool parked)
        {
            if (parked) return (a.m_State & AmbulanceFlags.Disabled) != 0 ? "ausser Dienst" : "frei";
            if (StationFleetSystem.Alerted(em, e)) return "alarmiert"; // volunteer station: crew not there yet
            if ((a.m_State & AmbulanceFlags.Transporting) != 0) return "Transport";
            if (ResponderDispatchSystem.HeldAt.ContainsKey(e)) return "am Einsatzort"; // fire standby: vanilla marked it returning before the hold
            if ((a.m_State & AmbulanceFlags.Dispatched) != 0) return (a.m_State & AmbulanceFlags.AtTarget) != 0 || OnSceneCareSystem.OnScene(em, e) ? "am Einsatzort" : "Anfahrt";
            if ((a.m_State & AmbulanceFlags.Returning) != 0) return "Rückfahrt";
            return "unterwegs";
        }

        /// <summary>Same status words as Status() where they mean the same, plus "Streife" for patrol.</summary>
        internal static string PoliceStatus(EntityManager em, Entity e, PoliceCar p, bool parked)
        {
            if (em.HasComponent<PoliceInjured>(e)) return "verletzt"; // crew hurt: out for a shift (PoliceDispatchSystem)
            if (parked) return (p.m_State & PoliceCarFlags.Disabled) != 0 ? "ausser Dienst" : "frei";
            if (ResponderDispatchSystem.HeldAt.ContainsKey(e)) return "am Einsatzort"; // vanilla already marked it returning before the hold
            if ((p.m_State & PoliceCarFlags.Returning) != 0) return "Rückfahrt";
            if (p.m_PurposeMask == 0) return ResponderDispatchSystem.HeldAt.ContainsKey(e) ? "am Einsatzort" : "Anfahrt"; // ResponderDispatchSystem car (no vanilla purpose)
            if ((p.m_State & PoliceCarFlags.AccidentTarget) != 0) return (p.m_State & PoliceCarFlags.AtTarget) != 0 ? "am Einsatzort" : "Anfahrt";
            return "Streife";
        }

        private (List<(Entity e, Ambulance a, Entity owner, string status, bool nef)> rows, List<(Entity e, int used, int beds, bool accepts)> hospitals, List<Entity> depots) Collect()
        {
            var em = EntityManager;
            using var amb = m_Ambulances.ToEntityArray(Allocator.Temp);
            using var hosp = m_Hospitals.ToEntityArray(Allocator.Temp);

            var rows = new List<(Entity e, Ambulance a, Entity owner, string status, bool nef)>();
            foreach (var e in amb)
            {
                var a = em.GetComponentData<Ambulance>(e);
                rows.Add((e, a, em.GetComponentData<Owner>(e).m_Owner, Status(em, e, a, em.HasComponent<ParkedCar>(e)), NefDispatchSystem.IsNef(em, e)));
            }
            var hospitals = new List<(Entity e, int used, int beds, bool accepts)>();
            var depots = new List<Entity>();
            foreach (var h in hosp)
            {
                int beds = StationFleetSystem.BedSlots(em, h); // incl. upgrades (extra wings): the base prefab alone showed small clinics at 2000%
                if (!em.HasBuffer<Patient>(h)) { if (em.HasBuffer<OwnedVehicle>(h)) depots.Add(h); continue; }
                hospitals.Add((h, em.GetBuffer<Patient>(h, true).Length, beds, HospitalSelectionSystem.CanAcceptPatients(em.GetComponentData<Hospital>(h))));
            }
            return (rows, hospitals, depots);
        }

        private static bool OnCall(string status) => status == "alarmiert" || status == "Anfahrt" || status == "am Einsatzort" || status == "Transport";

        /// <summary>Can take a new call: parked, on patrol, or returning when AvailableOnlyAtDepot is off.</summary>
        private static bool Available(string status) => status == "frei" || status == "Streife" || (status == "Rückfahrt" && !Mod.Setting.AvailableOnlyAtDepot);

        /// <summary>Call id (patient index, 0 = none) plus entity id for jumpTo, as on ems.Vehicle.</summary>
        private void WriteCallLink(IJsonWriter w, Entity car)
        {
            var patient = m_Responders.PatientOf(car);
            Prop(w, "call", patient.Index);
            var info = CallInfo(patient); Prop(w, "callNo", info.no); Prop(w, "address", info.addr);
            ResponderDispatchSystem.CodeByPatient.TryGetValue(patient, out var code);
            Prop(w, "code", code?.ToString() ?? ""); Prop(w, "level", code != null ? code.Level.ToString()[0].ToString() : ""); Prop(w, "reason", code?.Reason ?? "");
            Prop(w, "id", car.Index); Prop(w, "ver", car.Version);
        }

        private string FireStatus(Entity e)
        {
            var f = EntityManager.GetComponentData<FireEngine>(e);
            if (EntityManager.HasComponent<ParkedCar>(e)) return (f.m_State & FireEngineFlags.Disabled) != 0 ? "ausser Dienst" : "frei";
            if (StationFleetSystem.Alerted(EntityManager, e)) return "alarmiert"; // volunteer station: crew not there yet
            if (ResponderDispatchSystem.HeldAt.ContainsKey(e)) return "am Einsatzort";
            if ((f.m_State & FireEngineFlags.Returning) != 0) return "Rückfahrt";
            return (f.m_State & FireEngineFlags.Extinguishing) != 0 ? "am Einsatzort" : "Anfahrt";
        }

        private void WriteStation(IJsonWriter w, Entity building, string kind, List<string> statuses)
        {
            w.TypeBegin("ems.Station");
            Prop(w, "name", Name(building)); Prop(w, "kind", kind); Prop(w, "total", statuses.Count);
            Prop(w, "free", statuses.Count(Available)); Prop(w, "onCall", statuses.Count(OnCall)); Pos(w, building);
            Prop(w, "id", building.Index); Prop(w, "ver", building.Version); Prop(w, "sign", StationCallsignSection.Of(EntityManager, building) ?? "");
            w.TypeEnd();
        }

        private void Write(IJsonWriter w)
        {
            var em = EntityManager;
            var (rows, hospitals, depots) = Collect();
            var rtws = rows.Where(r => !r.nef).ToList(); // overview counts ambulances only
            var perOwner = new Dictionary<Entity, int>();
            foreach (var r in rows) perOwner[r.owner] = (perOwner.TryGetValue(r.owner, out var n) ? n : 0) + 1;
            var patientOfNef = new Dictionary<Entity, Entity>(); // reverse of NefByPatient, first entry wins like FirstOrDefault
            foreach (var kv in NefDispatchSystem.NefByPatient) if (kv.Value != Entity.Null && !patientOfNef.ContainsKey(kv.Value)) patientOfNef[kv.Value] = kv.Key;
            int free = rtws.Count(r => r.status == "frei");
            int onCall = rtws.Count(r => OnCall(r.status));
            int returning = rtws.Count(r => r.status == "Rückfahrt");
            int bedsUsed = hospitals.Sum(h => h.used), bedsTotal = hospitals.Sum(h => h.beds);

            w.TypeBegin("ems.State");
            w.PropertyName("overview"); w.TypeBegin("ems.Overview");
            Prop(w, "total", rtws.Count); Prop(w, "free", free); Prop(w, "onCall", onCall); Prop(w, "returning", returning);
            Prop(w, "bedsUsed", bedsUsed); Prop(w, "bedsTotal", bedsTotal); Prop(w, "hospitals", hospitals.Count); Prop(w, "depots", depots.Count);
            w.TypeEnd();

            w.PropertyName("vehicles"); w.ArrayBegin((uint)rows.Count);
            foreach (var r in rows.OrderBy(r => m_Units.TryGetCallsign(r.e, out var c) ? c : "~"))
            {
                w.TypeBegin("ems.Vehicle");
                Prop(w, "callsign", m_Units.TryGetCallsign(r.e, out var cs) ? cs : $"#{r.e.Index}");
                Prop(w, "status", r.status);
                Prop(w, "station", Name(r.owner));
                bool hasCode = m_Units.TryGetCode(r.e, out var code) && code != null && r.a.m_TargetPatient != Entity.Null;
                Prop(w, "code", hasCode ? code.ToString() : "");
                Prop(w, "level", hasCode ? code.Level.ToString()[0].ToString() : "");
                Prop(w, "reason", hasCode ? code.Reason : "");
                Prop(w, "units", hasCode ? code.UnitsText() : "");
                Prop(w, "destination", r.status == "Transport" ? Name(em.GetComponentData<Target>(r.e).m_Target) : "");
                bool nef = r.nef;
                // Call id = patient entity index; a NEF is linked through NefDispatchSystem. 0 = no call.
                var patient = r.a.m_TargetPatient;
                if (patient == Entity.Null && nef) patientOfNef.TryGetValue(r.e, out patient);
                if (patient == Entity.Null) patient = HelicopterSystem.PatientOf(r.e); // rescue heli flying in (no m_TargetPatient yet)
                Prop(w, "call", patient.Index);
                var info = CallInfo(patient); Prop(w, "callNo", info.no); Prop(w, "address", info.addr);
                Prop(w, "nef", nef); Prop(w, "id", r.e.Index); Prop(w, "ver", r.e.Version); Pos(w, r.e);
                w.TypeEnd();
            }
            w.ArrayEnd();

            w.PropertyName("hospitals"); w.ArrayBegin((uint)hospitals.Count);
            foreach (var h in hospitals.OrderByDescending(h => h.beds == 0 ? 0 : (float)h.used / h.beds))
            {
                w.TypeBegin("ems.Hospital");
                Prop(w, "name", Name(h.e)); Prop(w, "used", h.used); Prop(w, "beds", h.beds); Prop(w, "accepts", h.accepts);
                Prop(w, "ambulances", perOwner.TryGetValue(h.e, out var owned) ? owned : 0); Pos(w, h.e);
                Prop(w, "id", h.e.Index); Prop(w, "ver", h.e.Version);
                w.TypeEnd();
            }
            w.ArrayEnd();

            // One row per building and vehicle kind: rtw / nef (depots and hospitals), police, fire.
            using var police = m_Police.ToEntityArray(Allocator.Temp);
            using var fire = m_Fire.ToEntityArray(Allocator.Temp);
            var stations = rows.GroupBy(r => (r.owner, kind: r.nef ? "nef" : "rtw"))
                .Select(g => (g.Key.owner, g.Key.kind, statuses: g.Select(r => r.status).ToList()))
                .Concat(police.Where(p => !NefDispatchSystem.IsNef(em, p)).GroupBy(p => em.GetComponentData<Owner>(p).m_Owner)
                    .Select(g => (owner: g.Key, kind: "police", statuses: g.Select(p => PoliceStatus(em, p, em.GetComponentData<PoliceCar>(p), em.HasComponent<ParkedCar>(p))).ToList())))
                .Concat(fire.GroupBy(f => em.GetComponentData<Owner>(f).m_Owner)
                    .Select(g => (owner: g.Key, kind: "fire", statuses: g.Select(FireStatus).ToList())))
                .ToList();
            w.PropertyName("stations"); w.ArrayBegin((uint)stations.Count);
            foreach (var st in stations) WriteStation(w, st.owner, st.kind, st.statuses);
            w.ArrayEnd();

            w.PropertyName("police"); w.ArrayBegin((uint)police.Length);
            foreach (var p in police)
            {
                w.TypeBegin("ems.Police");
                Prop(w, "callsign", m_Units.CallsignOf(p));
                Prop(w, "status", PoliceStatus(em, p, em.GetComponentData<PoliceCar>(p), em.HasComponent<ParkedCar>(p)));
                Prop(w, "station", Name(em.GetComponentData<Owner>(p).m_Owner));
                WriteCallLink(w, p); Pos(w, p);
                w.TypeEnd();
            }
            w.ArrayEnd();

            // Fire engines on a call only (the map shows no fire markers): joined to their call in the Einsätze tab.
            var fireOnCall = fire.Where(f => m_Responders.PatientOf(f) != Entity.Null).ToList();
            w.PropertyName("fire"); w.ArrayBegin((uint)fireOnCall.Count);
            foreach (var f in fireOnCall)
            {
                w.TypeBegin("ems.Fire");
                Prop(w, "callsign", m_Units.CallsignOf(f));
                Prop(w, "status", FireStatus(f));
                Prop(w, "station", Name(em.GetComponentData<Owner>(f).m_Owner));
                WriteCallLink(w, f); Pos(w, f);
                w.TypeEnd();
            }
            w.ArrayEnd();

            w.PropertyName("stats"); m_Ems.Write(w);
            w.TypeEnd();
        }

        // ---- Statistics: a rolling one-day history plus counters since the city was loaded (StatLog, PoliceBoard.cs) ----

        private const uint TrackFrames = 64, SampleFrames = 1024; // 256 samples x 1024 frames = one game day
        private const int Hilfsfrist = 15; // game minutes; same target as HILFSFRIST in ems-panel.tsx
        private readonly Dictionary<Entity, (Entity patient, uint since, bool counted)> m_Dispatch = new Dictionary<Entity, (Entity, uint, bool)>(); // RTW -> current call

        // Call number R<yy><counter>: in-game year, counter 0001..1000, restarts every in-game year. Assigned once per patient while the call is active.
        // ponytail: the counter is not saved, so after loading a save it restarts at 0001 for the current year.
        private readonly Dictionary<Entity, (string no, string addr)> m_CallInfo = new Dictionary<Entity, (string, string)>();
        private int m_CallYear = -1, m_CallCounter;

        private (string no, string addr) CallInfo(Entity patient)
        {
            if (patient == Entity.Null) return ("", "");
            if (m_CallInfo.TryGetValue(patient, out var ci)) return ci;
            int year = m_Time.GetCurrentDateTime().Year;
            if (year != m_CallYear) { m_CallYear = year; m_CallCounter = 0; }
            m_CallCounter = m_CallCounter % 1000 + 1;
            ci = ($"R{year % 100:00}{m_CallCounter:0000}", AddressOf(patient));
            m_CallInfo[patient] = ci;
            return ci;
        }

        /// <summary>Street + house number of the building the patient is in; empty when outside.</summary>
        private string AddressOf(Entity patient)
        {
            var em = EntityManager;
            if (!em.TryGetComponent(patient, out CurrentBuilding cb) || !BuildingUtils.GetAddress(em, cb.m_CurrentBuilding, out var road, out var number)) return "";
            return $"{Name(road)} {number}";
        }
        private uint m_LastTrack, m_LastSample;

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, Game.GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            m_Ems.Clear(); m_Dispatch.Clear(); m_CallInfo.Clear(); m_CallYear = -1; m_CallCounter = 0; Ampds.Forced.Clear();
            m_Ground = null;
            ClearPolice(); ClearFire();
        }

        /// <summary>Counts each new RTW dispatch and measures the game time until it stands on scene.</summary>
        private void Track(uint now)
        {
            var em = EntityManager;
            using var amb = m_Ambulances.ToEntityArray(Allocator.Temp);
            var seen = new HashSet<Entity>();
            var live = new HashSet<Entity>(m_Responders.Patients); // finished calls drop their number
            foreach (var e in amb)
            {
                var a = em.GetComponentData<Ambulance>(e);
                if (a.m_TargetPatient != Entity.Null) live.Add(a.m_TargetPatient); // also during the transport: vanilla drops Dispatched at pickup
                if (a.m_TargetPatient == Entity.Null || (a.m_State & AmbulanceFlags.Dispatched) == 0 || NefDispatchSystem.IsNef(em, e)) continue;
                seen.Add(e);
                if (!m_Dispatch.TryGetValue(e, out var d) || d.patient != a.m_TargetPatient)
                {
                    d = (a.m_TargetPatient, now, false);
                    m_Ems.NewCall();
                    CallInfo(a.m_TargetPatient);
                }
                if (Mod.Setting.KeepCallHistory)
                {
                    var ci = CallInfo(a.m_TargetPatient); bool coded = m_Units.TryGetCode(e, out var lc) && lc != null;
                    LogLive(a.m_TargetPatient, 'R', ci.no, ci.addr, coded ? lc.ToString() : "", coded ? lc.Level.ToString()[0].ToString() : "", coded ? lc.Reason : "", m_Units.TryGetCallsign(e, out var cs) ? cs : $"#{e.Index}");
                }
                // UnitNamingSystem assigns the code a few frames after the dispatch.
                if (!d.counted && m_Units.TryGetCode(e, out var code) && code != null)
                {
                    m_Ems.Coded((int)AmpdsLevel.Echo - (int)code.Level, code.Reason);
                    d.counted = true;
                }
                if (d.since != 0 && OnSceneCareSystem.OnScene(em, e))
                {
                    m_Ems.Arrived((int)math.round((now - d.since) / OnSceneCareSystem.FramesPerGameMinute), Hilfsfrist);
                    d.since = 0;
                }
                m_Dispatch[e] = d;
            }
            foreach (var gone in m_Dispatch.Keys.Where(e => !seen.Contains(e)).ToList()) m_Dispatch.Remove(gone);
            foreach (var p in NefDispatchSystem.NefByPatient.Keys) live.Add(p);
            foreach (var p in HelicopterSystem.HeliByPatient.Keys) live.Add(p);
            foreach (var gone in m_CallInfo.Keys.Where(p => !live.Contains(p)).ToList()) { LogClosed(gone, 'R'); m_CallInfo.Remove(gone); }
            if (!Mod.Setting.KeepCallHistory && (m_CallLog.Count > 0 || m_LiveCalls.Count > 0)) ClearCallLog();
        }

        private void Sample()
        {
            var (rows, hospitals, _) = Collect();
            var rtws = rows.Where(r => !r.nef).ToList();
            m_Ems.Sample(rtws.Count(r => OnCall(r.status)), rtws.Count(r => r.status == "Rückfahrt"), rtws.Count, hospitals.Sum(h => h.used), hospitals.Sum(h => h.beds));
        }

        // ---- persistence: StatLog.Save layouts in the EmsHistory / PolHistory buffers on the city entity (Persist, PoliceBoard.cs) ----
        private CitySystem m_CitySys;

        protected override void OnGameLoaded(Colossal.Serialization.Entities.Context serializationContext)
        {
            base.OnGameLoaded(serializationContext);
            LoadHistories();
        }

        private static void Ints(IJsonWriter w, IList<int> values)
        {
            w.ArrayBegin((uint)values.Count);
            foreach (var v in values) w.Write(v);
            w.ArrayEnd();
        }

        private static void Prop(IJsonWriter w, string n, string v) { w.PropertyName(n); w.Write(v ?? ""); }
        private static void Prop(IJsonWriter w, string n, int v) { w.PropertyName(n); w.Write(v); }
        private static void Prop(IJsonWriter w, string n, bool v) { w.PropertyName(n); w.Write(v); }
    }
}
