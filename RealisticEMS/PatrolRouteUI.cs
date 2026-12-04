using Colossal.Entities;
using Colossal.UI.Binding;
using Game;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Rendering;
using Game.Simulation;
using Game.Tools;
using Game.UI;
using Game.UI.InGame;
using System.Collections.Generic;
using System.Linq;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using PoliceStation = Game.Buildings.PoliceStation;

namespace RealisticEMS
{
    /// <summary>
    /// Map tool for a patrol route, like vanilla's transit line tool: left click a road adds a waypoint (a check stop while
    /// "check stop" is on; clicking the last waypoint's road again toggles its stop), right click removes the last one,
    /// Esc or "Done" saves, "Cancel" drops the changes. The route always closes back to its first waypoint.
    /// Started from the station panel (PatrolRouteSection); the panel while drawing is patrol-tool.tsx (PatrolToolUISystem).
    /// </summary>
    public partial class PatrolRouteToolSystem : ToolBaseSystem
    {
        public override string toolID => "RealisticEMS Patrol Route";
        public static Entity Station { get; private set; }
        public static int RouteId { get; private set; } = -1;
        public static bool IsNew { get; private set; }
        public static bool StopMode;
        public static readonly List<PatrolWaypoint> Points = new List<PatrolWaypoint>();
        public static int Version; // bumped on every change, for the tool panel and the overlay cache
        public static Entity Hover { get; private set; }
        /// <summary>Waypoint clicked for editing its stand time in the tool panel, -1 = none.</summary>
        public static int Selected = -1;
        public const int StopStep = 5, MaxStop = 120;
        private bool m_Closing;

        /// <summary>Upgrade-menu item of police stations that opens this tool, PatrolLinePrefabSystem.</summary>
        public static PatrolLinePrefab Prefab;
        /// <summary>Shown in the tool panel: why the last click did nothing (route limit).</summary>
        public static string Message = "";

        public override PrefabBase GetPrefab() => Prefab;
        public override bool TrySetPrefab(PrefabBase prefab) => prefab is PatrolLinePrefab && Mod.Setting.PatrolRoutes;

        public static bool Editing(World world) => world.GetOrCreateSystemManaged<ToolSystem>().activeTool is PatrolRouteToolSystem;

        /// <summary>Starts drawing route id of station (its current waypoints loaded). isNew: Cancel deletes the route again.</summary>
        public static void Begin(World world, Entity station, int id, bool isNew)
        {
            var em = world.EntityManager;
            var wps = new List<PatrolWaypoint>();
            PatrolRoutes.TryGet(em, station, id, out _, wps);
            Station = station; RouteId = id; IsNew = isNew; StopMode = false; Message = ""; Selected = -1;
            Points.Clear(); Points.AddRange(wps);
            Version++;
            var tool = world.GetOrCreateSystemManaged<PatrolRouteToolSystem>();
            tool.m_Closing = false;
            world.GetOrCreateSystemManaged<ToolSystem>().activeTool = tool;
        }

        /// <summary>Back to the default tool; save keeps the drawn waypoints. The station is selected again.</summary>
        public static void End(World world, bool save)
        {
            var tool = world.GetOrCreateSystemManaged<PatrolRouteToolSystem>();
            tool.Finish(save);
            var tools = world.GetOrCreateSystemManaged<ToolSystem>();
            if (tools.activeTool == tool) tools.activeTool = world.GetOrCreateSystemManaged<DefaultToolSystem>();
            if (world.EntityManager.Exists(Station)) world.GetOrCreateSystemManaged<SelectedInfoUISystem>().SetSelection(Station);
        }

        private void Finish(bool save)
        {
            if (m_Closing || RouteId < 0) return;
            m_Closing = true;
            var em = EntityManager;
            if (em.Exists(Station))
            {
                if (save && Points.Count > 0) PatrolRoutes.SetWaypoints(em, Station, RouteId, Points);
                else if (IsNew) PatrolRoutes.Remove(em, Station, RouteId); // new route without a single waypoint: gone again
                Log.Info($"patrol tool: route {RouteId} of station={Station.Index} {(save ? $"saved, {Points.Count} waypoints" : "cancelled")}");
            }
            RouteId = -1; Points.Clear(); Hover = Entity.Null; Selected = -1; Version++;
        }

