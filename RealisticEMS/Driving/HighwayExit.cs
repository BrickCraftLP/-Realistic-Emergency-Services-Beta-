using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Vehicles;
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using CarLaneFlags = Game.Vehicles.CarLaneFlags;
using SubLane = Game.Net.SubLane;

namespace RealisticEMS
{
    /// <summary>
    /// A vehicle in the Rettungsgasse never changes lane: it stays on its real lane (any lane of the carriageway) and
    /// drives the corridor line from there, to the end of the corridor. At the junction it takes a connection from its
    /// own lane to its route's exit, or, if its lane has none, crosses diagonally into the right one: any direction.
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        private const float RetargetDistance = 60f; // junction lane chosen this close to the corridor end

        /// <summary>
        /// Every frame on a segment in gap mode. The lane is pinned (vanilla FixedLane: no "optimal lane" changes);
        /// a change vanilla already started is undone while less than half done. A vehicle standing or crawling in the
        /// queue cannot steer, so it slides onto the line (as in the one-lane squeeze); a driving one steers.
        /// </summary>
        private void KeepGapLane(Entity e, EvState st, ref CarCurrentLane lane, Cw cw)
        {
            if (KeepsChanging(e, st, ref lane)) return;
            lane.m_LaneFlags |= CarLaneFlags.FixedLane;
            st.Pinned.Add(lane.m_Lane);
            int at = Array.IndexOf(cw.Lanes, lane.m_Lane);
            float target = at >= 0 ? AroundBuses(e, st, cw, at, cw.EvTarget(at, lane.m_CurvePosition.x)) : 0f; // a lane the layout lacks (short turn lane): its centre
            // Exit ahead its own lane has no connection to (ramp on the far side): change over lane by lane before the
            // junction, else it reaches the end on the wrong lane, re-plans and drives on past the exit.
            bool rolling = m_Roll && at >= 0;
            int exit = rolling ? ExitAhead(e, st, lane, cw, at) : at >= 0 && !cw.TwoWay && RemainingDistance(lane) < ExitPrepDistance ? ExitLaneCached(e, st, lane, cw, at) : -1;
            if (exit >= 0 && exit != at && StepTo(e, st, ref lane, cw.Lanes[at + (exit > at ? 1 : -1)], "changing over to exit")) return;
            // The corridor line is a lane or more away (fire engine in the kerb lane, a vehicle coming from an outer
            // lane): one real lane change towards it, the cars there out of the way first, instead of crossing the
            // queue sideways. Not close to the junction, where its connection is chosen (RetargetJunction).
            if (at >= 0 && (exit < 0 || (rolling && exit == at)) && !cw.TwoWay && math.abs(target) > 0.75f * cw.Width[at] && RemainingDistance(lane) > RetargetDistance)
            {
                int next = at + (target < 0f ? -1 : 1);
                // v2 near an exit: only onto a lane that still leads to it.
                if (next >= 0 && next < cw.Lanes.Length && (exit < 0 || st.ExitOk[next]) && StepTo(e, st, ref lane, cw.Lanes[next], "moving into corridor")) return;
            }
            if (st.LineLane == lane.m_Lane) target = st.Line; // v2, town: between the vehicles where they really are
            // Beside another emergency vehicle that goes first: stay beside it, both would slide onto one line.
            bool beside = st.ConvoyCar != Entity.Null && InConvoy(e, st, st.ConvoyCar) && ConvoyRoom(e, st.ConvoyCar) < -3f;
            if (!beside) SetLateral(e, ref lane, target, slide: Speed(e) < 1.5f);
            if (RemainingDistance(lane) < RetargetDistance) RetargetJunction(e, st, lane);
        }

        /// <summary>In a lane change that has to finish (ours, or nearly done). One vanilla just started is undone: false.</summary>
        private bool KeepsChanging(Entity e, EvState st, ref CarCurrentLane lane)
        {
            if (lane.m_ChangeLane == Entity.Null) return false;
            if (st.Changing || lane.m_ChangeProgress >= 0.5f) return true;
            // Vanilla listed it on the change lane and only unlists lanes it still sees: a leftover entry goes stale
            // once the vehicle is deleted and crashes Burst jobs reading that lane (native null read).
            VehicleOps.Unlist(EntityManager, lane.m_ChangeLane, e);
            lane.m_ChangeLane = Entity.Null;
            lane.m_ChangeProgress = 0f;
            return false;
        }

