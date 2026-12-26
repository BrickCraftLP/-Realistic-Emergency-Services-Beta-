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
    /// Map tool for a patrol route, like vanilla's transit line tool: left click a road adds a waypoint on the lane
    /// nearest to the cursor, so each side of the road is its own (a check stop while "check stop" is on); clicking a waypoint
    /// selects it, dragging moves it, dragging the line inserts one, right click removes the last one,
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
        /// <summary>Driving lane under the cursor (its side of the road) and the point on it. Null = the road has no usable lane.</summary>
        public static Entity HoverLane { get; private set; }
        public static float3 HoverPos { get; private set; }
        private const float SnapDistance = 8f; // vanilla's for transit lines (RouteInitializeSystem)
        /// <summary>Waypoint clicked for editing its stand time in the tool panel, -1 = none.</summary>
        public static int Selected = -1;
        public const int StopStep = 5, MaxStop = 120;
        private bool m_Closing;

        // Drag, as in vanilla's line tool. Line: pressed on the route line, becomes a new waypoint there once the cursor moves.
        private enum Drag { None, Waypoint, New, Line }
        private Drag m_Drag;
        private int m_DragAt;        // waypoint dragged; Line: index the new one gets
        private bool m_DragMoved;
        private Entity m_DragLane;   // where the button went down
        private float3 m_DragPos;
        private PatrolWaypoint m_DragOld;
        public static bool Dragging { get; private set; }
        private static bool s_Held; // button down on a waypoint / line: no undo meanwhile
        private List<PatrolWaypoint> m_Before;

        /// <summary>Route shape while drawing; written to the route on save.</summary>
        public static byte Shape;
        private static byte m_StartShape;
        private static readonly List<PatrolWaypoint> m_Start = new List<PatrolWaypoint>();
        private static readonly List<List<PatrolWaypoint>> s_Undo = new List<List<PatrolWaypoint>>(), s_Redo = new List<List<PatrolWaypoint>>();
        public static bool CanUndo => s_Undo.Count > 0;
        public static bool CanRedo => s_Redo.Count > 0;
        /// <summary>Under the cursor: waypoint index / driven leg index, -1 = none.</summary>
        public static int HoverPoint { get; private set; } = -1;
        public static int HoverLeg { get; private set; } = -1;
        public static float HoverCurve { get; private set; }
        private Game.Input.ProxyAction m_UndoKey, m_RedoKey;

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
            PatrolRoutes.TryGet(em, station, id, out var route, wps);
            Shape = m_StartShape = route.m_Shape;
            m_Start.Clear(); m_Start.AddRange(wps); s_Undo.Clear(); s_Redo.Clear();
            Station = station; RouteId = id; IsNew = isNew; StopMode = false; Message = ""; Selected = -1;
            Points.Clear(); Points.AddRange(wps);
            Version++;
            var tool = world.GetOrCreateSystemManaged<PatrolRouteToolSystem>();
            tool.m_Closing = false;
            tool.EndDrag();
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
                if (save && Points.Count > 0)
                {
                    PatrolRoutes.SetWaypoints(em, Station, RouteId, Points);
                    if (PatrolRoutes.TryGet(em, Station, RouteId, out var r, null)) { r.m_Shape = Shape; PatrolRoutes.Set(em, Station, r); }
                    PatrolRouteSystem.Touch(Station, RouteId, Shape != m_StartShape || !Points.SequenceEqual(m_Start));
                }
                else if (IsNew) PatrolRoutes.Remove(em, Station, RouteId); // new route without a single waypoint: gone again
                Log.Info($"patrol tool: route {RouteId} of station={Station.Index} {(save ? $"saved, {Points.Count} waypoints" : "cancelled")}");
            }
            EndDrag();
            RouteId = -1; Points.Clear(); s_Undo.Clear(); s_Redo.Clear(); Hover = HoverLane = Entity.Null; HoverPoint = HoverLeg = -1; Selected = -1; Version++;
        }

        public override void InitializeRaycast()
        {
            base.InitializeRaycast();
            // Roads for waypoints, buildings to pick the police station.
            m_ToolRaycastSystem.typeMask = TypeMask.Net | TypeMask.StaticObjects;
            m_ToolRaycastSystem.netLayerMask = Layer.Road | Layer.PublicTransportRoad;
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
            if (m_UndoKey != null) m_UndoKey.shouldBeEnabled = m_RedoKey.shouldBeEnabled = false;
            base.OnStopRunning();
        }

        private bool IsStation(Entity e) => e != Entity.Null && EntityManager.Exists(e) && EntityManager.HasComponent<PoliceStation>(e);

        protected override JobHandle OnUpdate(JobHandle inputDeps)
        {
            applyAction.shouldBeEnabled = secondaryApplyAction.shouldBeEnabled = cancelAction.shouldBeEnabled = true;
            if (m_UndoKey == null) { m_UndoKey = Mod.Setting.GetAction(Setting.UndoRouteAction); m_RedoKey = Mod.Setting.GetAction(Setting.RedoRouteAction); }
            m_UndoKey.shouldBeEnabled = m_RedoKey.shouldBeEnabled = true;
            if (m_UndoKey.WasPerformedThisFrame()) Step(false);
            else if (m_RedoKey.WasPerformedThisFrame()) Step(true);
            var em = EntityManager;
            if (Station != Entity.Null && !em.Exists(Station))
            {
                if (RouteId >= 0) { RouteId = -1; Points.Clear(); }
                EndDrag();
                Station = Entity.Null; Version++;
            }
            var old = Hover;
            Hover = HoverLane = Entity.Null;
            HoverPos = default;
            Entity building = Entity.Null;
            float curve = 0.5f;
            if (GetRaycastResult(out Entity e, out RaycastHit hit))
            {
                if (em.HasComponent<Edge>(e) && em.HasComponent<Road>(e)) 
                {
                    Hover = e; curve = hit.m_CurvePosition;
                    if (PatrolRoutes.NearestLane(em, e, hit.m_HitPosition, out var lane, out float t))
                    {
                        HoverLane = lane;
                        HoverPos = Colossal.Mathematics.MathUtils.Position(em.GetComponentData<Curve>(lane).m_Bezier, t);
                    }
                }
                else if (IsStation(e)) building = e;
            }
            if (Hover != old) Version++;
            HoverCurve = curve;
            if (m_Drag == Drag.None) HoverTarget(); else HoverPoint = HoverLeg = -1;
            if (m_Drag != Drag.None) UpdateDrag(curve);
            else if (applyAction.WasPressedThisFrame())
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
                int gone = HoverPoint >= 0 ? HoverPoint : Points.Count - 1; // the waypoint under the cursor, else the last
                if (gone >= 0) { Edit(() => Points.RemoveAt(gone)); Selected = -1; HoverPoint = -1; }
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
                RouteId = id; IsNew = true; m_Closing = false; Message = ""; Shape = m_StartShape = PatrolRoutes.Loop; m_Start.Clear();
            }
            // On a waypoint: select or drag it. On the line: drag inserts one. Else a new one at the end, which can be dragged on.
            int at = HoverPoint, leg = HoverLeg;
            m_Before = new List<PatrolWaypoint>(Points);
            m_Drag = at >= 0 ? Drag.Waypoint : leg >= 0 ? Drag.Line : Drag.New;
            if (m_Drag == Drag.New) Points.Add(NewPoint(Hover, curve, HoverPos));
            m_DragAt = at >= 0 ? at : leg >= 0 ? InsertAt(leg) : Points.Count - 1;
            m_DragOld = m_Drag == Drag.Line ? NewPoint(Hover, curve, HoverPos) : Points[m_DragAt];
            m_DragMoved = false; m_DragLane = HoverLane; m_DragPos = HoverPos;
            if (m_Drag == Drag.New) Selected = -1;
            Version++;
        }

        /// <summary>Index in Points a waypoint dragged out of driven leg i gets (there and back: the way back runs in reverse).</summary>
        private static int InsertAt(int leg) => Shape == PatrolRoutes.ThereAndBack && leg >= Points.Count - 1 ? 2 * Points.Count - 2 - leg : leg + 1;

        /// <summary>What a click would hit: a waypoint, else the nearest route line within SnapDistance, else just the road.</summary>
        private void HoverTarget()
        {
            HoverPoint = HoverLeg = -1;
            if (RouteId < 0 || Hover == Entity.Null) return;
            HoverPoint = Points.FindIndex(OnWaypoint);
            if (HoverPoint >= 0 || HoverLane == Entity.Null) return;
            var drive = new List<PatrolWaypoint>(Points);
            PatrolRoutes.Expand(drive, Shape);
            var legs = PatrolLeg.Of(EntityManager, drive, false, Shape == PatrolRoutes.OneWay);
            float best = SnapDistance;
            for (int i = 0; i < legs.Count; i++)
                foreach (var c in legs[i].Curves)
                {
                    float d = Colossal.Mathematics.MathUtils.Distance(c, HoverPos, out _);
                    if (d < best) { best = d; HoverLeg = i; }
                }
        }

        // ---- undo / redo: whole waypoint lists, this drawing session only ----

        /// <summary>After a change to Points: remembers the list from before, if it differs.</summary>
        private static void Commit(List<PatrolWaypoint> before)
        {
            if (before != null && !before.SequenceEqual(Points)) { s_Undo.Add(before); s_Redo.Clear(); }
            if (Selected >= Points.Count) Selected = -1;
            Version++;
        }

        public static void Edit(System.Action change)
        {
            if (s_Held) return;
            var before = new List<PatrolWaypoint>(Points);
            change();
            Commit(before);
        }

        public static void Step(bool redo)
        {
            var from = redo ? s_Redo : s_Undo;
            var to = redo ? s_Undo : s_Redo;
            if (s_Held || from.Count == 0) return;
            to.Add(new List<PatrolWaypoint>(Points));
            Points.Clear(); Points.AddRange(from[from.Count - 1]); from.RemoveAt(from.Count - 1);
            Selected = -1; Version++;
        }

        private PatrolWaypoint NewPoint(Entity edge, float curve, float3 pos)
        {
            int stand = 0;
            if (StopMode && PatrolRoutes.TryGet(EntityManager, Station, RouteId, out var r, null)) stand = math.max(StopStep, (int)r.m_StopMinutes);
            return new PatrolWaypoint { m_Route = RouteId, m_Edge = edge, m_Curve = curve, m_Stop = (byte)stand, m_Pos = pos };
        }

        /// <summary>Button held since Click: the waypoint follows the cursor from lane to lane. Right click or Esc puts it back.</summary>
        private void UpdateDrag(float curve)
        {
            s_Held = true;
            if (RouteId < 0 || m_DragAt > Points.Count || m_Drag != Drag.Line && m_DragAt >= Points.Count) { EndDrag(); return; }
            if (secondaryApplyAction.WasPressedThisFrame() || cancelAction.WasPressedThisFrame())
            {
                if (m_Drag == Drag.Waypoint) Points[m_DragAt] = m_DragOld;
                else if (m_Drag == Drag.New || m_DragMoved) Points.RemoveAt(m_DragAt);
                Selected = -1; EndDrag(); Version++;
                return; // back as before: nothing to undo
            }
            if (HoverLane != Entity.Null)
            {
                if (!m_DragMoved && (HoverLane != m_DragLane || math.distance(HoverPos, m_DragPos) > SnapDistance * 0.5f))
                {
                    m_DragMoved = Dragging = true;
                    Selected = -1;
                    if (m_Drag == Drag.Line) Points.Insert(m_DragAt, m_DragOld);
                }
                if (m_DragMoved && math.any(Points[m_DragAt].m_Pos != HoverPos))
                {
                    var p = Points[m_DragAt];
                    p.m_Edge = Hover; p.m_Curve = curve; p.m_Pos = HoverPos;
                    Points[m_DragAt] = p;
                    Version++;
                }
            }
            if (applyAction.IsPressed()) return;
            // Released. Without moving it was a click: select the waypoint, or add one at the end where the route passes a second time.
            if (!m_DragMoved)
            {
                if (m_Drag == Drag.Waypoint) Selected = Selected == m_DragAt ? -1 : m_DragAt;
                else if (m_Drag == Drag.Line) { Points.Add(m_DragOld); Selected = -1; }
            }
            else if (Points.Count > 1)
            {
                // Dropped on the waypoint before or after it: the two become one.
                int n = Points.Count, i = m_DragAt;
                if (Near(Points[i], Points[(i + 1) % n]) || Near(Points[i], Points[(i + n - 1) % n])) Points.RemoveAt(i);
            }
            EndDrag(); Commit(m_Before);
        }

        private void EndDrag() { m_Drag = Drag.None; m_DragMoved = Dragging = s_Held = false; }

        private bool Near(PatrolWaypoint a, PatrolWaypoint b) =>
            a.m_Edge == b.m_Edge && PatrolRoutes.NearestLane(EntityManager, a.m_Edge, a.m_Pos, out var lane, out _) && OnWaypoint(b, a.m_Edge, lane, a.m_Pos);

        private bool OnWaypoint(PatrolWaypoint p) => OnWaypoint(p, Hover, HoverLane, HoverPos);

        /// <summary>The point is on this waypoint: same lane and close to it. The other side of the road is a new waypoint.</summary>
        private bool OnWaypoint(PatrolWaypoint p, Entity edge, Entity onLane, float3 at)
        {
            if (p.m_Edge != edge) return false;
            if (onLane == Entity.Null || !PatrolRoutes.Position(EntityManager, p, out var pos)) return true;
            float dist = math.distance(pos.xz, at.xz);
            if (!p.HasSide) return dist < 2f * SnapDistance; // dot in the middle of the road
            return dist < SnapDistance && PatrolRoutes.NearestLane(EntityManager, edge, p.m_Pos, out var lane, out _) && lane == onLane;
        }
    }

    /// <summary>
    /// Legs of a list that changes every frame (drag, cursor preview): a new search only starts when the last one is done,
    /// so results keep arriving while the mouse moves. Points / Legs are the last complete result.
    /// </summary>
    public sealed class LiveLegs
    {
        private readonly List<PatrolWaypoint> m_Asked = new List<PatrolWaypoint>();
        private bool m_AskedOpen;
        public readonly List<PatrolWaypoint> Points = new List<PatrolWaypoint>();
        public readonly List<PatrolLeg> Legs = new List<PatrolLeg>();
        public bool Open { get; private set; }

        public void Update(Unity.Entities.EntityManager em, List<PatrolWaypoint> latest, bool open, bool preview)
        {
            var legs = PatrolLeg.Of(em, m_Asked, preview, m_AskedOpen);
            if (!legs.All(l => l.Ready)) return;
            if (Open != m_AskedOpen || !Points.SequenceEqual(m_Asked)) PatrolRouteToolSystem.Version++; // panel: length, no way
            Points.Clear(); Points.AddRange(m_Asked); Legs.Clear(); Legs.AddRange(legs); Open = m_AskedOpen;
            if (open == m_AskedOpen && latest.SequenceEqual(m_Asked)) return;
            m_Asked.Clear(); m_Asked.AddRange(latest); m_AskedOpen = open;
            PatrolLeg.Of(em, m_Asked, preview, open); // starts the search now
        }

        public void Clear() { m_Asked.Clear(); Points.Clear(); Legs.Clear(); }
    }

    /// <summary>
    /// Draws routes on the roads: the route being drawn (tool), all routes of a selected police station, or the route of a
    /// selected route car. Lines follow the lanes a patrol car drives between waypoints (PatrolLeg); check stops are larger dots.
    /// </summary>
    public partial class PatrolOverlaySystem : GameSystemBase
    {
        private OverlayRenderSystem m_Overlay;
        private SelectedInfoUISystem m_Selected;
        private ToolSystem m_Tools;
        /// <summary>The route being drawn; the tool panel reads length and gaps from it.</summary>
        public static readonly LiveLegs RouteLegs = new LiveLegs();
        private readonly LiveLegs m_Next = new LiveLegs(); // preview to the cursor
        private (Entity, int) m_Key;
        private readonly List<PatrolWaypoint> m_Wps = new List<PatrolWaypoint>();

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Overlay = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            m_Selected = World.GetOrCreateSystemManaged<SelectedInfoUISystem>();
            m_Tools = World.GetOrCreateSystemManaged<ToolSystem>();
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (!Mod.Setting.PatrolRoutes) return;
            var em = EntityManager;
            DrawHotspots();
            if (m_Tools.activeTool is PatrolRouteToolSystem && PatrolRouteToolSystem.RouteId >= 0)
            {
                DrawTool();
                return;
            }
            // Tool open from the toolbar, no route started yet: the routes the picked station already has, and the hovered road.
            bool tool = m_Tools.activeTool is PatrolRouteToolSystem;
            var sel = tool ? PatrolRouteToolSystem.Station : m_Selected.selectedEntity;
            if (tool && sel != Entity.Null && PatrolRouteToolSystem.Hover != Entity.Null)
            {
                DrawHover(Begin());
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
                var drive = new List<PatrolWaypoint>(m_Wps);
                PatrolRoutes.Expand(drive, route.m_Shape);
                bool open = route.m_Shape == PatrolRoutes.OneWay;
                DrawRoute(buf, PatrolLeg.Of(em, drive, false, open), drive, m_Wps, Color(route.m_Color, route.m_Enabled != 0 ? 1f : 0.4f), open);
            }
            m_Overlay.AddBufferWriter(default);
        }

        /// <summary>The route being drawn: last found way, straight dashes where the search still runs, preview to the cursor.</summary>
        private void DrawTool()
        {
            var em = EntityManager;
            var points = PatrolRouteToolSystem.Points;
            var key = (PatrolRouteToolSystem.Station, PatrolRouteToolSystem.RouteId);
            if (key != m_Key) { m_Key = key; RouteLegs.Clear(); m_Next.Clear(); }
            PatrolRoutes.TryGet(em, key.Item1, key.Item2, out var r, null);
            var color = Color(r.m_Color, 1f);
            byte shape = PatrolRouteToolSystem.Shape;
            bool open = shape == PatrolRoutes.OneWay, dragging = PatrolRouteToolSystem.Dragging;
            var drive = new List<PatrolWaypoint>(points);
            PatrolRoutes.Expand(drive, shape);
            RouteLegs.Update(em, drive, open, dragging);
            var buffer = Begin();
            DrawRoute(buffer, RouteLegs.Legs, RouteLegs.Points, points, color, RouteLegs.Open);

            var found = new HashSet<(PatrolWaypoint, PatrolWaypoint)>();
            for (int i = 0; i < RouteLegs.Legs.Count; i++) found.Add((RouteLegs.Points[i], RouteLegs.Points[(i + 1) % RouteLegs.Points.Count]));
            for (int i = 0; drive.Count > 1 && i < (open ? drive.Count - 1 : drive.Count); i++)
            {
                var (from, to) = (drive[i], drive[(i + 1) % drive.Count]);
                if (!found.Contains((from, to)) && PatrolRoutes.Position(em, from, out var a) && PatrolRoutes.Position(em, to, out var b) && math.distance(a, b) > 1f)
                    buffer.DrawDashedLine(color, new Colossal.Mathematics.Line3.Segment(a, b), 1.5f, 6f, 4f);
            }

            int hoverLeg = PatrolRouteToolSystem.HoverLeg, hoverPoint = PatrolRouteToolSystem.HoverPoint, pick = PatrolRouteToolSystem.Selected;
            var none = new UnityEngine.Color(0f, 0f, 0f, 0f);
            if (hoverLeg >= 0 && hoverLeg < RouteLegs.Legs.Count)
                foreach (var c in RouteLegs.Legs[hoverLeg].Curves)
                    buffer.DrawCurve(UnityEngine.Color.white, new UnityEngine.Color(1f, 1f, 1f, 0.5f), 0.4f, 0, c, 4f, new float2(1f, 1f));
            if (hoverPoint >= 0 && hoverPoint < points.Count && PatrolRoutes.Position(em, points[hoverPoint], out var over))
                buffer.DrawCircle(UnityEngine.Color.white, none, 1.5f, 0, new float2(0f, 1f), over, 22f);
            if (pick >= 0 && pick < points.Count && PatrolRoutes.Position(em, points[pick], out var picked))
                buffer.DrawCircle(new UnityEngine.Color(1f, 0.85f, 0.1f, 1f), none, 2f, 0, new float2(0f, 1f), picked, 24f);

            // Preview: where the route would go if a waypoint were added here.
            if (!dragging && points.Count > 0 && PatrolRouteToolSystem.HoverLane != Entity.Null && hoverPoint < 0 && hoverLeg < 0)
            {
                var last = points[points.Count - 1];
                var next = new List<PatrolWaypoint> { last, new PatrolWaypoint { m_Edge = PatrolRouteToolSystem.Hover, m_Curve = PatrolRouteToolSystem.HoverCurve, m_Pos = PatrolRouteToolSystem.HoverPos } };
                if (shape == PatrolRoutes.Loop && points.Count > 1) next.Add(points[0]);
                m_Next.Update(em, next, true, true);
                if (m_Next.Points.Count > 0 && m_Next.Points[0].Equals(last))
                {
                    var faded = color; faded.a = 0.45f;
                    foreach (var leg in m_Next.Legs)
                        foreach (var c in leg.Curves) buffer.DrawCurve(faded, faded, 0f, 0, c, 3f, new float2(1f, 1f));
                }
            }
            DrawHover(buffer);
            m_Overlay.AddBufferWriter(default);
        }

        /// <summary>Hotspot roads (red), and a ring per watched building: white = transit station, yellow = firm, purple = prison / hospital, red = high crime.</summary>
        private void DrawHotspots()
        {
            if (!HotspotSystem.Show || HotspotSystem.Spots.Count == 0) return;
            var em = EntityManager;
            bool tool = m_Tools.activeTool is PatrolRouteToolSystem;
            var sel = m_Selected.selectedEntity;
            if (!tool && !(sel != Entity.Null && em.Exists(sel) && em.HasComponent<PoliceStation>(sel))) return;
            var buf = Begin();
            foreach (var s in HotspotSystem.Spots)
            {
                if (!em.Exists(s.m_Building)) continue;
                if (s.m_Crime >= 0.5f && s.m_Edge != Entity.Null && em.TryGetComponent(s.m_Edge, out Curve c))
                {
                    var red = new UnityEngine.Color(0.95f, 0.2f, 0.15f, 0.9f);
                    buf.DrawCurve(red, new UnityEngine.Color(red.r, red.g, red.b, 0.4f), 0.3f, 0, c.m_Bezier, 5f, new float2(1f, 1f));
                }
                var col = s.m_Kind switch
                {
                    HotspotSystem.Kind.Station => UnityEngine.Color.white,
                    HotspotSystem.Kind.Firm => new UnityEngine.Color(1f, 0.85f, 0.1f, 1f),
                    HotspotSystem.Kind.Sensitive => new UnityEngine.Color(0.7f, 0.4f, 0.95f, 1f),
                    _ => new UnityEngine.Color(0.95f, 0.2f, 0.15f, 1f),
                };
                var fill = new UnityEngine.Color(col.r, col.g, col.b, 0.25f);
                buf.DrawCircle(col, fill, 1.5f, 0, new float2(0f, 1f), s.m_Pos, 25f + 40f * math.saturate(s.m_Score));
            }
            m_Overlay.AddBufferWriter(default);
        }

        private OverlayRenderSystem.Buffer Begin()
        {
            var buffer = m_Overlay.GetBuffer(out var deps);
            deps.Complete();
            return buffer;
        }

        /// <summary>The lane under the cursor and where the waypoint would go (the whole road if it has no usable lane).</summary>
        private void DrawHover(OverlayRenderSystem.Buffer buffer)
        {
            var lane = PatrolRouteToolSystem.HoverLane;
            bool side = lane != Entity.Null;
            if (!EntityManager.TryGetComponent(side ? lane : PatrolRouteToolSystem.Hover, out Curve c)) return;
            var line = new UnityEngine.Color(1f, 1f, 1f, 0.9f);
            buffer.DrawCurve(line, new UnityEngine.Color(1f, 1f, 1f, 0.35f), side ? 0.3f : 0.5f, 0, c.m_Bezier, side ? 3f : 6f, new float2(1f, 1f));
            if (side) buffer.DrawCircle(line, new UnityEngine.Color(1f, 1f, 1f, 0.6f), 1f, 0, new float2(0f, 1f), PatrolRouteToolSystem.HoverPos, 7f);
        }

        /// <summary>legPoints: the driven list the legs belong to; dots: the stored waypoints.</summary>
        private void DrawRoute(OverlayRenderSystem.Buffer buffer, List<PatrolLeg> legs, List<PatrolWaypoint> legPoints, List<PatrolWaypoint> dots, UnityEngine.Color color, bool open)
        {
            var em = EntityManager;
            // Narrow enough that both directions of a street stay apart; white arrows every ~30 m show the driving direction.
            var fill = color; fill.a = UnityEngine.Mathf.Min(color.a, 0.9f);
            var rim = new UnityEngine.Color(color.r * 0.55f, color.g * 0.55f, color.b * 0.55f, color.a);
            var white = new UnityEngine.Color(1f, 1f, 1f, color.a);
            for (int i = 0; i < legs.Count; i++)
            {
                foreach (var c in legs[i].Curves)
                {
                    buffer.DrawCurve(rim, fill, 0.4f, 0, c, 3f, new float2(1f, 1f));
                    float len = Colossal.Mathematics.MathUtils.Length(c);
                    int n = UnityEngine.Mathf.Max(1, UnityEngine.Mathf.RoundToInt(len / 30f));
                    for (int k = 0; k < n; k++)
                    {
                        float3 p = Colossal.Mathematics.MathUtils.Position(c, (k + 0.5f) / n);
                        float3 d = math.normalizesafe(Colossal.Mathematics.MathUtils.Tangent(c, (k + 0.5f) / n));
                        float3 side = new float3(-d.z, 0f, d.x);
                        buffer.DrawLine(white, white, 0f, 0, new Colossal.Mathematics.Line3.Segment(p - d * 1.8f + side * 1.8f, p + d * 1.8f), 0.8f, new float2(1f, 1f));
                        buffer.DrawLine(white, white, 0f, 0, new Colossal.Mathematics.Line3.Segment(p - d * 1.8f - side * 1.8f, p + d * 1.8f), 0.8f, new float2(1f, 1f));
                    }
                }
                // No way for a car: red dashes straight to the next waypoint.
                if (legs[i].Failed && PatrolRoutes.Position(em, legPoints[i], out var a) && PatrolRoutes.Position(em, legPoints[(i + 1) % legPoints.Count], out var b) && math.distance(a, b) > 1f)
                    buffer.DrawDashedLine(new UnityEngine.Color(0.95f, 0.2f, 0.15f, 0.9f), new Colossal.Mathematics.Line3.Segment(a, b), 3f, 8f, 6f);
            }
            var none = new UnityEngine.Color(0f, 0f, 0f, 0f);
            for (int i = 0; i < dots.Count; i++)
            {
                if (!PatrolRoutes.Position(em, dots[i], out var pos)) continue;
                if (dots[i].m_Stop != 0) buffer.DrawCircle(UnityEngine.Color.white, color, 1.2f, 0, new float2(0f, 1f), pos, 14f);
                else buffer.DrawCircle(rim, UnityEngine.Color.white, 1.2f, 0, new float2(0f, 1f), pos, 8f);
                // Start: green ring. End of a route that is not a loop: red ring.
                if (i == 0) buffer.DrawCircle(new UnityEngine.Color(0.2f, 0.85f, 0.35f, color.a), none, 2f, 0, new float2(0f, 1f), pos, 19f);
                else if (open && i == dots.Count - 1) buffer.DrawCircle(new UnityEngine.Color(0.95f, 0.2f, 0.15f, color.a), none, 2f, 0, new float2(0f, 1f), pos, 19f);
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
            AddBinding(new TriggerBinding(Group, "undo", () => PatrolRouteToolSystem.Step(false)));
            AddBinding(new TriggerBinding(Group, "redo", () => PatrolRouteToolSystem.Step(true)));
            AddBinding(new TriggerBinding<int>(Group, "shape", v => { PatrolRouteToolSystem.Shape = (byte)math.clamp(v, 0, 2); PatrolRouteToolSystem.Version++; }));
            AddBinding(new TriggerBinding<int>(Group, "stopMinutes", delta =>
            {
                var p = PatrolRouteToolSystem.Points; int i = PatrolRouteToolSystem.Selected;
                if (i < 0 || i >= p.Count) return;
                var wp = p[i];
                int cur = PatrolRoutes.TryGet(EntityManager, PatrolRouteToolSystem.Station, PatrolRouteToolSystem.RouteId, out var r, null) ? PatrolRoutes.StopMinutes(wp, r) : wp.m_Stop;
                wp.m_Stop = (byte)math.clamp(cur + delta * PatrolRouteToolSystem.StopStep, 0, PatrolRouteToolSystem.MaxStop);
                PatrolRouteToolSystem.Edit(() => p[i] = wp);
            }));
            AddBinding(new TriggerBinding(Group, "deselect", () => { PatrolRouteToolSystem.Selected = -1; PatrolRouteToolSystem.Version++; }));
            AddBinding(new TriggerBinding(Group, "removePoint", () =>
            {
                var p = PatrolRouteToolSystem.Points; int i = PatrolRouteToolSystem.Selected;
                if (i < 0 || i >= p.Count) return;
                PatrolRouteToolSystem.Edit(() => p.RemoveAt(i)); PatrolRouteToolSystem.Selected = -1;
            }));
            AddBinding(new TriggerBinding<int>(Group, "jump", i => HotspotSystem.Jump(World, i)));
            AddBinding(new TriggerBinding<bool>(Group, "hotspots", on => { HotspotSystem.Show = on; PatrolRouteToolSystem.Version++; }));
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
            var live = PatrolOverlaySystem.RouteLegs; // searching here too would start a search per cursor position
            float length = editing ? live.Legs.Sum(l => l.Length) : 0f;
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
            w.PropertyName("lengthM"); w.Write((int)length);
            w.PropertyName("shape"); w.Write((int)PatrolRouteToolSystem.Shape);
            w.PropertyName("canUndo"); w.Write(PatrolRouteToolSystem.CanUndo);
            w.PropertyName("canRedo"); w.Write(PatrolRouteToolSystem.CanRedo);
            // Waypoint pairs with no drivable way between them, "2 → 3".
            var gaps = new List<string>();
            for (int i = 0; editing && i < live.Legs.Count && pts.Count > 1; i++)
                if (live.Legs[i].Failed)
                {
                    int n = (live.Points.Count + 2) / 2, k = (i + 1) % live.Points.Count;
                    bool back = PatrolRouteToolSystem.Shape == PatrolRoutes.ThereAndBack;
                    gaps.Add($"{(back ? PatrolRoutes.StoredIndex(i, n) : i) + 1} → {(back ? PatrolRoutes.StoredIndex(k, n) : k) + 1}");
                }
            w.PropertyName("noWay"); w.ArrayBegin((uint)gaps.Count); foreach (var g in gaps) w.Write(g); w.ArrayEnd();
            w.PropertyName("lapMin"); w.Write(LapMinutes(length, editing ? pts.Sum(p => PatrolRoutes.StopMinutes(p, r)) : 0));
            int sel = editing ? PatrolRouteToolSystem.Selected : -1;
            if (sel >= pts.Count) sel = -1;
            w.PropertyName("selected"); w.Write(sel);
            w.PropertyName("selectedMin"); w.Write(sel >= 0 ? PatrolRoutes.StopMinutes(pts[sel], r) : 0);
            w.PropertyName("selectedRoad"); w.Write(sel >= 0 && EntityManager.TryGetComponent(pts[sel].m_Edge, out Aggregated ag) ? World.GetOrCreateSystemManaged<NameSystem>().GetRenderedLabelName(ag.m_Aggregate) : "");
            w.PropertyName("selectedCrime"); w.Write(sel >= 0 ? CrimePercent(pts[sel].m_Edge) : -1);
            w.PropertyName("stopMode"); w.Write(PatrolRouteToolSystem.StopMode);
            w.PropertyName("hotspots"); w.Write(HotspotSystem.Show);
            var names = World.GetOrCreateSystemManaged<NameSystem>();
            int top = HotspotSystem.Show && active ? math.min(8, HotspotSystem.Spots.Count) : 0;
            uint nowF = World.GetOrCreateSystemManaged<SimulationSystem>().frameIndex;
            var cnt = new int[4];
            if (HotspotSystem.Show && active) foreach (var sp in HotspotSystem.Spots) cnt[(int)sp.m_Kind]++;
            w.PropertyName("counts"); w.ArrayBegin(4u); foreach (var c in cnt) w.Write(c); w.ArrayEnd();
            w.PropertyName("hot"); w.ArrayBegin((uint)top);
            for (int i = 0; i < top; i++)
            {
                var sp = HotspotSystem.Spots[i];
                w.TypeBegin("ptool.Hot");
                w.PropertyName("name"); w.Write(em.Exists(sp.m_Building) ? names.GetRenderedLabelName(sp.m_Building) : "");
                w.PropertyName("kind"); w.Write((int)sp.m_Kind);
                w.PropertyName("crime"); w.Write((int)math.round(100f * sp.m_Crime));
                w.PropertyName("trend"); w.Write(sp.m_Trend);
                w.PropertyName("lastMin"); w.Write(CrimePressureSystem.Visited.TryGetValue(sp.m_Edge, out var lv) && nowF >= lv ? (int)((nowF - lv) / OnSceneCareSystem.FramesPerGameMinute) : -1);
                w.PropertyName("day"); w.Write((int)math.round(10f * sp.m_Day));
                w.PropertyName("night"); w.Write((int)math.round(10f * sp.m_Night));
                w.TypeEnd();
            }
            w.ArrayEnd();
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

    /// <summary>Selected-vehicle panel: "Patrol route: name" for a police car driving a station route (UI/src/mods/patrol-car-section.tsx).</summary>
    public partial class PatrolCarSection : InfoSectionBase
    {
        protected override string group => nameof(PatrolCarSection);
        private string m_Name = "";
        public static void Install(World world, List<ISectionSource> sections) => sections.Add(world.GetOrCreateSystemManaged<PatrolCarSection>());
        protected override void Reset() => m_Name = "";
        protected override void OnProcess() { }
        protected override void OnUpdate()
        {
            var em = EntityManager;
            var e = selectedEntity;
            m_Name = "";
            visible = e != Entity.Null && em.Exists(e) && em.TryGetComponent(e, out PatrolCar pc)
                && PatrolRoutes.TryGet(em, pc.m_Station, pc.m_Route, out var r, null) && (m_Name = r.m_Name.ToString()) != null;
        }
        public override void OnWriteProperties(IJsonWriter w) { w.PropertyName("route"); w.Write(m_Name); }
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
                if (id >= 0) { PatrolRouteSystem.Touch(s, id, false); PatrolRouteToolSystem.Begin(World, s, id, true); }
                RequestUpdate();
            }));
            AddBinding(new TriggerBinding<int>(group, "auto", preset => { if (IsPolice(selectedEntity)) { HotspotSystem.AutoRoute(World, selectedEntity, preset); RequestUpdate(); } }));
            AddBinding(new TriggerBinding<int, int>(group, "addStop", (route, spot) => { if (IsPolice(selectedEntity)) { HotspotSystem.AddStop(World, selectedEntity, route, spot); RequestUpdate(); } }));
            AddBinding(new TriggerBinding<int>(group, "jump", i => HotspotSystem.Jump(World, i)));
            AddBinding(new TriggerBinding<bool>(group, "hotspots", on => { HotspotSystem.Show = on; RequestUpdate(); }));
            AddBinding(new TriggerBinding<int>(group, "edit", id => { if (IsPolice(selectedEntity)) PatrolRouteToolSystem.Begin(World, selectedEntity, id, false); }));
            AddBinding(new TriggerBinding<int>(group, "duplicate", id =>
            {
                var s = selectedEntity;
                if (!IsPolice(s)) return;
                int copy = PatrolRoutes.Duplicate(EntityManager, s, id);
                if (copy >= 0) PatrolRouteSystem.Touch(s, copy, false);
                RequestUpdate();
            }));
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
            var changed = f(r);
            PatrolRoutes.Set(EntityManager, s, changed);
            PatrolRouteSystem.Touch(s, id, changed.m_Shape != r.m_Shape);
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
                case "nightCars": r.m_NightCars = (byte)math.clamp(v, 0, limit); break;
                case "calls": r.m_Calls = (byte)math.clamp(v, 0, 2); break;
                case "style": r.m_Style = (byte)math.clamp(v, 0, 2); break;
                case "rgb": r.m_Color = (uint)v & 0xFFFFFF; break;
                case "from": r.m_From = (byte)((v % 24 + 24) % 24); break;
                case "to": r.m_To = (byte)((v % 24 + 24) % 24); break;
                case "interval": r.m_Interval = (byte)math.clamp(v, 1, 24); break;
                case "stop": r.m_StopMinutes = (byte)math.clamp(v, 0, 60); break;
                case "shape": r.m_Shape = (byte)math.clamp(v, 0, 2); break;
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
            w.PropertyName("assigned"); w.Write(routes.Where(r => r.m_Enabled != 0).Sum(r => math.max((int)r.m_Cars, r.m_NightCars)));
            w.PropertyName("costDay"); w.Write(routes.Sum(PatrolRouteSystem.CostPerDay));
            w.PropertyName("editing"); w.Write(PatrolRouteToolSystem.Editing(World));
            w.PropertyName("hotspots"); w.Write(HotspotSystem.Show);
            // Hotspots (score >= 0.5) no police car drove along in the last 4 game hours, worst 3.
            var alerts = new List<(int i, HotspotSystem.Spot s)>();
            for (int i = 0; i < HotspotSystem.Spots.Count && alerts.Count < 3; i++)
            {
                var sp = HotspotSystem.Spots[i];
                if (sp.m_Score >= 0.5f && !(CrimePressureSystem.Visited.TryGetValue(sp.m_Edge, out var v) && now - v < (uint)(4 * PatrolRoutes.FramesPerHour))) alerts.Add((i, sp));
            }
            var names = World.GetOrCreateSystemManaged<NameSystem>();
            w.PropertyName("alerts"); w.ArrayBegin((uint)(IsPolice(s) ? alerts.Count : 0));
            if (IsPolice(s)) foreach (var (i, sp) in alerts)
            {
                w.TypeBegin("pr.Alert");
                w.PropertyName("idx"); w.Write(i);
                w.PropertyName("name"); w.Write(em.Exists(sp.m_Building) ? names.GetRenderedLabelName(sp.m_Building) : "");
                w.PropertyName("crime"); w.Write((int)math.round(100f * sp.m_Crime));
                w.TypeEnd();
            }
            w.ArrayEnd();
            w.PropertyName("routes"); w.ArrayBegin((uint)routes.Count);
            foreach (var r in routes)
            {
                PatrolRoutes.TryGet(em, s, r.m_Id, out _, m_Wps);
                int count = m_Wps.Count;
                PatrolRoutes.Expand(m_Wps, r.m_Shape); // back stops have no stand time: counts and lap time stay right
                var path = PatrolLeg.Path(em, m_Wps, false, r.m_Shape == PatrolRoutes.OneWay);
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
                w.PropertyName("nightCars"); w.Write((int)r.m_NightCars);
                w.PropertyName("want"); w.Write(PatrolRoutes.CarsAt(r, hour));
                w.PropertyName("calls"); w.Write((int)r.m_Calls);
                w.PropertyName("style"); w.Write((int)r.m_Style);
                w.PropertyName("from"); w.Write((int)r.m_From);
                w.PropertyName("to"); w.Write((int)r.m_To);
                w.PropertyName("interval"); w.Write((int)r.m_Interval);
                w.PropertyName("stop"); w.Write((int)r.m_StopMinutes);
                w.PropertyName("enabled"); w.Write(r.m_Enabled != 0);
                w.PropertyName("waypoints"); w.Write(count);
                w.PropertyName("shape"); w.Write((int)r.m_Shape);
                w.PropertyName("stops"); w.Write(stops);
                w.PropertyName("lengthM"); w.Write((int)path.length);
                w.PropertyName("lapMin"); w.Write(PatrolToolUISystem.LapMinutes(path.length, m_Wps.Sum(p => PatrolRoutes.StopMinutes(p, r))));
                w.PropertyName("running"); w.Write(running);
                w.PropertyName("laps"); w.Write(r.m_Laps);
                w.PropertyName("missed"); w.Write(r.m_Missed);
                w.PropertyName("interrupts"); w.Write(r.m_Interrupts);
                w.PropertyName("lastLapMin"); w.Write(r.m_LastLap == 0 || r.m_LastLap > now ? -1 : (int)((now - r.m_LastLap) / OnSceneCareSystem.FramesPerGameMinute));
                w.PropertyName("coverage"); w.Write(PatrolRouteSystem.Coverage(path.edges, now));
                var rep = HotspotSystem.Report(path.edges);
                w.PropertyName("covers"); w.Write(rep.Item1);
                w.PropertyName("gaps"); w.ArrayBegin((uint)rep.Item2.Count);
                foreach (var gi in rep.Item2)
                {
                    var gs = HotspotSystem.Spots[gi];
                    w.TypeBegin("pr.Gap");
                    w.PropertyName("idx"); w.Write(gi);
                    w.PropertyName("name"); w.Write(em.Exists(gs.m_Building) ? names.GetRenderedLabelName(gs.m_Building) : "");
                    w.PropertyName("crime"); w.Write((int)math.round(100f * gs.m_Crime));
                    w.TypeEnd();
                }
                w.ArrayEnd();
                w.PropertyName("trend"); w.ArrayBegin((uint)(trend?.Count ?? 0));
                if (trend != null) foreach (var v in trend) w.Write(v);
                w.ArrayEnd();
                w.PropertyName("warn"); w.Write(warn ?? "");
                w.PropertyName("costDay"); w.Write(PatrolRouteSystem.CostPerDay(r));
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
