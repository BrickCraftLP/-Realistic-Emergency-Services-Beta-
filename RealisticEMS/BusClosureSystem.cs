using Colossal.Entities;
using Colossal.Mathematics;
using Game;
using Game.Common;
using Game.Creatures;
using Game.Net;
using Game.Prefabs;
using Game.Routes;
using Game.Tools;
using Game.Vehicles;
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Car = Game.Vehicles.Car;
using CarLane = Game.Net.CarLane;
using PublicTransport = Game.Vehicles.PublicTransport;
using Resident = Game.Creatures.Resident;
using Stopped = Game.Objects.Stopped;
using TripSource = Game.Objects.TripSource;
using Unspawned = Game.Objects.Unspawned;

namespace RealisticEMS
{
    /// <summary>
    /// Buses and police-closed streets (FireAlarmSystem.ClosedEdges). A stop on a closed street, or one only reachable
    /// through it, is skipped: the bus targets the next stop of its line. No stop left: it parks on the road before the
    /// closure (held like a police car) until the closures change. The line itself is never edited.
    /// Passengers for a skipped stop get off at the stop before it (or, already past that, the next one served) and walk.
    /// </summary>
    public partial class BusClosureSystem : GameSystemBase
    {
        /// <summary>Parked buses: emergency vehicles pass them like a standing scene vehicle (EmergencyLaneSystem.AtScene).</summary>
        public static readonly HashSet<Entity> Held = new HashSet<Entity>();
        private readonly Dictionary<Entity, HashSet<Entity>> m_Failed = new Dictionary<Entity, HashSet<Entity>>(); // bus -> waypoints only reachable through a closure
        private EntityQuery m_Buses;
        private int m_Seen;
        private const uint HoldCap = 1800; // frames, renewed while closed: a forgotten bus frees itself
        private const int Lookahead = 4; // path steps before the closed street at which a bus with nowhere to go parks

        public override int GetUpdateInterval(SystemUpdatePhase phase) => 16;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Buses = GetEntityQuery(ComponentType.ReadOnly<Car>(), ComponentType.ReadOnly<PublicTransport>(), ComponentType.ReadOnly<CurrentRoute>(),
                ComponentType.ReadOnly<Target>(), ComponentType.ReadOnly<Game.Pathfind.PathOwner>(), ComponentType.ReadOnly<CarCurrentLane>(),
                ComponentType.Exclude<Unspawned>(), ComponentType.Exclude<ParkedCar>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            Held.Clear(); m_Failed.Clear();
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            var em = EntityManager;
            bool closed = FireAlarmSystem.ClosedEdges.Count > 0;
            if (m_Seen != FireAlarmSystem.ClosureVersion) // closures changed: everyone drives on and is checked again
            {
                m_Seen = FireAlarmSystem.ClosureVersion;
                ReleaseAll();
                m_Failed.Clear();
            }
            if (!closed) { ReleaseAll(); return; }

            using var buses = m_Buses.ToEntityArray(Allocator.Temp);
            foreach (var bus in buses)
            {
                if (em.HasComponent<TripSource>(bus))
                {
                    // Parked by us (also before a save: a spawned, stopped line bus with a TripSource is nobody else's).
                    if (!em.HasComponent<Stopped>(bus)) continue;
                    Held.Add(bus);
                    var ts = em.GetComponentData<TripSource>(bus);
                    ts.m_Timer = (int)HoldCap;
                    em.SetComponentData(bus, ts);
                    foreach (var p in Riders(em, bus)) Walk(em, p, true);
                    continue;
                }
                Held.Remove(bus);
                DropOff(bus);
                Check(bus);
            }
        }

        private void ReleaseAll()
        {
            var em = EntityManager;
            foreach (var bus in Held)
                if (em.Exists(bus) && !em.HasComponent<Deleted>(bus) && em.HasComponent<TripSource>(bus))
                {
                    ResponderDispatchSystem.ReleaseVehicle(em, bus);
                    Log.Info($"bus={bus.Index} closure changed, drives on");
                }
            Held.Clear();
        }