        public override void InitializeRaycast()
        {
            base.InitializeRaycast();
            // Roads for waypoints, buildings to pick the police station.
            m_ToolRaycastSystem.typeMask = TypeMask.Net | TypeMask.StaticObjects;
            m_ToolRaycastSystem.netLayerMask = Layer.Road;
            m_ToolRaycastSystem.collisionMask = CollisionMask.OnGround | CollisionMask.Overground;
        }

        protected override void OnStartRunning()
        {
            base.OnStartRunning();
            m_Closing = false;
            // Crime map while drawing: the police station's own infoview (vanilla shows it when placing a station).
            if (EntityManager.TryGetComponent(Station != Entity.Null ? Station : World.GetOrCreateSystemManaged<SelectedInfoUISystem>().selectedEntity, out PrefabRef pr))
                UpdateInfoview(pr.m_Prefab);
            if (RouteId >= 0) return; // started by Begin (station panel)
            // From the station's upgrade menu: the route belongs to the selected police station.
            var sel = World.GetOrCreateSystemManaged<SelectedInfoUISystem>().selectedEntity;
            Station = IsStation(sel) ? sel : Entity.Null;
            Message = ""; Version++;
        }

        protected override void OnStopRunning()
        {
            Finish(true); // left by picking another tool: keep what was drawn
            base.OnStopRunning();
        }

        private bool IsStation(Entity e) => e != Entity.Null && EntityManager.Exists(e) && EntityManager.HasComponent<PoliceStation>(e);

        protected override JobHandle OnUpdate(JobHandle inputDeps)
        {
            applyAction.shouldBeEnabled = secondaryApplyAction.shouldBeEnabled = cancelAction.shouldBeEnabled = true;
            var em = EntityManager;
            if (Station != Entity.Null && !em.Exists(Station))
            {
                if (RouteId >= 0) { RouteId = -1; Points.Clear(); }
                Station = Entity.Null; Version++;
            }
            var old = Hover;
            Hover = Entity.Null;
            Entity building = Entity.Null;
            float curve = 0.5f;
            if (GetRaycastResult(out Entity e, out RaycastHit hit))
            {
                if (em.HasComponent<Edge>(e) && em.HasComponent<Road>(e)) { Hover = e; curve = hit.m_CurvePosition; }
                else if (IsStation(e)) building = e;
            }
            if (Hover != old) Version++;
            if (applyAction.WasPressedThisFrame())
            {
                // The route belongs to the station whose upgrade menu opened the tool; a station is only picked when none is set.
                if (building != Entity.Null && Station == Entity.Null)
                {
                    Station = building; Message = ""; Version++;
                    World.GetOrCreateSystemManaged<SelectedInfoUISystem>().SetSelection(Station);
                }
                else if (Hover != Entity.Null && Station != Entity.Null) Click(curve);
            }
            else if (secondaryApplyAction.WasPressedThisFrame())
            {
                if (Points.Count > 0) { Points.RemoveAt(Points.Count - 1); if (Selected >= Points.Count) Selected = -1; Version++; }
                else if (RouteId >= 0) Finish(false); // nothing drawn yet: the new route is dropped again
            }
            else if (cancelAction.WasPressedThisFrame()) End(World, true);
            return inputDeps;
        }