        /// <summary>
        /// The junction lane after the corridor: among the connections that start at the end of the vehicle's own lane
        /// and lead onto its route's next road, the straightest (through node: it stays in the corridor lane) or the one
        /// ending closest to the planned one (junction). None from its lane: the planned connection stays and the
        /// vehicle crosses over to it from the corridor end; junction traffic is held (HoldJunction). Both lanes are
        /// pinned so vanilla does not pick others.
        /// </summary>
        private void RetargetJunction(Entity e, EvState st, CarCurrentLane lane)
        {
            var em = EntityManager;
            if (!em.HasBuffer<CarNavigationLane>(e) || !em.HasComponent<Lane>(lane.m_Lane)) return;
            var nav = em.GetBuffer<CarNavigationLane>(e);
            if (nav.Length == 0) return;
            var first = nav[0];
            if (first.m_Lane == st.Retargeted && (first.m_Flags & CarLaneFlags.FixedLane) != 0) return; // done for this junction
            if (!IsNodeLane(first.m_Lane) || !em.HasComponent<Curve>(first.m_Lane)) return;
            var node = em.GetComponentData<Owner>(first.m_Lane).m_Owner;
            var end = em.GetComponentData<Lane>(lane.m_Lane).m_EndNode;
            Entity next = nav.Length > 1 && em.HasComponent<Owner>(nav[1].m_Lane) ? em.GetComponentData<Owner>(nav[1].m_Lane).m_Owner : Entity.Null;
            // The route through a roundabout goes on lane by lane in the same node: only a connection onto its very next lane.
            bool ring = UseV2 && nav.Length > 1 && IsRoundaboutNode(node);
            float3 plannedEnd = em.GetComponentData<Curve>(first.m_Lane).m_Bezier.d;
            bool through = em.HasBuffer<ConnectedEdge>(node) && em.GetBuffer<ConnectedEdge>(node, true).Length <= 2;

            Entity best = Entity.Null, bestTarget = Entity.Null;
            float bestScore = float.MaxValue;
            if (em.HasBuffer<SubLane>(node))
            {
                using var subLanes = em.GetBuffer<SubLane>(node, true).ToNativeArray(Allocator.Temp);
                foreach (var sl in subLanes)
                {
                    var c = sl.m_SubLane;
                    if (!em.HasComponent<CarLane>(c) || !em.HasComponent<Lane>(c) || !em.HasComponent<Curve>(c)) continue;
                    var cLane = em.GetComponentData<Lane>(c);
                    if (!cLane.m_StartNode.EqualsIgnoreCurvePos(end)) continue;
                    var flags = em.GetComponentData<CarLane>(c).m_Flags;
                    if ((flags & (Game.Net.CarLaneFlags.UTurnLeft | Game.Net.CarLaneFlags.UTurnRight | Game.Net.CarLaneFlags.Forbidden)) != 0) continue;
                    var bez = em.GetComponentData<Curve>(c).m_Bezier;
                    Entity target = Entity.Null;
                    if (next != Entity.Null) { target = ring ? (StartsAt(nav[1].m_Lane, cLane.m_EndNode) ? nav[1].m_Lane : Entity.Null) : LaneStartingAt(next, cLane.m_EndNode); if (target == Entity.Null) continue; }
                    else if (math.distance(bez.d, plannedEnd) > 8f) continue;
                    float score = through ? Bend(bez) : math.distance(bez.d, plannedEnd);
                    if (score < bestScore) { best = c; bestTarget = target; bestScore = score; }
                }
            }

            if (best != Entity.Null) first.m_Lane = best;
            else Log.Debug($"vehicle={e.Index} reached end of corridor, turning across from lane={lane.m_Lane.Index}");
            first.m_Flags |= CarLaneFlags.FixedLane;
            nav[0] = first;
            if (bestTarget != Entity.Null)
            {
                var n1 = nav[1];
                n1.m_Lane = bestTarget;
                n1.m_Flags |= CarLaneFlags.FixedLane;
                nav[1] = n1;
                st.Pinned.Add(bestTarget);
            }
            st.Retargeted = first.m_Lane;
        }