        private void Check(Entity bus)
        {
            var em = EntityManager;
            const PublicTransportFlags Busy = PublicTransportFlags.Boarding | PublicTransportFlags.Returning | PublicTransportFlags.Evacuating | PublicTransportFlags.PrisonerTransport;
            var pt = em.GetComponentData<PublicTransport>(bus);
            var po = em.GetComponentData<Game.Pathfind.PathOwner>(bus);
            var lane = em.GetComponentData<CarCurrentLane>(bus);
            if ((pt.m_State & Busy) != 0 || VehicleUtils.PathEndReached(lane)) return;
            if ((po.m_State & (Game.Pathfind.PathFlags.Pending | Game.Pathfind.PathFlags.Obsolete | Game.Pathfind.PathFlags.Updated
                | Game.Pathfind.PathFlags.Failed | Game.Pathfind.PathFlags.Stuck)) != 0) return;
            var target = em.GetComponentData<Target>(bus).m_Target;
            var route = em.GetComponentData<CurrentRoute>(bus).m_Route;
            if (!em.TryGetComponent<Waypoint>(target, out var at) || !em.HasBuffer<RouteWaypoint>(route)) return;

            m_Failed.TryGetValue(bus, out var failed);
            bool blocked = Blocked(target);
            bool through = !blocked && Through(bus, lane, po, int.MaxValue);
            if (!blocked && !through && (failed == null || !failed.Contains(target))) return;
            if (through)
            {
                if (failed == null) m_Failed[bus] = failed = new HashSet<Entity>();
                failed.Add(target);
            }

            var waypoints = em.GetBuffer<RouteWaypoint>(route, true);
            int next = NextOpen(at.m_Index, waypoints.Length, i =>
            {
                var w = waypoints[i].m_Waypoint;
                return Blocked(w) || failed != null && failed.Contains(w);
            });
            if (next >= 0) Skip(bus, target, waypoints[next].m_Waypoint);
            else Park(bus, lane, po);
        }

        /// <summary>Index of the next waypoint after <paramref name="current"/> that is not closed, wrapping around; -1: none.</summary>
        private static int NextOpen(int current, int count, Func<int, bool> closed)
        {
            for (int i = 1; i <= count; i++)
            {
                int k = (current + i) % count;
                if (!closed(k)) return k;
            }
            return -1;
        }

        /// <summary>Closed stops right before and right after the next stop served (first open one from <paramref name="target"/> on):
        /// whoever wants to go there gets off at that stop. Waypoints that are no stop are passed over.</summary>
        private static HashSet<int> Dropped(int target, int count, Func<int, bool> closed, Func<int, bool> stop)
        {
            var result = new HashSet<int>();
            int served = NextOpen(target + count - 1, count, i => closed(i) || !stop(i));
            if (served < 0) return result;
            foreach (int step in new[] { 1, count - 1 })
                for (int i = 1, k = (served + step) % count; i < count; i++, k = (k + step) % count)
                {
                    if (closed(k)) result.Add(k);
                    else if (stop(k)) break;
                }
            return result;
        }

        private void DropOff(Entity bus)
        {
            var em = EntityManager;
            var route = em.GetComponentData<CurrentRoute>(bus).m_Route;
            if (!em.TryGetComponent<Waypoint>(em.GetComponentData<Target>(bus).m_Target, out var at) || !em.HasBuffer<RouteWaypoint>(route)) return;
            m_Failed.TryGetValue(bus, out var failed);
            var waypoints = em.GetBuffer<RouteWaypoint>(route, true);
            var skipped = new HashSet<Entity>();
            foreach (int i in Dropped(at.m_Index, waypoints.Length,
                i => Blocked(waypoints[i].m_Waypoint) || failed != null && failed.Contains(waypoints[i].m_Waypoint),
                i => em.HasComponent<Connected>(waypoints[i].m_Waypoint))) skipped.Add(waypoints[i].m_Waypoint);
            if (skipped.Count == 0) return;
            foreach (var p in Riders(em, bus))
            {
                // Path of a rider: [index] where they got on, [index + 1] the waypoint they get off at.
                var path = em.GetBuffer<Game.Pathfind.PathElement>(p, true);
                int off = em.GetComponentData<Game.Pathfind.PathOwner>(p).m_ElementIndex + 1;
                if (off < path.Length && skipped.Contains(path[off].m_Target)) Walk(em, p, false);
            }
        }