        private void Click(float curve)
        {
            if (RouteId < 0)
            {
                // First road click from the toolbar starts a new route, like the first stop of a bus line.
                int id = PatrolRoutes.Add(EntityManager, Station);
                if (id < 0)
                {
                    Message = Mod.T("Diese Wache hat keine freie Route mehr (mehr Fahrzeuge = mehr Routen).",
                        "This station has no free route left (more vehicles = more routes).");
                    Version++; return;
                }
                RouteId = id; IsNew = true; m_Closing = false; Message = "";
            }
            // A road that already has a waypoint: select it, its stand time is edited in the tool panel.
            int at = Points.FindIndex(p => p.m_Edge == Hover);
            if (at >= 0) Selected = Selected == at ? -1 : at;
            else
            {
                int stand = 0;
                if (StopMode && PatrolRoutes.TryGet(EntityManager, Station, RouteId, out var r, null)) stand = math.max(StopStep, (int)r.m_StopMinutes);
                Points.Add(new PatrolWaypoint { m_Route = RouteId, m_Edge = Hover, m_Curve = curve, m_Stop = (byte)stand });
                Selected = -1;
            }
            Version++;
        }
    }

    /// <summary>
    /// Draws routes on the roads: the route being drawn (tool), all routes of a selected police station, or the route of a
    /// selected route car. Lines follow the road path between waypoints (PatrolRoutes.Path); check stops are larger dots.
    /// </summary>
    public partial class PatrolOverlaySystem : GameSystemBase
    {
        private OverlayRenderSystem m_Overlay;
        private SelectedInfoUISystem m_Selected;
        private ToolSystem m_Tools;
        private int m_ToolVersion = -1;
        private (List<Entity> edges, float length) m_ToolPath;
        private readonly List<PatrolWaypoint> m_Wps = new List<PatrolWaypoint>();

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Overlay = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            m_Selected = World.GetOrCreateSystemManaged<SelectedInfoUISystem>();
            m_Tools = World.GetOrCreateSystemManaged<ToolSystem>();
        }

        /// <summary>Loop path of the route being drawn, cached per tool change.</summary>
        public (List<Entity> edges, float length) ToolPath()
        {
            if (m_ToolVersion != PatrolRouteToolSystem.Version)
            {
                m_ToolVersion = PatrolRouteToolSystem.Version;
                m_ToolPath = PatrolRoutes.Loop(EntityManager, PatrolRouteToolSystem.Points.Select(p => p.m_Edge).ToList());
            }
            return m_ToolPath;
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (!Mod.Setting.PatrolRoutes) return;
            var em = EntityManager;
            if (m_Tools.activeTool is PatrolRouteToolSystem && PatrolRouteToolSystem.RouteId >= 0)
            {
                PatrolRoutes.TryGet(em, PatrolRouteToolSystem.Station, PatrolRouteToolSystem.RouteId, out var r, null);
                var buffer = Begin();
                DrawRoute(buffer, ToolPath().edges, PatrolRouteToolSystem.Points, Color(r.m_Color, 1f));
                int pick = PatrolRouteToolSystem.Selected;
                if (pick >= 0 && pick < PatrolRouteToolSystem.Points.Count && em.TryGetComponent(PatrolRouteToolSystem.Points[pick].m_Edge, out Curve sc))
                    buffer.DrawCircle(new UnityEngine.Color(1f, 0.85f, 0.1f, 1f), new UnityEngine.Color(0f, 0f, 0f, 0f), 2f, 0, new float2(0f, 1f),
                        Colossal.Mathematics.MathUtils.Position(sc.m_Bezier, PatrolRouteToolSystem.Points[pick].m_Curve), 24f);
                if (PatrolRouteToolSystem.Hover != Entity.Null && em.TryGetComponent(PatrolRouteToolSystem.Hover, out Curve hc))
                    buffer.DrawCurve(new UnityEngine.Color(1f, 1f, 1f, 0.9f), new UnityEngine.Color(1f, 1f, 1f, 0.35f), 0.5f, 0, hc.m_Bezier, 6f, new float2(1f, 1f));
                m_Overlay.AddBufferWriter(default);
                return;
            }
            // Tool open from the toolbar, no route started yet: the routes the picked station already has, and the hovered road.
            bool tool = m_Tools.activeTool is PatrolRouteToolSystem;
            var sel = tool ? PatrolRouteToolSystem.Station : m_Selected.selectedEntity;
            if (tool && sel != Entity.Null && PatrolRouteToolSystem.Hover != Entity.Null && em.TryGetComponent(PatrolRouteToolSystem.Hover, out Curve hc2))
            {
                var hb = Begin();
                hb.DrawCurve(new UnityEngine.Color(1f, 1f, 1f, 0.9f), new UnityEngine.Color(1f, 1f, 1f, 0.35f), 0.5f, 0, hc2.m_Bezier, 6f, new float2(1f, 1f));
                m_Overlay.AddBufferWriter(default);
            }
            if (sel == Entity.Null || !em.Exists(sel)) return;
            Entity station = sel; int only = -1;
            if (em.TryGetComponent(sel, out PatrolCar pc)) { station = pc.m_Station; only = pc.m_Route; }
            if (!em.HasComponent<PoliceStation>(station) || !em.HasBuffer<PatrolRoute>(station)) return;
            var routes = PatrolRoutes.All(em, station);
            if (routes.Count == 0) return;
            var buf = Begin();
            foreach (var route in routes)
            {
                if (only >= 0 && route.m_Id != only || !PatrolRoutes.TryGet(em, station, route.m_Id, out _, m_Wps) || m_Wps.Count == 0) continue;
                DrawRoute(buf, PatrolRoutes.Path(em, station, route.m_Id, m_Wps).edges, m_Wps, Color(route.m_Color, route.m_Enabled != 0 ? 1f : 0.4f));
            }
            m_Overlay.AddBufferWriter(default);
        }