        // ponytail: 250 m covers ~3 lane changes at gap speed; longer if wide highways still miss exits.
        private const float ExitPrepDistance = 250f;

        /// <summary>ExitLane, looked up every 8 frames: it reads every lane of the junction, for each lane of the road.</summary>
        private int ExitLaneCached(Entity e, EvState st, CarCurrentLane lane, Cw cw, int at)
        {
            if (st.NextExitCw != cw || st.NextExitAt != at || m_Frame - st.NextExitFrame >= 8)
            {
                st.NextExitCw = cw; st.NextExitAt = at; st.NextExitFrame = m_Frame;
                st.NextExit = ExitLane(e, lane, cw, at);
            }
            return st.NextExit;
        }

        /// <summary>
        /// Index in cw.Lanes of the lane nearest <paramref name="at"/> whose end connects (through the route's next
        /// junction) onto the route's next road; -1 when the route ahead is unknown or no lane of the carriageway does.
        /// </summary>
        private int ExitLane(Entity e, CarCurrentLane lane, Cw cw, int at)
        {
            if (!NextRoad(e, out var node, out var next, out var onto)) return -1;
            int best = -1;
            for (int k = 0; k < cw.Lanes.Length; k++)
                if ((best < 0 || math.abs(k - at) < math.abs(best - at)) && Reaches(cw.Lanes[k], node, next, onto)) best = k;
            return best;
        }

        /// <summary>The route's next junction and the road after it (in a roundabout: the very next lane). False: unknown, or the route ends before.</summary>
        private bool NextRoad(Entity e, out Entity node, out Entity next, out Entity onto)
        {
            node = next = onto = Entity.Null;
            if (!m_LkNav.TryGetBuffer(e, out var nav)) return false;
            int i = 0;
            while (i < nav.Length && !IsNodeLane(nav[i].m_Lane)) i++;
            if (i + 1 >= nav.Length || !m_LkOwner.TryGetComponent(nav[i + 1].m_Lane, out var road)) return false;
            node = m_LkOwner[nav[i].m_Lane].m_Owner;
            next = road.m_Owner;
            if (UseV2 && IsRoundaboutNode(node)) onto = nav[i + 1].m_Lane;
            return true;
        }

        /// <summary>Metres before the exit at which a vehicle <paramref name="lanes"/> lanes off starts changing over: ~3 s per lane, never later than v1.</summary>
        private static float ExitPrep(int lanes, float speed) => math.max(ExitPrepDistance, lanes * speed * 3f + RetargetDistance);

        /// <summary>The same with a queue for the exit: a forced change takes ~1.5 s per lane, plus a reserve.</summary>
        private static float LateExit(int lanes, float speed) => 40f + lanes * (10f + 2f * speed);

        private const int ExitQueueCars = 2; // slow cars in the lanes leading to the exit that make it a queue
        private readonly List<Cw> m_ExitCws = new List<Cw>(); // carriageways from here to the exit

        /// <summary>Traffic ahead stands or crawls in the lanes that lead to the exit, on any segment before it.</summary>
        private bool QueueForExit(Entity e, bool[] ok)
        {
            int slow = 0;
            foreach (var cw in m_ExitCws)
            {
                var lead = MapLanes(ok, cw.Lanes.Length);
                if (lead == null) continue;
                for (int k = 0; k < lead.Length; k++)
                {
                    if (!lead[k] || !m_LkObjects.TryGetBuffer(cw.Lanes[k], out var objects)) continue;
                    for (int i = 0; i < objects.Length; i++)
                    {
                        var car = objects[i].m_LaneObject; // trailers are no Car: counted once per vehicle
                        if (IsCivilian(car) && Speed(car) < GapSlow && Along(e, car) > 0f && ++slow >= ExitQueueCars) return true;
                    }
                }
            }
            return false;
        }

        private readonly List<(Entity lane, float2 range)> m_ExitRoute = new List<(Entity, float2)>();