        /// <summary>Seated passengers of the bus and its trailer. Group members are left out: vanilla lets them follow their leader.</summary>
        public static List<Entity> Riders(EntityManager em, Entity bus)
        {
            var result = new List<Entity>();
            void Add(Entity part)
            {
                if (!em.HasBuffer<Passenger>(part)) return;
                foreach (var p in em.GetBuffer<Passenger>(part, true))
                {
                    var c = p.m_Passenger;
                    if (em.TryGetComponent<CurrentVehicle>(c, out var cv) && (cv.m_Flags & (CreatureVehicleFlags.Ready | CreatureVehicleFlags.Exiting)) == CreatureVehicleFlags.Ready
                        && em.HasComponent<Resident>(c) && !em.HasComponent<GroupMember>(c) && !em.HasComponent<Deleted>(c)
                        && em.HasComponent<Game.Pathfind.PathOwner>(c) && em.HasBuffer<Game.Pathfind.PathElement>(c)) result.Add(c);
                }
            }
            Add(bus);
            if (em.HasBuffer<LayoutElement>(bus))
                foreach (var part in em.GetBuffer<LayoutElement>(bus, true)) if (part.m_Vehicle != bus) Add(part.m_Vehicle);
            return result;
        }

        /// <summary>
        /// The rider walks the rest of the trip. Without a path vanilla presses the stop button for them, lets them off at
        /// the next stop served and plans a new way from there; without taxi and transit, else they board the same bus again.
        /// <paramref name="here"/>: the bus is parked, get off now (same steps as vanilla for a wrecked vehicle).
        /// </summary>
        public static void Walk(EntityManager em, Entity rider, bool here)
        {
            var r = em.GetComponentData<Resident>(rider);
            if ((r.m_Flags & ResidentFlags.Disembarking) != 0) return;
            r.m_Flags |= ResidentFlags.IgnoreTransport | ResidentFlags.IgnoreTaxi;
            if (here) r.m_Flags |= ResidentFlags.Disembarking;
            em.SetComponentData(rider, r);
            em.GetBuffer<Game.Pathfind.PathElement>(rider).Clear();
            var po = em.GetComponentData<Game.Pathfind.PathOwner>(rider);
            po.m_ElementIndex = 0;
            if (here) po.m_State = po.m_State & ~Game.Pathfind.PathFlags.Failed | Game.Pathfind.PathFlags.Obsolete;
            em.SetComponentData(rider, po);
            Log.Debug($"rider={rider.Index} stop closed, {(here ? "leaves the parked bus" : "gets off at the next stop")} and walks");
        }

        public static void SelfCheck()
        {
            bool[] c = { false, true, true, false };
            if (NextOpen(0, 4, i => c[i]) != 3 || NextOpen(3, 4, i => c[i]) != 0 || NextOpen(1, 4, i => i != 1) != 1
                || NextOpen(2, 4, _ => true) != -1) throw new Exception("bus closure: next open stop");
            // Stops 0-5, 2 and 3 closed: riders for them get off at 1 (before) or, already past it, at 4; not at 5.
            bool Closed(int i) => i == 2 || i == 3;
            if (!Dropped(1, 6, Closed, _ => true).SetEquals(new[] { 2, 3 }) || !Dropped(4, 6, Closed, _ => true).SetEquals(new[] { 2, 3 })
                || Dropped(5, 6, Closed, _ => true).Count != 0 || !Dropped(0, 6, Closed, i => i != 0 && i != 1).SetEquals(new[] { 2, 3 })
                || Dropped(0, 6, _ => true, _ => true).Count != 0) throw new Exception("bus closure: riders of skipped stops");
        }

