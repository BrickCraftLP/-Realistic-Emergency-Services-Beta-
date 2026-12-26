using Colossal.Entities;
using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using Game;
using Game.Common;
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
using PathElement = Game.Pathfind.PathElement;
using PathFlags = Game.Pathfind.PathFlags;
using PathNode = Game.Pathfind.PathNode;
using PathOwner = Game.Pathfind.PathOwner;
using PublicTransport = Game.Vehicles.PublicTransport;
using TrackLane = Game.Net.TrackLane;
using TrackLaneFlags = Game.Net.TrackLaneFlags;

namespace RealisticEMS
{
    /// <summary>One-way tram track opened both ways by us (saved, so it is one-way again after a load too).</summary>
    public struct TramReversible : IComponentData, ISerializable
    {
        public byte m_Version;
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter => writer.Write(m_Version);
        public void Deserialize<TReader>(TReader reader) where TReader : IReader => reader.Read(out m_Version);
    }

    /// <summary>
    /// Tram lines cut by a police closure run as two halves: at the last stop before it that qualifies, a tram changes ends
    /// and drives back to the first stop of its own half. A stop qualifies if the tram is back on a track in its proper
    /// direction after less than MaxWrongWay metres against the traffic (to the next switch); others count as closed.
    /// The tram is only given another stop as target: vanilla searches from both ends and changes ends itself. The bit it
    /// drives the wrong way is made two-way for that time, vanilla keeps other trams off two-way track in use.
    /// A half without a qualifying stop, or a line cut in one direction only: its trams wait before the closure.
    /// </summary>
    public partial class TramClosureSystem : GameSystemBase
    {
        private const float MaxWrongWay = 80f; // m against the traffic
        private const float MaxSearch = 400f; // m driven in all, wrong way or not
        private const float Clearance = 40f; // m of track behind the switch kept free of following trams
        private const float None = float.MaxValue;

        private struct Track { public Entity Lane, Road; public PathNode Start, End; public float Length; public float2 DirStart, DirEnd; public bool Twoway; }

        /// <summary>A point on the way back; Lane: the track that led here (null: driven on to a switch in the proper direction).</summary>
        private class Step { public PathNode Node; public float2 Heading; public float Wrong, Driven; public Track? Lane; public Step From; }

        private EntityQuery m_Lines, m_Tracks;
        private Game.UI.NameSystem m_Names;
        private EntityQuery m_Trams, m_Reversible;
        private bool m_Listed;
        private int m_Seen;
        private uint m_Frame;

        /// <summary>One side of the closure on one line.</summary>
        private class Half
        {
            public int Terminus; // waypoint index of the stop trams turn at
            public readonly List<int> Back = new List<int>(); // where to from there: open stops from the start of this half
            public readonly HashSet<Entity> Own = new HashSet<Entity>(); // its waypoints: riders for any other get off at the terminus
        }
        private readonly Dictionary<Entity, List<Half>> m_Plan = new Dictionary<Entity, List<Half>>(); // cut line -> halves that can turn
        private readonly HashSet<Entity> m_Opened = new HashSet<Entity>(); // tracks open both ways for the current plan
        private readonly Dictionary<Entity, (Half half, int next)> m_Turning = new Dictionary<Entity, (Half, int)>(); // tram looking for its way back -> next entry of Back to try
        private readonly HashSet<Entity> m_Leaving = new HashSet<Entity>(); // on its way back, still on opened track
        private readonly HashSet<Entity> m_NoWay = new HashSet<Entity>(); // found no way back: waits
        /// <summary>Open stops between a terminus and the closure: closed for this line (line overview). Version: changes with it.</summary>
        public static readonly HashSet<Entity> PassedOver = new HashSet<Entity>();
        public static int PlanVersion { get; private set; }