        /// <summary>
        /// v2: ExitLane across segments. Highways are chains of short segments, so the next junction where roads really
        /// split is often a few segments ahead. Lane index in <paramref name="cw"/> to be in for it, <paramref name="at"/>
        /// itself when that one is fine, -1 when it is still far away or unknown. st.ExitOk: the lanes that lead there.
        /// Looked up every 8 frames.
        /// </summary>
        private int ExitAhead(Entity e, EvState st, CarCurrentLane lane, Cw cw, int at)
        {
            if (st.ExitCw != cw || m_Frame - st.ExitFrame >= 8 || m_Frame < st.ExitFrame)
            {
                st.ExitCw = cw; st.ExitFrame = m_Frame;
                FindExit(e, st, lane, cw);
            }
            if (st.ExitOk == null) return -1;
            int best = -1;
            for (int k = 0; k < st.ExitOk.Length; k++) if (st.ExitOk[k] && (best < 0 || math.abs(k - at) < math.abs(best - at))) best = k;
            if (best < 0) return -1;
            // A queue for the exit: stay in the corridor beside it and cut in at the end. Already in that lane: out of it, while
            // there is room to come back.
            float prep = st.ExitQueued ? LateExit(best == at ? 2 : math.abs(best - at), Speed(e)) : ExitPrep(math.abs(best - at), Speed(e));
            return st.ExitDistance > prep ? -1 : best;
        }

        private void FindExit(Entity e, EvState st, CarCurrentLane lane, Cw cw)
        {
            var em = EntityManager;
            st.ExitOk = null;
            m_ExitRoute.Clear();
            m_RouteNav.Clear();
            if (em.HasBuffer<CarNavigationLane>(e))
                foreach (var n in em.GetBuffer<CarNavigationLane>(e, true)) { m_ExitRoute.Add((n.m_Lane, n.m_CurvePosition)); m_RouteNav.Add(n.m_Lane); }
            float limit = ExitPrep(cw.Lanes.Length - 1, RollFormed), d = RemainingDistance(lane);
            if (em.HasBuffer<PathElement>(e) && em.HasComponent<PathOwner>(e))
            {
                var path = em.GetBuffer<PathElement>(e, true);
                // ponytail: 24 more lanes are ~12 segments, far beyond the preparation distance.
                for (int k = math.max(0, em.GetComponentData<PathOwner>(e).m_ElementIndex), n = 0; k < path.Length && n < 24; k++, n++)
                    if (!m_RouteNav.Contains(path[k].m_Target)) m_ExitRoute.Add((path[k].m_Target, path[k].m_TargetDelta));
            }
            var before = lane.m_Lane; // the segment lane leading into the junction
            m_ExitCws.Clear();
            m_ExitCws.Add(cw);
            for (int i = 0; i < m_ExitRoute.Count && d <= limit; i++)
            {
                var (l, range) = m_ExitRoute[i];
                if (l == before) continue;
                if (IsNodeLane(l) && IsRampNode(em.GetComponentData<Owner>(l).m_Owner))
                {
                    if (i + 1 >= m_ExitRoute.Count || !em.HasComponent<Owner>(m_ExitRoute[i + 1].lane)) return;
                    var last = GetCw(before);
                    if (last == null || last.TwoWay) return;
                    var node = em.GetComponentData<Owner>(l).m_Owner;
                    var next = em.GetComponentData<Owner>(m_ExitRoute[i + 1].lane).m_Owner;
                    var ok = new bool[last.Lanes.Length];
                    for (int k = 0; k < ok.Length; k++) ok[k] = Reaches(last.Lanes[k], node, next);
                    st.ExitOk = MapLanes(ok, cw.Lanes.Length);
                    st.ExitDistance = d;
                    // Once a queue, always one for this exit: it must not move over early in a short hole.
                    st.ExitQueued = (st.ExitQueued && st.ExitNode == node) || QueueForExit(e, ok);
                    st.ExitNode = node;
                    return;
                }
                if (em.HasComponent<EdgeLane>(l)) { before = l; if (GetCw(l) is Cw on && !m_ExitCws.Contains(on)) m_ExitCws.Add(on); }
                if (em.HasComponent<Curve>(l)) d += em.GetComponentData<Curve>(l).m_Length * math.abs(range.y - range.x);
            }
        }