        private bool OnClosed(Entity lane) => OnClosed(EntityManager, lane);
        public static bool OnClosed(EntityManager em, Entity lane) =>
            (em.HasComponent<CarLane>(lane) || em.HasComponent<Game.Net.TrackLane>(lane)) && em.TryGetComponent<Owner>(lane, out var o) && FireAlarmSystem.ClosedEdges.Contains(o.m_Owner);

        private bool Blocked(Entity waypoint) =>
            EntityManager.TryGetComponent<RouteLane>(waypoint, out var r) && (OnClosed(r.m_StartLane) || OnClosed(r.m_EndLane));

        /// <summary>The way ahead (at most <paramref name="steps"/> path elements) enters a closed street. A bus already
        /// inside may drive out: closed lanes up to the first open street do not count.</summary>
        private bool Through(Entity bus, CarCurrentLane current, Game.Pathfind.PathOwner po, int steps)
        {
            var em = EntityManager;
            bool inside = OnClosed(current.m_Lane), found = false;
            void Look(Entity lane)
            {
                if (OnClosed(lane)) found |= !inside;
                else if (em.TryGetComponent<Owner>(lane, out var o) && em.HasComponent<Edge>(o.m_Owner)) inside = false;
            }
            if (em.HasBuffer<CarNavigationLane>(bus))
                foreach (var nl in em.GetBuffer<CarNavigationLane>(bus, true)) Look(nl.m_Lane);
            if (em.HasBuffer<Game.Pathfind.PathElement>(bus))
            {
                var path = em.GetBuffer<Game.Pathfind.PathElement>(bus, true);
                for (int i = po.m_ElementIndex; i < path.Length && i - po.m_ElementIndex < steps && !found; i++) Look(path[i].m_Target);
            }
            return found;
        }

        private void Skip(Entity bus, Entity from, Entity to)
        {
            var em = EntityManager;
            // A bus testing the stop it now skips would keep it reserved for the others.
            if (em.TryGetComponent<Connected>(from, out var stop) && em.TryGetComponent<BoardingVehicle>(stop.m_Connected, out var bv) && bv.m_Testing == bus)
            {
                bv.m_Testing = Entity.Null;
                em.SetComponentData(stop.m_Connected, bv);
            }
            var pt = em.GetComponentData<PublicTransport>(bus);
            pt.m_State &= ~(PublicTransportFlags.Arriving | PublicTransportFlags.Testing | PublicTransportFlags.RequireStop | PublicTransportFlags.RouteSource);
            em.SetComponentData(bus, pt);
            // No end of path left at the old stop: the bus would "arrive" there while the new path is still being searched.
            var lane = em.GetComponentData<CarCurrentLane>(bus);
            lane.m_LaneFlags &= ~Game.Vehicles.CarLaneFlags.EndOfPath;
            em.SetComponentData(bus, lane);
            if (em.HasBuffer<CarNavigationLane>(bus))
            {
                var nav = em.GetBuffer<CarNavigationLane>(bus);
                for (int i = 0; i < nav.Length; i++)
                {
                    var n = nav[i];
                    n.m_Flags &= ~Game.Vehicles.CarLaneFlags.EndOfPath;
                    nav[i] = n;
                }
            }
            VehicleOps.Retarget(em, bus, to);
            Log.Info($"bus={bus.Index} street closed, skips waypoint={from.Index} next={to.Index}");
        }