        public override int GetUpdateInterval(SystemUpdatePhase phase) => 1; // must see a tram's new path before vanilla's AI does

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Names = World.GetOrCreateSystemManaged<Game.UI.NameSystem>();
            m_Lines = GetEntityQuery(ComponentType.ReadOnly<TransportLine>(), ComponentType.ReadOnly<RouteWaypoint>(), ComponentType.ReadOnly<RouteSegment>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Trams = TramQuery();
            m_Reversible = GetEntityQuery(ComponentType.ReadOnly<TramReversible>(), ComponentType.ReadWrite<TrackLane>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Tracks = GetEntityQuery(ComponentType.ReadOnly<TrackLane>(), ComponentType.ReadOnly<Lane>(), ComponentType.ReadOnly<Curve>(), ComponentType.ReadOnly<Owner>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        }

        /// <summary>Trams on their way: line trams that are neither parked nor still inside the depot.</summary>
        private EntityQuery TramQuery() => GetEntityQuery(ComponentType.ReadOnly<Train>(), ComponentType.ReadOnly<PublicTransport>(), ComponentType.ReadOnly<CurrentRoute>(),
            ComponentType.ReadOnly<Target>(), ComponentType.ReadOnly<PathOwner>(), ComponentType.ReadOnly<PathElement>(), ComponentType.ReadOnly<LayoutElement>(), ComponentType.ReadOnly<TrainNavigationLane>(),
            ComponentType.Exclude<Game.Objects.TripSource>(), ComponentType.Exclude<ParkedTrain>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());

        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            m_Listed = false; m_Seen = -1; // plan again: the save may hold opened track
            m_Plan.Clear(); m_Opened.Clear(); m_Turning.Clear(); m_Leaving.Clear(); m_NoWay.Clear(); PassedOver.Clear();
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            m_Frame++;
            if (!m_Listed || m_Seen != FireAlarmSystem.ClosureVersion) Plan();
            if ((m_Frame & 63) == 0 && !m_Reversible.IsEmptyIgnoreFilter) CloseUnused();
            if (m_Plan.Count > 0) Drive();
        }

        private void Plan()
        {
            m_Seen = FireAlarmSystem.ClosureVersion;
            m_Plan.Clear(); m_Opened.Clear(); m_Turning.Clear(); m_Leaving.Clear(); m_NoWay.Clear(); PassedOver.Clear();
            PlanVersion++;
            bool list = !m_Listed, closure = FireAlarmSystem.ClosedEdges.Count > 0;
            m_Listed = true;
            if (!list && !closure) return;

            var em = EntityManager;
            var lines = new List<Entity>();
            using (var all = m_Lines.ToEntityArray(Allocator.Temp))
                foreach (var l in all)
                    if (em.TryGetComponent<TransportLineData>(em.GetComponentData<PrefabRef>(l).m_Prefab, out var d) && d.m_TransportType == TransportType.Tram) lines.Add(l);
            if (lines.Count == 0) { if (list) Log.Info("tram closure: no tram lines"); return; }

            var graph = Graph();
            if (list) ListStops(lines, graph);
            if (closure) foreach (var line in lines) Split(line, graph);
            foreach (var lane in m_Opened) SetTwoway(lane, true);
        }

        // ---- Trams ----

        private void Drive()
        {
            var em = EntityManager;
            using var trams = m_Trams.ToEntityArray(Allocator.Temp);
            foreach (var tram in trams)
            {
                var route = em.GetComponentData<CurrentRoute>(tram).m_Route;
                if (!m_Plan.TryGetValue(route, out var halves)) continue;
                const PublicTransportFlags Off = PublicTransportFlags.Returning | PublicTransportFlags.DummyTraffic | PublicTransportFlags.Evacuating | PublicTransportFlags.PrisonerTransport;
                var pt = em.GetComponentData<PublicTransport>(tram);
                var layout = em.GetBuffer<LayoutElement>(tram, true);
                if ((pt.m_State & Off) != 0 || layout.Length == 0 || !em.HasComponent<TrainCurrentLane>(layout[0].m_Vehicle)) { m_Turning.Remove(tram); continue; }
                var front = em.GetComponentData<TrainCurrentLane>(layout[0].m_Vehicle);
                var rear = em.TryGetComponent<TrainCurrentLane>(layout[layout.Length - 1].m_Vehicle, out var last) ? last : front;
                if (m_Leaving.Contains(tram) && !m_Opened.Contains(front.m_Front.m_Lane) && !m_Opened.Contains(rear.m_Rear.m_Lane)) m_Leaving.Remove(tram);

                if (m_Turning.TryGetValue(tram, out var turn)) { Turn(tram, route, turn.half, turn.next); continue; }
                bool boarding = (pt.m_State & PublicTransportFlags.Boarding) != 0;
                if (em.TryGetComponent<Waypoint>(em.GetComponentData<Target>(tram).m_Target, out var at) && em.HasBuffer<RouteWaypoint>(route) && !m_NoWay.Contains(tram))
                {
                    int count = em.GetBuffer<RouteWaypoint>(route, true).Length;
                    foreach (var h in halves)
                    {
                        if (at.m_Index == h.Terminus)
                        {
                            if ((m_Frame & 15) == 0) DropOff(tram, h);
                            // Two trams nose to nose: this one had already followed into the opened track, so it goes back first.
                            if (!boarding && m_Opened.Contains(front.m_Front.m_Lane) && m_Leaving.Count > 0 && !m_Leaving.Contains(tram) && BlocksLeaving(tram)) Begin(tram, h);
                        }
                        else if (!boarding && at.m_Index == (h.Terminus + 1) % count && AtStop(route, h.Terminus, front, rear)) Begin(tram, h);
                    }
                    if (m_Turning.ContainsKey(tram)) continue;
                }
                if (!boarding && ClosureAhead(tram, layout[0].m_Vehicle, front)) TramYieldSystem.Hold(em, tram);
            }
        }

        private void Begin(Entity tram, Half h)
        {
            m_Turning[tram] = (h, 0);
            TramYieldSystem.Hold(EntityManager, tram);
        }

        /// <summary>
        /// Next step of a tram looking for its way back. Only between two path searches, never while one is running:
        /// a finished path that leads through the closure (or none) is thrown away before vanilla's AI uses it.
        /// </summary>
        private void Turn(Entity tram, Entity route, Half h, int next)
        {
            var em = EntityManager;
            var po = em.GetComponentData<PathOwner>(tram);
            TramYieldSystem.Hold(em, tram);
            if ((po.m_State & PathFlags.Pending) != 0) return;
            if (next > 0)
            {
                if ((po.m_State & PathFlags.Obsolete) != 0) return; // vanilla starts the search on its next turn
                if ((po.m_State & PathFlags.Failed) == 0 && !ThroughClosure(tram, po))
                {
                    m_Turning.Remove(tram);
                    m_Leaving.Add(tram);
                    Log.Info($"tram={tram.Index} turns at stop={h.Terminus}, next stop={h.Back[next - 1]}");
                    return;
                }
            }
            var waypoints = em.GetBuffer<RouteWaypoint>(route, true);
            bool none = next >= h.Back.Count;
            int to = none ? (h.Terminus + 1) % waypoints.Length : h.Back[next];
            var target = waypoints[to].m_Waypoint;
            em.GetBuffer<PathElement>(tram).Clear();
            po.m_ElementIndex = 0;
            po.m_State &= ~(PathFlags.Failed | PathFlags.Updated | PathFlags.Append | PathFlags.Stuck);
            em.SetComponentData(tram, po);
            var pt = em.GetComponentData<PublicTransport>(tram);
            pt.m_State &= ~PublicTransportFlags.Arriving;
            em.SetComponentData(tram, pt);
            // Its path has not ended here any more: vanilla would open the doors for the new stop at this one.
            var lead = em.GetBuffer<LayoutElement>(tram, true)[0].m_Vehicle;
            var lane = em.GetComponentData<TrainCurrentLane>(lead);
            lane.m_Front.m_LaneFlags &= ~(TrainLaneFlags.EndOfPath | TrainLaneFlags.Return);
            em.SetComponentData(lead, lane);
            VehicleOps.Retarget(em, tram, target);
            if (!none) { m_Turning[tram] = (h, next + 1); return; }
            m_Turning.Remove(tram);
            m_NoWay.Add(tram);
            Log.Warn($"tram={tram.Index} found no way back from stop={h.Terminus}, waits before the closure");
        }

        private bool ThroughClosure(Entity tram, PathOwner po)
        {
            var path = EntityManager.GetBuffer<PathElement>(tram, true);
            if (path.Length <= po.m_ElementIndex) return true; // no path at all
            for (int i = po.m_ElementIndex; i < path.Length; i++) if (OnClosed(path[i].m_Target)) return true;
            return false;
        }

        private bool AtStop(Entity route, int index, TrainCurrentLane front, TrainCurrentLane rear)
        {
            var em = EntityManager;
            if (!em.TryGetComponent<RouteLane>(em.GetBuffer<RouteWaypoint>(route, true)[index].m_Waypoint, out var r)) return false;
            bool On(Entity lane) => lane == r.m_StartLane || lane == r.m_EndLane;
            return On(front.m_Front.m_Lane) || On(front.m_Rear.m_Lane) || On(rear.m_Rear.m_Lane);
        }

        /// <summary>A tram on its way back has this one in front of it.</summary>
        private bool BlocksLeaving(Entity tram)
        {
            var em = EntityManager;
            foreach (var other in m_Leaving)
                if (em.TryGetComponent<Blocker>(other, out var b) && b.m_Blocker != Entity.Null
                    && (b.m_Blocker == tram || em.TryGetComponent<Controller>(b.m_Blocker, out var c) && c.m_Controller == tram)) return true;
            return false;
        }

        /// <summary>The next street is closed and the tram has to brake now to stop before the crossing.</summary>
        private bool ClosureAhead(Entity tram, Entity lead, TrainCurrentLane front)
        {
            var em = EntityManager;
            var own = front.m_Front.m_Lane;
            if (OnClosed(own) || !OnStreet(own) || !em.TryGetComponent<Curve>(own, out var curve)) return false;
            foreach (var n in em.GetBuffer<TrainNavigationLane>(tram, true))
            {
                if (n.m_Lane == own || !OnStreet(n.m_Lane)) continue;
                if (!OnClosed(n.m_Lane)) return false;
                float speed = em.TryGetComponent<TrainNavigation>(lead, out var nav) ? math.max(0f, nav.m_Speed) : 0f;
                float left = math.abs(front.m_Front.m_CurvePosition.w - front.m_Front.m_CurvePosition.y) * curve.m_Length;
                return left < speed * speed / (2f * TramYieldSystem.Braking(em, lead)) + 8f;
            }
            return false;
        }

        private bool OnStreet(Entity lane) => EntityManager.TryGetComponent<Owner>(lane, out var o) && EntityManager.HasComponent<Edge>(o.m_Owner);

        /// <summary>Riders whose stop is not on this half get off at the terminus and walk (as with the buses).</summary>
        private void DropOff(Entity tram, Half h)
        {
            var em = EntityManager;
            foreach (var p in BusClosureSystem.Riders(em, tram))
            {
                var path = em.GetBuffer<PathElement>(p, true);
                int off = em.GetComponentData<PathOwner>(p).m_ElementIndex + 1;
                if (off < path.Length && em.HasComponent<Waypoint>(path[off].m_Target) && !h.Own.Contains(path[off].m_Target)) BusClosureSystem.Walk(em, p, false);
            }
        }

        // ---- Track open both ways ----

        private void SetTwoway(Entity lane, bool on)
        {
            var em = EntityManager;
            if (!em.Exists(lane) || !em.HasComponent<TrackLane>(lane) || em.HasComponent<TramReversible>(lane) == on) return;
            var t = em.GetComponentData<TrackLane>(lane);
            t.m_Flags = on ? t.m_Flags | TrackLaneFlags.Twoway : t.m_Flags & ~TrackLaneFlags.Twoway;
            em.SetComponentData(lane, t);
            if (on) em.AddComponent<TramReversible>(lane); else em.RemoveComponent<TramReversible>(lane);
            if (!em.HasComponent<Game.Common.PathfindUpdated>(lane)) em.AddComponent<Game.Common.PathfindUpdated>(lane); // tells the pathfinder
        }

        /// <summary>Opened track the current plan does not need: one-way again as soon as no tram stands on it or still has it ahead.</summary>
        private void CloseUnused()
        {
            var em = EntityManager;
            using var lanes = m_Reversible.ToEntityArray(Allocator.Temp);
            HashSet<Entity> ahead = null;
            foreach (var lane in lanes)
            {
                if (m_Opened.Contains(lane) || em.HasBuffer<LaneObject>(lane) && em.GetBuffer<LaneObject>(lane, true).Length > 0) continue;
                if (ahead == null)
                {
                    ahead = new HashSet<Entity>();
                    using var trams = m_Trams.ToEntityArray(Allocator.Temp);
                    foreach (var tram in trams)
                    {
                        foreach (var n in em.GetBuffer<TrainNavigationLane>(tram, true)) if (n.m_CurvePosition.y < n.m_CurvePosition.x) ahead.Add(n.m_Lane);
                        var path = em.GetBuffer<PathElement>(tram, true);
                        for (int i = em.GetComponentData<PathOwner>(tram).m_ElementIndex; i < path.Length; i++) if (path[i].m_TargetDelta.y < path[i].m_TargetDelta.x) ahead.Add(path[i].m_Target);
                    }
                }
                if (ahead.Contains(lane)) continue;
                SetTwoway(lane, false);
                Log.Info($"tram closure: track={lane.Index} one-way again");
            }
        }

        // ---- Plan ----

        private void ListStops(List<Entity> lines, Dictionary<PathNode, List<(Track track, bool atStart)>> graph)
        {
            var em = EntityManager;
            int good = 0, all = 0;
            foreach (var line in lines)
                foreach (var w in em.GetBuffer<RouteWaypoint>(line, true).ToNativeArray(Allocator.Temp))
                {
                    if (!em.HasComponent<Connected>(w.m_Waypoint)) continue;
                    float d = WrongWay(w.m_Waypoint, graph, null);
                    all++; if (d < MaxWrongWay) good++;
                    Log.Info($"tram closure: line={Name(line)} stop={StopName(w.m_Waypoint)} waypoint={w.m_Waypoint.Index} {Result(d)}");
                }
            Log.Info($"tram closure: {good} of {all} stops can be a terminus (less than {MaxWrongWay:0} m wrong way), lines={lines.Count}");
        }

        private void Split(Entity line, Dictionary<PathNode, List<(Track track, bool atStart)>> graph)
        {
            var em = EntityManager;
            using var waypoints = em.GetBuffer<RouteWaypoint>(line, true).ToNativeArray(Allocator.Temp);
            using var segments = em.GetBuffer<RouteSegment>(line, true).ToNativeArray(Allocator.Temp);
            int n = waypoints.Length;
            if (n == 0 || segments.Length != n) return;
            var cut = new bool[n]; var open = new bool[n]; var turn = new bool[n];
            bool any = false;
            for (int i = 0; i < n; i++)
            {
                var w = waypoints[i].m_Waypoint;
                if (em.HasBuffer<Game.Pathfind.PathElement>(segments[i].m_Segment))
                    foreach (var p in em.GetBuffer<Game.Pathfind.PathElement>(segments[i].m_Segment, true)) cut[i] |= OnClosed(p.m_Target);
                any |= cut[i];
                open[i] = em.HasComponent<Connected>(w) && em.TryGetComponent<RouteLane>(w, out var r) && !OnClosed(r.m_StartLane) && !OnClosed(r.m_EndLane);
                turn[i] = open[i] && WrongWay(w, graph, null) < MaxWrongWay;
            }
            if (!any) return;
            var halves = m_Plan[line] = new List<Half>();
            var ends = new HashSet<int>();
            bool stuck = false;
            for (int i = 0; i < n; i++)
            {
                if (!cut[i]) continue;
                int t = Terminus(i, cut, open, turn);
                if (t < 0) stuck = true; else ends.Add(t);
            }
            var names = new List<string>();
            foreach (int t in ends) names.Add($"{StopName(waypoints[t].m_Waypoint)} waypoint={waypoints[t].m_Waypoint.Index} ({Result(WrongWay(waypoints[t].m_Waypoint, graph, null))})");
            Log.Info($"tram closure: closure cuts line={Name(line)} termini={(names.Count == 0 ? "none" : string.Join(" | ", names))}"
                + (stuck ? ", one side has no qualifying stop: trams there wait" : ends.Count < 2 ? ", cut in one direction only: trams wait" : ", split"));
            if (ends.Count < 2 && !stuck) return; // one closed bit on a loop: there is no other half to turn back into
            foreach (int t in ends)
            {
                var half = new Half { Terminus = t };
                int first = t;
                while (!cut[(first + n - 1) % n]) first = (first + n - 1) % n;
                for (int k = first; k != t; k = (k + 1) % n) { half.Own.Add(waypoints[k].m_Waypoint); if (open[k]) half.Back.Add(k); }
                half.Own.Add(waypoints[t].m_Waypoint);
                for (int k = t; !cut[k];) { k = (k + 1) % n; if (open[k]) PassedOver.Add(waypoints[k].m_Waypoint); }
                if (half.Back.Count == 0) continue; // the terminus is this half's only stop
                halves.Add(half);
                WrongWay(waypoints[t].m_Waypoint, graph, m_Opened);
            }
        }

        private string Name(Entity e) => m_Names.GetRenderedLabelName(e);
        private string StopName(Entity waypoint) => Name(EntityManager.GetComponentData<Connected>(waypoint).m_Connected);
        private static string Result(float d) => d == None ? "no switch within reach" : $"wrong_way={d:0}m {(d < MaxWrongWay ? "ok" : "too far")}";

        private bool OnClosed(Entity lane) =>
            EntityManager.HasComponent<TrackLane>(lane) && EntityManager.TryGetComponent<Owner>(lane, out var o) && FireAlarmSystem.ClosedEdges.Contains(o.m_Owner);

        /// <summary>
        /// Last stop before the cut segment (i: waypoint i to i + 1) where a tram can turn; -1: none on this side.
        /// Stops that are closed or do not qualify are passed over, but not another cut: beyond it is the other half.
        /// </summary>
        private static int Terminus(int i, bool[] cut, bool[] open, bool[] turn)
        {
            int n = cut.Length;
            bool side = false; // an open stop was passed: from here on another cut ends this half
            for (int step = 0, k = i; step < n; step++, k = (k + n - 1) % n)
            {
                if (step > 0 && cut[k] && side) return -1;
                if (turn[k]) return k;
                side |= open[k];
            }
            return -1;
        }

        // ---- Way back to a track in the proper direction ----

        /// <summary>All tram tracks by the points where they begin and end.</summary>
        private Dictionary<PathNode, List<(Track track, bool atStart)>> Graph()
        {
            var em = EntityManager;
            var graph = new Dictionary<PathNode, List<(Track, bool)>>();
            using var lanes = m_Tracks.ToEntityArray(Allocator.Temp);
            foreach (var l in lanes)
            {
                if (!em.TryGetComponent<TrackLaneData>(em.GetComponentData<PrefabRef>(l).m_Prefab, out var data) || (data.m_TrackTypes & TrackTypes.Tram) == 0) continue;
                var t = Of(l);
                Add(t.Start, t, true); Add(t.End, t, false);
            }
            return graph;

            void Add(PathNode node, Track t, bool atStart)
            {
                if (!graph.TryGetValue(node, out var list)) graph[node] = list = new List<(Track, bool)>();
                list.Add((t, atStart));
            }
        }

        private Track Of(Entity l)
        {
            var em = EntityManager;
            var lane = em.GetComponentData<Lane>(l); var c = em.GetComponentData<Curve>(l);
            return new Track { Lane = l, Road = em.GetComponentData<Owner>(l).m_Owner, Start = lane.m_StartNode, End = lane.m_EndNode, Length = c.m_Length,
                DirStart = math.normalizesafe(MathUtils.StartTangent(c.m_Bezier).xz), DirEnd = math.normalizesafe(MathUtils.EndTangent(c.m_Bezier).xz),
                Twoway = (em.GetComponentData<TrackLane>(l).m_Flags & TrackLaneFlags.Twoway) != 0 && !em.HasComponent<TramReversible>(l) }; // opened by us: still one-way
        }

        /// <summary>Metres against the traffic from this stop back to a proper track. <paramref name="open"/>: collects the
        /// tracks driven the wrong way, and Clearance metres behind them where following trams wait, clear of the switch.</summary>
        private float WrongWay(Entity waypoint, Dictionary<PathNode, List<(Track track, bool atStart)>> graph, HashSet<Entity> open)
        {
            var em = EntityManager;
            if (!em.TryGetComponent<RouteLane>(waypoint, out var at) || !em.HasComponent<TrackLane>(at.m_EndLane) || !em.HasComponent<Lane>(at.m_EndLane)) return None;
            var own = Of(at.m_EndLane);
            if (own.Twoway) return 0f;
            float along = math.saturate(at.m_EndCurvePos);
            // Change ends at the stop: back along the own track. Or drive on to a switch before the closure and change ends there.
            var starts = new List<Step> { new Step { Node = own.Start, Heading = -own.DirStart, Wrong = along * own.Length, Driven = along * own.Length, Lane = own } };
            float ahead = (1f - along) * own.Length;
            var t = own;
            for (int i = 0; i < 16 && ahead < MaxWrongWay && !FireAlarmSystem.ClosedEdges.Contains(t.Road); i++)
            {
                starts.Add(new Step { Node = t.End, Heading = -t.DirEnd, Driven = ahead });
                if (!graph.TryGetValue(t.End, out var next)) break;
                // ponytail: straight on only (best aligned track); follow the line's own path once trams really turn.
                float best = 0.7f; bool found = false; var last = t;
                foreach (var (track, atStart) in next)
                    if (atStart && math.dot(track.DirStart, last.DirEnd) > best) { best = math.dot(track.DirStart, last.DirEnd); t = track; found = true; }
                if (!found) break;
                ahead += t.Length;
            }
            var way = Search(starts, graph, FireAlarmSystem.ClosedEdges);
            if (way == null) return None;
            if (open != null)
            {
                Track? end = null;
                for (var s = way; s != null; s = s.From)
                    if (s.Lane is Track l && !l.Twoway) { open.Add(l.Lane); end ??= l; }
                float more = Clearance;
                for (int i = 0; i < 16 && more > 0f && end is Track e && graph.TryGetValue(e.Start, out var before); i++)
                {
                    end = null; float best = 0.7f;
                    foreach (var (track, atStart) in before)
                        if (!atStart && !track.Twoway && math.dot(track.DirEnd, e.DirStart) > best) { best = math.dot(track.DirEnd, e.DirStart); end = track; }
                    if (end is Track b) { open.Add(b.Lane); more -= b.Length; }
                }
            }
            return way.Wrong;
        }

        /// <summary>Where the tram enters a one-way track in its proper direction after the fewest metres against the traffic; null: nowhere.</summary>
        private static Step Search(List<Step> todo, Dictionary<PathNode, List<(Track track, bool atStart)>> graph, HashSet<Entity> closed)
        {
            var seen = new HashSet<(Entity, bool)>();
            while (todo.Count > 0)
            {
                int k = 0;
                for (int i = 1; i < todo.Count; i++) if (todo[i].Wrong < todo[k].Wrong) k = i;
                var s = todo[k];
                todo.RemoveAt(k);
                if (s.Driven > MaxSearch || !graph.TryGetValue(s.Node, out var tracks)) continue;
                foreach (var (track, atStart) in tracks)
                {
                    if (closed.Contains(track.Road) || math.dot(atStart ? track.DirStart : -track.DirEnd, s.Heading) < 0.7f) continue; // trams do not turn on the spot
                    if (atStart && !track.Twoway) return s;
                    if (!seen.Add((track.Lane, atStart))) continue;
                    todo.Add(new Step { Node = atStart ? track.End : track.Start, Heading = atStart ? track.DirEnd : -track.DirStart,
                        Wrong = s.Wrong + (track.Twoway ? 0f : track.Length), Driven = s.Driven + track.Length, Lane = track, From = s });
                }
            }
            return null;
        }

        public static void SelfCheck()
        {
            // Out 0-3, back 4-7; the street between 1 and 2 (and 5 and 6) is closed: termini 1 and 5.
            bool[] cut = { false, true, false, false, false, true, false, false }, open = { true, true, true, true, true, true, true, true };
            bool[] turn = { true, true, true, true, true, false, true, true };
            if (Terminus(1, cut, open, turn) != 1 || Terminus(5, cut, open, turn) != 4) throw new Exception("tram closure: terminus");
            for (int i = 2; i <= 5; i++) turn[i] = false;
            if (Terminus(5, cut, open, turn) != -1) throw new Exception("tram closure: side without a terminus");

            // Track east A-B-C (50 m each), track west D-E; two-way switch from B back to D.
            PathNode N(int i) => new PathNode(new Entity { Index = i, Version = 1 }, 0);
            var graph = new Dictionary<PathNode, List<(Track, bool)>>();
            void T(int id, int from, int to, float dir, bool twoway)
            {
                var t = new Track { Lane = new Entity { Index = id, Version = 1 }, Start = N(from), End = N(to), Length = 50f, DirStart = new float2(dir, 0f), DirEnd = new float2(dir, 0f), Twoway = twoway };
                foreach (var (node, atStart) in new[] { (t.Start, true), (t.End, false) }) { if (!graph.TryGetValue(node, out var l)) graph[node] = l = new List<(Track, bool)>(); l.Add((t, atStart)); }
            }
            float From(int node) => Search(new List<Step> { new Step { Node = N(node), Heading = new float2(-1f, 0f), Wrong = 10f, Driven = 10f } }, graph, new HashSet<Entity>())?.Wrong ?? None;
            T(11, 1, 2, 1f, false); T(12, 2, 3, 1f, false); T(13, 4, 5, -1f, false);
            if (From(3) != None) throw new Exception("tram closure: turned without a switch");
            T(14, 4, 2, 1f, true);
            if (From(3) != 60f || From(2) != 10f) throw new Exception($"tram closure: way back {From(3)} / {From(2)}");
        }
    }
}