        private OverlayRenderSystem.Buffer Begin()
        {
            var buffer = m_Overlay.GetBuffer(out var deps);
            deps.Complete();
            return buffer;
        }

        private void DrawRoute(OverlayRenderSystem.Buffer buffer, List<Entity> edges, List<PatrolWaypoint> points, UnityEngine.Color color)
        {
            var em = EntityManager;
            var fill = color; fill.a *= 0.75f;
            foreach (var e in edges)
                if (em.TryGetComponent(e, out Curve c)) buffer.DrawCurve(color, fill, 0.3f, 0, c.m_Bezier, 4f, new float2(1f, 1f));
            foreach (var p in points)
            {
                if (!em.TryGetComponent(p.m_Edge, out Curve c)) continue;
                var pos = Colossal.Mathematics.MathUtils.Position(c.m_Bezier, p.m_Curve);
                if (p.m_Stop != 0) buffer.DrawCircle(UnityEngine.Color.white, color, 1f, 0, new float2(0f, 1f), pos, 14f);
                else buffer.DrawCircle(color, UnityEngine.Color.white, 1f, 0, new float2(0f, 1f), pos, 7f);
            }
        }

        public static UnityEngine.Color Color(uint rgb, float alpha) =>
            new UnityEngine.Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);
    }

    /// <summary>Bindings of the tool panel (patrol-tool.tsx): what is being drawn, and done / cancel / undo / check stop.</summary>
    public partial class PatrolToolUISystem : UISystemBase
    {
        private const string Group = "patrolTool";
        private RawValueBinding m_State;
        private int m_Sent = -1;
        private bool m_WasEditing;

        protected override void OnCreate()
        {
            base.OnCreate();
            AddBinding(m_State = new RawValueBinding(Group, "state", Write));
            AddBinding(new TriggerBinding(Group, "done", () => PatrolRouteToolSystem.End(World, true)));
            AddBinding(new TriggerBinding(Group, "cancel", () => PatrolRouteToolSystem.End(World, false)));
            AddBinding(new TriggerBinding(Group, "undo", () =>
            {
                var p = PatrolRouteToolSystem.Points;
                if (p.Count > 0) { p.RemoveAt(p.Count - 1); if (PatrolRouteToolSystem.Selected >= p.Count) PatrolRouteToolSystem.Selected = -1; PatrolRouteToolSystem.Version++; }
            }));
            AddBinding(new TriggerBinding<int>(Group, "stopMinutes", delta =>
            {
                var p = PatrolRouteToolSystem.Points; int i = PatrolRouteToolSystem.Selected;
                if (i < 0 || i >= p.Count) return;
                var wp = p[i];
                int cur = PatrolRoutes.TryGet(EntityManager, PatrolRouteToolSystem.Station, PatrolRouteToolSystem.RouteId, out var r, null) ? PatrolRoutes.StopMinutes(wp, r) : wp.m_Stop;
                wp.m_Stop = (byte)math.clamp(cur + delta * PatrolRouteToolSystem.StopStep, 0, PatrolRouteToolSystem.MaxStop);
                p[i] = wp; PatrolRouteToolSystem.Version++;
            }));
            AddBinding(new TriggerBinding(Group, "deselect", () => { PatrolRouteToolSystem.Selected = -1; PatrolRouteToolSystem.Version++; }));
            AddBinding(new TriggerBinding(Group, "removePoint", () =>
            {
                var p = PatrolRouteToolSystem.Points; int i = PatrolRouteToolSystem.Selected;
                if (i < 0 || i >= p.Count) return;
                p.RemoveAt(i); PatrolRouteToolSystem.Selected = -1; PatrolRouteToolSystem.Version++;
            }));
            AddBinding(new TriggerBinding<bool>(Group, "stopMode", on => { PatrolRouteToolSystem.StopMode = on; PatrolRouteToolSystem.Version++; }));
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            bool editing = PatrolRouteToolSystem.Editing(World);
            if (editing == m_WasEditing && (!editing || m_Sent == PatrolRouteToolSystem.Version)) return;
            m_WasEditing = editing; m_Sent = PatrolRouteToolSystem.Version;
            m_State.Update();
        }

        private void Write(IJsonWriter w)
        {
            bool active = PatrolRouteToolSystem.Editing(World);
            bool editing = active && PatrolRouteToolSystem.RouteId >= 0;
            var em = EntityManager;
            var station = PatrolRouteToolSystem.Station;
            bool hasStation = active && station != Entity.Null && em.Exists(station);
            PatrolRoute r = default;
            if (editing) PatrolRoutes.TryGet(em, PatrolRouteToolSystem.Station, PatrolRouteToolSystem.RouteId, out r, null);
            var path = editing ? World.GetOrCreateSystemManaged<PatrolOverlaySystem>().ToolPath() : (new List<Entity>(), 0f);
            var pts = PatrolRouteToolSystem.Points;
            w.TypeBegin("ptool.State");
            w.PropertyName("active"); w.Write(active);
            // station: pick a police station on the map; start: click a road to begin a route; draw: route being drawn.
            w.PropertyName("phase"); w.Write(editing ? "draw" : hasStation ? "start" : "station");
            w.PropertyName("station"); w.Write(hasStation ? World.GetOrCreateSystemManaged<NameSystem>().GetRenderedLabelName(station) : "");
            w.PropertyName("message"); w.Write(active ? PatrolRouteToolSystem.Message : "");
            w.PropertyName("name"); w.Write(editing ? r.m_Name.ToString() : "");
            w.PropertyName("color"); w.Write(PatrolRouteSection.Hex(r.m_Color));
            w.PropertyName("points"); w.Write(editing ? pts.Count : 0);
            w.PropertyName("stops"); w.Write(editing ? pts.Count(p => p.m_Stop != 0) : 0);
            w.PropertyName("lengthM"); w.Write((int)path.Item2);
            w.PropertyName("lapMin"); w.Write(LapMinutes(path.Item2, editing ? pts.Sum(p => PatrolRoutes.StopMinutes(p, r)) : 0));
            int sel = editing ? PatrolRouteToolSystem.Selected : -1;
            if (sel >= pts.Count) sel = -1;
            w.PropertyName("selected"); w.Write(sel);
            w.PropertyName("selectedMin"); w.Write(sel >= 0 ? PatrolRoutes.StopMinutes(pts[sel], r) : 0);
            w.PropertyName("selectedRoad"); w.Write(sel >= 0 && EntityManager.TryGetComponent(pts[sel].m_Edge, out Aggregated ag) ? World.GetOrCreateSystemManaged<NameSystem>().GetRenderedLabelName(ag.m_Aggregate) : "");
            w.PropertyName("selectedCrime"); w.Write(sel >= 0 ? CrimePercent(pts[sel].m_Edge) : -1);
            w.PropertyName("stopMode"); w.Write(PatrolRouteToolSystem.StopMode);
            w.TypeEnd();
        }

        /// <summary>Game minutes for one lap at PatrolRoutes.LapSpeed, plus the check stops.</summary>
        /// <summary>Crime along one road (0-100 % of vanilla's maximum), shown for the selected waypoint.</summary>
        private int CrimePercent(Entity edge)
        {
            var q = GetEntityQuery(ComponentType.ReadOnly<PoliceConfigurationData>());
            float max = q.IsEmptyIgnoreFilter ? 100000f : q.GetSingleton<PoliceConfigurationData>().m_MaxCrimeAccumulation;
            return (int)math.round(100f * PatrolRouteSystem.CrimeAlong(EntityManager, new List<Entity> { edge }) / max);
        }

        public static int LapMinutes(float metres, int stopMinutes) =>
            (int)math.round(metres / PatrolRoutes.LapSpeed / (OnSceneCareSystem.FramesPerGameMinute / 60f)) + stopMinutes;
    }

    /// <summary>
    /// Building-panel section for police stations: their patrol routes (rendered by UI/src/mods/patrol-section.tsx).
    /// New route starts the map tool; each route has name, colour, mode (continuous / timetable), cars, hours,
    /// interval, check stop minutes, on/off, statistics and its current warning.
    /// </summary>
    public partial class PatrolRouteSection : InfoSectionBase
    {
        protected override string group => nameof(PatrolRouteSection);
        private int m_Frame;
        private int m_Signature;
        private readonly List<PatrolWaypoint> m_Wps = new List<PatrolWaypoint>();

        public static void Install(World world, List<ISectionSource> sections) => sections.Add(world.GetOrCreateSystemManaged<PatrolRouteSection>());

        public static string Hex(uint rgb) => "#" + (rgb & 0xFFFFFF).ToString("x6");

        protected override void OnCreate()
        {
            base.OnCreate();
            AddBinding(new TriggerBinding(group, "add", () =>
            {
                var s = selectedEntity;
                if (!IsPolice(s)) return;
                int id = PatrolRoutes.Add(EntityManager, s);
                if (id >= 0) PatrolRouteToolSystem.Begin(World, s, id, true);
                RequestUpdate();
            }));
            AddBinding(new TriggerBinding<int>(group, "edit", id => { if (IsPolice(selectedEntity)) PatrolRouteToolSystem.Begin(World, selectedEntity, id, false); }));
            AddBinding(new TriggerBinding<int>(group, "remove", id => { if (IsPolice(selectedEntity)) { PatrolRoutes.Remove(EntityManager, selectedEntity, id); RequestUpdate(); } }));
            AddBinding(new TriggerBinding<int, string>(group, "rename", (id, name) => Change(id, r =>
            {
                name = (name ?? "").Trim();
                if (name.Length > 0) r.m_Name = name.Length > 40 ? name.Substring(0, 40) : name;
                return r;
            })));
            AddBinding(new TriggerBinding<int>(group, "autoname", id => Change(id, r => { r.m_Name = AutoName(r.m_Id); return r; })));
            AddBinding(new TriggerBinding<int, string, int>(group, "set", (id, field, v) => Change(id, r => Apply(r, field, v))));
        }

        /// <summary>Like vanilla line names, from the streets: "First St – Middle St" (first and halfway waypoint), else "Patrol id".</summary>
        private string AutoName(int id)
        {
            var wps = new List<PatrolWaypoint>();
            PatrolRoutes.TryGet(EntityManager, selectedEntity, id, out _, wps);
            var names = World.GetOrCreateSystemManaged<NameSystem>();
            var streets = wps.Select(w => EntityManager.TryGetComponent(w.m_Edge, out Aggregated a) ? names.GetRenderedLabelName(a.m_Aggregate) : "")
                .Where(n => n.Length > 0).Distinct().ToList();
            string name = streets.Count switch
            {
                0 => Mod.T($"Streife {id}", $"Patrol {id}", $"Patrouille {id}", $"Patrulla {id}"),
                1 => Mod.T($"Streife {streets[0]}", $"{streets[0]} Patrol", $"Patrouille {streets[0]}", $"Patrulla {streets[0]}"),
                _ => $"{streets[0]} – {streets[streets.Count / 2]}",
            };
            return name.Length > 40 ? name.Substring(0, 40) : name;
        }

        private bool IsPolice(Entity e) => e != Entity.Null && EntityManager.Exists(e) && EntityManager.HasComponent<PoliceStation>(e);

        private void Change(int id, System.Func<PatrolRoute, PatrolRoute> f)
        {
            var s = selectedEntity;
            if (!IsPolice(s) || !PatrolRoutes.TryGet(EntityManager, s, id, out var r, null)) return;
            PatrolRoutes.Set(EntityManager, s, f(r));
            RequestUpdate();
        }

        private PatrolRoute Apply(PatrolRoute r, string field, int v)
        {
            int limit = math.max(1, PatrolRoutes.CarLimit(EntityManager, selectedEntity));
            switch (field)
            {
                case "color": r.m_Color = PatrolRoutes.Palette[((v % PatrolRoutes.Palette.Length) + PatrolRoutes.Palette.Length) % PatrolRoutes.Palette.Length]; break;
                case "mode": r.m_Mode = (byte)(v == 1 ? 1 : 0); break;
                case "cars": r.m_Cars = (byte)math.clamp(v, 1, limit); break;
                case "from": r.m_From = (byte)((v % 24 + 24) % 24); break;
                case "to": r.m_To = (byte)((v % 24 + 24) % 24); break;
                case "interval": r.m_Interval = (byte)math.clamp(v, 1, 24); break;
                case "stop": r.m_StopMinutes = (byte)math.clamp(v, 0, 60); break;
                case "enabled": r.m_Enabled = (byte)(v != 0 ? 1 : 0); break;
            }
            return r;
        }

        protected override void Reset() { }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            visible = Mod.Setting.PatrolRoutes && IsPolice(selectedEntity);
            if (!visible || ++m_Frame % 30 != 0) return;
            // Live stats: refresh when something a route shows has changed.
            int sig = 17;
            foreach (var r in PatrolRoutes.All(EntityManager, selectedEntity))
            {
                PatrolRouteSystem.Running.TryGetValue((selectedEntity, r.m_Id), out var n);
                PatrolRouteSystem.Warnings.TryGetValue((selectedEntity, r.m_Id), out var warn);
                sig = sig * 31 + n * 7 + r.m_Laps * 13 + r.m_Missed * 17 + r.m_Interrupts * 19 + (warn?.GetHashCode() ?? 0);
            }
            if (sig != m_Signature) { m_Signature = sig; RequestUpdate(); }
        }

        protected override void OnProcess() { }

        public override void OnWriteProperties(IJsonWriter w)
        {
            var em = EntityManager;
            var s = selectedEntity;
            var routes = IsPolice(s) ? PatrolRoutes.All(em, s) : new List<PatrolRoute>();
            uint now = World.GetOrCreateSystemManaged<SimulationSystem>().frameIndex;
            float hour = HourNow();
            int slots = IsPolice(s) ? StationFleetSystem.CarSlots(em, s) : 0;
            w.PropertyName("maxRoutes"); w.Write(PatrolRoutes.MaxRoutes(slots));
            w.PropertyName("carLimit"); w.Write(IsPolice(s) ? PatrolRoutes.CarLimit(em, s) : 0);
            w.PropertyName("assigned"); w.Write(routes.Where(r => r.m_Enabled != 0).Sum(r => (int)r.m_Cars));
            w.PropertyName("costDay"); w.Write(routes.Sum(r => PatrolRouteSystem.CostPerDay(r, r.m_Cars)));
            w.PropertyName("editing"); w.Write(PatrolRouteToolSystem.Editing(World));
            w.PropertyName("routes"); w.ArrayBegin((uint)routes.Count);
            foreach (var r in routes)
            {
                PatrolRoutes.TryGet(em, s, r.m_Id, out _, m_Wps);
                var path = PatrolRoutes.Path(em, s, r.m_Id, m_Wps);
                var key = (s, r.m_Id);
                PatrolRouteSystem.Running.TryGetValue(key, out var running);
                PatrolRouteSystem.Warnings.TryGetValue(key, out var warn);
                PatrolRouteSystem.Trend.TryGetValue(key, out var trend);
                int stops = m_Wps.Count(p => p.m_Stop != 0);
                w.TypeBegin("pr.Route");
                w.PropertyName("id"); w.Write(r.m_Id);
                w.PropertyName("name"); w.Write(r.m_Name.ToString());
                w.PropertyName("color"); w.Write(Hex(r.m_Color));
                w.PropertyName("mode"); w.Write((int)r.m_Mode);
                w.PropertyName("cars"); w.Write((int)r.m_Cars);
                w.PropertyName("from"); w.Write((int)r.m_From);
                w.PropertyName("to"); w.Write((int)r.m_To);
                w.PropertyName("interval"); w.Write((int)r.m_Interval);
                w.PropertyName("stop"); w.Write((int)r.m_StopMinutes);
                w.PropertyName("enabled"); w.Write(r.m_Enabled != 0);
                w.PropertyName("waypoints"); w.Write(m_Wps.Count);
                w.PropertyName("stops"); w.Write(stops);
                w.PropertyName("lengthM"); w.Write((int)path.length);
                w.PropertyName("lapMin"); w.Write(PatrolToolUISystem.LapMinutes(path.length, m_Wps.Sum(p => PatrolRoutes.StopMinutes(p, r))));
                w.PropertyName("running"); w.Write(running);
                w.PropertyName("laps"); w.Write(r.m_Laps);
                w.PropertyName("missed"); w.Write(r.m_Missed);
                w.PropertyName("interrupts"); w.Write(r.m_Interrupts);
                w.PropertyName("lastLapMin"); w.Write(r.m_LastLap == 0 || r.m_LastLap > now ? -1 : (int)((now - r.m_LastLap) / OnSceneCareSystem.FramesPerGameMinute));
                w.PropertyName("coverage"); w.Write(PatrolRouteSystem.Coverage(path.edges, now));
                w.PropertyName("trend"); w.ArrayBegin((uint)(trend?.Count ?? 0));
                if (trend != null) foreach (var v in trend) w.Write(v);
                w.ArrayEnd();
                w.PropertyName("warn"); w.Write(warn ?? "");
                w.PropertyName("costDay"); w.Write(PatrolRouteSystem.CostPerDay(r, r.m_Cars));
                w.PropertyName("nextDep"); w.Write(r.m_Mode == 1 ? NextDeparture(r, hour) : "");
                w.TypeEnd();
            }
            w.ArrayEnd();
        }

        private float HourNow() { var t = World.GetOrCreateSystemManaged<TimeSystem>().GetCurrentDateTime(); return t.Hour + t.Minute / 60f; }

        /// <summary>Next timetable departure as HH:00, or the window start if the route is off now.</summary>
        internal static string NextDeparture(PatrolRoute r, float hour)
        {
            float next = PatrolRoutes.Active(r.m_From, r.m_To, hour)
                ? hour - PatrolRoutes.IntoSlot(r.m_From, r.m_Interval, hour) + math.max(1, (int)r.m_Interval)
                : r.m_From;
            if (!PatrolRoutes.Active(r.m_From, r.m_To, next % 24f)) next = r.m_From;
            next = (next % 24f + 24f) % 24f;
            return $"{(int)next:00}:{(int)math.round(next % 1f * 60f) % 60:00}";
        }
    }
}