        /// <summary>No stop left: wait on the street in front of the closure (never inside a junction or the closure).</summary>
        private void Park(Entity bus, CarCurrentLane lane, Game.Pathfind.PathOwner po)
        {
            var em = EntityManager;
            if (OnClosed(lane.m_Lane) || !em.TryGetComponent<Owner>(lane.m_Lane, out var o) || !em.HasComponent<Edge>(o.m_Owner)
                || !Through(bus, lane, po, Lookahead)) return;
            ResponderDispatchSystem.HoldVehicle(em, bus, HoldCap);
            if (!em.HasComponent<TripSource>(bus)) return;
            Held.Add(bus);
            Log.Info($"bus={bus.Index} no reachable stop, waits before the closed street");
        }
    }

    /// <summary>"Streckensperre": the parts of bus lines on closed streets, yellow with black stripes, while the transit
    /// lines are on screen (transport view, or a line, bus or stop selected).</summary>
    public partial class BusClosureOverlaySystem : GameSystemBase
    {
        private Game.Rendering.OverlayRenderSystem m_Overlay;
        private Game.UI.InGame.SelectedInfoUISystem m_Selected;
        private ToolSystem m_Tools;
        private EntityQuery m_Lines;
        private readonly List<(Bezier4x3 curve, float length)> m_Bands = new List<(Bezier4x3, float)>(); // one per closed street segment, along its middle
        private float m_Width;
        private readonly HashSet<Entity> m_Segments = new HashSet<Entity>(); // line segments that lead through a closed street
        private int m_Seen;
        private (Entity route, int version, int tramPlan) m_DiagramKey;
        private string m_Diagram = "";

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Overlay = World.GetOrCreateSystemManaged<Game.Rendering.OverlayRenderSystem>();
            m_Selected = World.GetOrCreateSystemManaged<Game.UI.InGame.SelectedInfoUISystem>();
            m_Tools = World.GetOrCreateSystemManaged<ToolSystem>();
            m_Lines = GetEntityQuery(ComponentType.ReadOnly<TransportLine>(), ComponentType.ReadOnly<RouteSegment>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            Refresh();
            if (m_Bands.Count == 0 || !LinesShown()) return;
            var buffer = m_Overlay.GetBuffer(out var deps);
            deps.Complete();
            var yellow = new UnityEngine.Color(1f, 0.8f, 0f, 1f);
            var black = new UnityEngine.Color(0.05f, 0.05f, 0.05f, 1f);
            foreach (var (c, length) in m_Bands)
            {
                float dash = length / (2 * math.max(1, (int)math.round(length / (2 * Dash)))); // whole stripes: no cut one where segments meet
                buffer.DrawCurve(yellow, c, m_Width);
                buffer.DrawDashedCurve(black, c, m_Width - 2 * Rim, dash, dash);
            }
            m_Overlay.AddBufferWriter(default);
        }

        private const float Dash = 5f, Rim = 0.6f; // m: stripe length, yellow edge beside the black stripes