        /// <summary>
        /// The lanes leading to the exit, seen from a segment before it. Another lane count there: lanes are added or end on
        /// the outside, so an exit from the outermost lane on a side is prepared on that side; anything else: null, decided later.
        /// </summary>
        private static bool[] MapLanes(bool[] ok, int count)
        {
            if (ok.Length == count) return ok;
            var mapped = new bool[count];
            if (Array.TrueForAll(ok, x => x)) { for (int k = 0; k < count; k++) mapped[k] = true; return mapped; }
            bool first = ok[0], last = ok[ok.Length - 1];
            if (first == last) return null;
            mapped[first ? 0 : count - 1] = true;
            return mapped;
        }

        /// <summary>A drivable connection in <paramref name="node"/> from the end of <paramref name="from"/> onto <paramref name="next"/> (its lane <paramref name="onto"/> if given).</summary>
        private bool Reaches(Entity from, Entity node, Entity next, Entity onto = default)
        {
            var em = EntityManager;
            if (!em.HasComponent<Lane>(from) || !em.HasBuffer<SubLane>(node)) return false;
            var end = em.GetComponentData<Lane>(from).m_EndNode;
            foreach (var sl in em.GetBuffer<SubLane>(node, true))
            {
                var c = sl.m_SubLane;
                if (!em.HasComponent<CarLane>(c) || !em.HasComponent<Lane>(c)) continue;
                var cLane = em.GetComponentData<Lane>(c);
                if (!cLane.m_StartNode.EqualsIgnoreCurvePos(end)) continue;
                if ((em.GetComponentData<CarLane>(c).m_Flags & (Game.Net.CarLaneFlags.UTurnLeft | Game.Net.CarLaneFlags.UTurnRight | Game.Net.CarLaneFlags.Forbidden)) != 0) continue;
                if (onto != Entity.Null ? StartsAt(onto, cLane.m_EndNode) : LaneStartingAt(next, cLane.m_EndNode) != Entity.Null) return true;
            }
            return false;
        }

        private bool StartsAt(Entity lane, PathNode at) =>
            EntityManager.HasComponent<Lane>(lane) && EntityManager.GetComponentData<Lane>(lane).m_StartNode.EqualsIgnoreCurvePos(at);

        /// <summary>The car lane of <paramref name="owner"/> (road or junction) that starts at <paramref name="at"/>.</summary>
        private Entity LaneStartingAt(Entity owner, PathNode at)
        {
            var em = EntityManager;
            if (!em.HasBuffer<SubLane>(owner)) return Entity.Null;
            foreach (var sl in em.GetBuffer<SubLane>(owner, true))
                if (em.HasComponent<CarLane>(sl.m_SubLane) && em.HasComponent<Lane>(sl.m_SubLane)
                    && em.GetComponentData<Lane>(sl.m_SubLane).m_StartNode.EqualsIgnoreCurvePos(at)) return sl.m_SubLane;
            return Entity.Null;
        }

        /// <summary>Sideways distance between a junction lane's end and the straight line out of its start.</summary>
        private static float Bend(Bezier4x3 bez)
        {
            float2 dir = math.normalizesafe(MathUtils.Tangent(bez, 0f).xz), d = bez.d.xz - bez.a.xz;
            return math.abs(dir.x * d.y - dir.y * d.x);
        }

        /// <summary>
        /// Outside the gap (or lights off): the lanes this system pinned get their lane choice back, the current one and
        /// any still in the navigation list. Vanilla's own FixedLane uses (parking, target lanes) are never touched.
        /// </summary>
        private void ReleasePins(Entity e, EvState st, ref CarCurrentLane lane)
        {
            if (st.Pinned.Count == 0 && st.Retargeted == Entity.Null) return;
            if (st.Pinned.Contains(lane.m_Lane))
            {
                lane.m_LaneFlags &= ~CarLaneFlags.FixedLane;
                lane.m_LaneFlags |= CarLaneFlags.UpdateOptimalLane;
            }
            if (EntityManager.HasBuffer<CarNavigationLane>(e))
            {
                var nav = EntityManager.GetBuffer<CarNavigationLane>(e);
                for (int k = 0; k < nav.Length; k++)
                {
                    var n = nav[k];
                    if (!st.Pinned.Contains(n.m_Lane) && n.m_Lane != st.Retargeted) continue;
                    n.m_Flags &= ~CarLaneFlags.FixedLane;
                    nav[k] = n;
                }
            }
            st.Pinned.Clear();
            st.Retargeted = Entity.Null;
        }
    }
}