        /// <summary>Once per closure change: the lines' way as it was when the street closed.</summary>
        private void Refresh()
        {
            if (m_Seen == FireAlarmSystem.ClosureVersion) return;
            m_Seen = FireAlarmSystem.ClosureVersion;
            m_Bands.Clear(); m_Segments.Clear();
            if (FireAlarmSystem.ClosedEdges.Count == 0) return;
            var em = EntityManager;
            var streets = new HashSet<Entity>();
            float reach = 0f; // furthest bus lane from the middle of its street: the band covers the line in both directions
            using var lines = m_Lines.ToEntityArray(Allocator.Temp);
            foreach (var line in lines)
            {
                var prefab = em.GetComponentData<PrefabRef>(line).m_Prefab;
                if (!em.TryGetComponent<TransportLineData>(prefab, out var data) || data.m_TransportType != TransportType.Bus && data.m_TransportType != TransportType.Tram) continue;
                foreach (var s in em.GetBuffer<RouteSegment>(line, true))
                {
                    if (!em.HasBuffer<Game.Pathfind.PathElement>(s.m_Segment)) continue;
                    foreach (var p in em.GetBuffer<Game.Pathfind.PathElement>(s.m_Segment, true))
                    {
                        if (!em.HasComponent<CarLane>(p.m_Target) && !em.HasComponent<Game.Net.TrackLane>(p.m_Target) || !em.TryGetComponent<Owner>(p.m_Target, out var o) || !FireAlarmSystem.ClosedEdges.Contains(o.m_Owner)
                            || !em.TryGetComponent<Curve>(p.m_Target, out var lane) || !em.TryGetComponent<Curve>(o.m_Owner, out var street)) continue;
                        m_Segments.Add(s.m_Segment);
                        streets.Add(o.m_Owner);
                        reach = math.max(reach, MathUtils.Distance(street.m_Bezier.xz, MathUtils.Position(lane.m_Bezier, 0.5f).xz, out _));
                    }
                }
            }
            m_Width = 2f * math.min(reach + 1.8f, 6f);
            foreach (var e in streets)
            {
                var curve = em.GetComponentData<Curve>(e).m_Bezier;
                var ends = em.GetComponentData<Edge>(e);
                var range = new float2(0f, 1f);
                float from = 1f, to = 0f; // where the lanes begin and end: the band stops short of a crossing
                foreach (var (_, lane) in Cordon.MainLanes(em, e))
                    foreach (var p in new[] { lane.m_Bezier.a, lane.m_Bezier.d })
                    {
                        MathUtils.Distance(curve.xz, p.xz, out float t);
                        from = math.min(from, t); to = math.max(to, t);
                    }
                if (to > from)
                {
                    if (Crossing(ends.m_Start)) range.x = from;
                    if (Crossing(ends.m_End)) range.y = to;
                }
                var band = MathUtils.Cut(curve, range);
                m_Bands.Add((band, MathUtils.Length(band)));
            }
            Log.Info($"bus closure: striped streets={m_Bands.Count} line_segments={m_Segments.Count} width={m_Width:0.0}m");
        }

        private bool Crossing(Entity node) => EntityManager.HasBuffer<ConnectedEdge>(node) && EntityManager.GetBuffer<ConnectedEdge>(node, true).Length > 2;

        /// <summary>
        /// Closed parts of the selected line for the line overview (line-closure.tsx): "start,end;start,end", 0-1 along the
        /// line, from the last stop served before the closure to the first one after it. Same positions as vanilla's
        /// LineVisualizerSection. Empty: nothing closed.
        /// </summary>
        public string Diagram()
        {
            Refresh();
            var key = (m_Selected.selectedRoute, m_Seen, TramClosureSystem.PlanVersion);
            if (key == m_DiagramKey) return m_Diagram;
            m_DiagramKey = key;
            return m_Diagram = Ranges(m_Selected.selectedRoute);
        }

        private string Ranges(Entity route)
        {
            var em = EntityManager;
            if (m_Segments.Count == 0 || route == Entity.Null || !em.Exists(route) || !em.HasBuffer<RouteSegment>(route) || !em.HasBuffer<RouteWaypoint>(route)) return "";
            var segments = em.GetBuffer<RouteSegment>(route, true);
            var waypoints = em.GetBuffer<RouteWaypoint>(route, true);
            int n = segments.Length;
            if (n == 0 || waypoints.Length != n) return "";
            var start = new float[n + 1];
            var hit = new bool[n];
            var served = new bool[n]; // waypoint is a stop buses still serve
            for (int i = 0; i < n; i++)
            {
                start[i + 1] = start[i] + SegmentLength(waypoints[i].m_Waypoint, waypoints[(i + 1) % n].m_Waypoint, segments[i].m_Segment);
                hit[i] = m_Segments.Contains(segments[i].m_Segment);
                served[i] = em.HasComponent<Connected>(waypoints[i].m_Waypoint) && !Blocked(waypoints[i].m_Waypoint) && !TramClosureSystem.PassedOver.Contains(waypoints[i].m_Waypoint);
            }
            float total = start[n];
            if (total <= 0f) return "";
            var closed = Widen(hit, served);
            bool mirrored = !World.GetOrCreateSystemManaged<Game.City.CityConfigurationSystem>().leftHandTraffic; // vanilla turns the overview around for right-hand traffic
            var parts = new List<string>();
            for (int i = 0; i < n; i++)
            {
                if (!closed[i] || i > 0 && closed[i - 1]) continue;
                int j = i;
                while (j + 1 < n && closed[j + 1]) j++;
                float a = start[i] / total, b = start[j + 1] / total;
                if (mirrored) (a, b) = (1f - b, 1f - a);
                parts.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.####},{1:0.####}", a, b));
            }
            return string.Join(";", parts);
        }

        /// <summary>Segment i runs from waypoint i to i + 1. Every closed segment grows both ways up to a stop still served.</summary>
        private static bool[] Widen(bool[] hit, bool[] served)
        {
            int n = hit.Length;
            var result = (bool[])hit.Clone();
            for (int i = 0; i < n; i++)
            {
                if (!hit[i]) continue;
                for (int k = i, left = n; left-- > 0 && !served[k];) { k = (k + n - 1) % n; result[k] = true; }
                for (int k = (i + 1) % n, left = n; left-- > 0 && !served[k]; k = (k + 1) % n) result[k] = true;
            }
            return result;
        }

        public static void SelfCheck()
        {
            // Stops 0-4, stop 2 closed: closed from stop 1 to stop 3. Round the end of the line: stop 0 closed, from 4 to 1.
            string Run(string hit, string served) => string.Concat(Array.ConvertAll(
                Widen(Array.ConvertAll(hit.ToCharArray(), c => c == '1'), Array.ConvertAll(served.ToCharArray(), c => c == '1')), x => x ? "1" : "0"));
            if (Run("01000", "11011") != "01100" || Run("00001", "01111") != "10001" || Run("01000", "11111") != "01000" || Run("01000", "00000") != "11111")
                throw new Exception("bus closure: closed part of the line overview");
        }

        /// <summary>Same as vanilla LineVisualizerSection.GetSegmentLength.</summary>
        private float SegmentLength(Entity from, Entity to, Entity segment)
        {
            var em = EntityManager;
            if (em.TryGetComponent<Game.Pathfind.PathInformation>(segment, out var info) && info.m_Destination != Entity.Null)
            {
                float length = info.m_Distance;
                if (em.TryGetComponent<RouteLane>(to, out var r) && em.TryGetComponent<Curve>(r.m_StartLane, out var a) && em.TryGetComponent<Curve>(r.m_EndLane, out var b))
                    length += math.distance(MathUtils.Position(a.m_Bezier, r.m_StartCurvePos), MathUtils.Position(b.m_Bezier, r.m_EndCurvePos));
                return length;
            }
            return em.TryGetComponent<Position>(from, out var p) && em.TryGetComponent<Position>(to, out var q) ? math.distance(p.m_Position, q.m_Position) : 0f;
        }

        private bool OnClosed(Entity lane) => BusClosureSystem.OnClosed(EntityManager, lane);
        private bool Blocked(Entity waypoint) => EntityManager.TryGetComponent<RouteLane>(waypoint, out var r) && (OnClosed(r.m_StartLane) || OnClosed(r.m_EndLane));

        private bool LinesShown()
        {
            var view = m_Tools.activeInfoview;
            if (view != null && view.name.Contains("Transport")) return true;
            var em = EntityManager;
            var sel = m_Selected.selectedEntity;
            return sel != Entity.Null && em.Exists(sel)
                && (em.HasComponent<TransportLine>(sel) || em.HasComponent<CurrentRoute>(sel) && em.HasComponent<PublicTransport>(sel) || em.HasComponent<Game.Routes.TransportStop>(sel));
        }
    }
}
