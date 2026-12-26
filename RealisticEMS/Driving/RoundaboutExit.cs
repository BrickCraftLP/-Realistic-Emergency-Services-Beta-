using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Vehicles;
using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using CarLaneFlags = Game.Vehicles.CarLaneFlags;
using Edge = Game.Net.Edge;
using SubLane = Game.Net.SubLane;

namespace RealisticEMS
{
    /// <summary>
    /// v2: the exit the vehicle wants to take out of a roundabout is full. It leaves beside the queue:
    ///  - road with one lane each way: on the oncoming lane of that road, if free (DriveGap goes on from there);
    ///  - road split into two short one-way pieces before the roundabout: on the free entry piece, back where they join;
    ///  - one-way exit: on the corridor's line, once the queue has moved aside far enough.
    /// To vanilla it stays on its own lane all the time.
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        private const float ExitView = 25f;        // metres before the exit from which it is looked at
        private const float SplitMax = 50f;        // longest one-way piece driven against its direction
        private const float SplitFarthest = 15f;   // metres between the two pieces at most
        private const int ExitRetryFrames = 16;

        private sealed class RingExit
        {
            public Entity Lane;        // first road lane after the ring
            public OncomingPass Other; // the oncoming side driven on, closed at its far end; null: beside the queue
            public List<Entity> Split; // every car lane of the entry piece; null: no split road
            public bool Out;           // on its way out: no turning back
        }

        private bool m_FreeEnd; // KeepProgress: stay out up to the lane's end, whatever the vehicle's width

        /// <summary>In the ring. True: steered here.</summary>
        private bool ExitRing(Entity e, EvState st, ref CarCurrentLane lane, float speed)
        {
            if (lane.m_ChangeLane != Entity.Null || lane.m_CurvePosition.z < lane.m_CurvePosition.x || !m_LkNav.TryGetBuffer(e, out var nav)) return false;
            float d = RemainingDistance(lane);
            int i = 0;
            for (; i < nav.Length && !m_LkEdgeLane.HasComponent(nav[i].m_Lane) && d <= ExitView; i++)
                d += m_LkCurve.TryGetComponent(nav[i].m_Lane, out var c) ? c.m_Length : 0f;
            if (i >= nav.Length || d > ExitView || !m_LkEdgeLane.HasComponent(nav[i].m_Lane) || nav[i].m_CurvePosition.y < nav[i].m_CurvePosition.x) { st.Exit = null; return false; }
            var road = nav[i].m_Lane;
            bool turn = m_Turn;
            if (turn) PlanExit(e, st, road);
            var exit = st.Exit;
            if (exit == null || exit.Lane != road || !(GetCw(road) is Cw cw)) return false;
            if (exit.Other != null) CloseOncoming(exit.Other);
            if (turn) ClearLane(e, road, -VehicleLength(e), 30f, letClear: true);
            if (i > 0) return false; // the ring lane before the exit comes first

            if (!exit.Out) Log.Info($"vehicle={e.Index} leaves roundabout={m_LkOwner[lane.m_Lane].m_Owner.Index} past the queue: {(exit.Split != null ? "entry piece" : exit.Other != null ? "oncoming lane" : "beside it")} lane={road.Index}");
            exit.Out = true;
            float line = ExitLine(exit, cw, 0f);
            Steer(e, ref lane, line, free: true);
            CapSpeed(e, GapSpeed);
            LateralFrom(lane.m_Lane, e, out float off);
            Nearest(m_LkCurve[lane.m_Lane].m_Bezier, m_LkTransform[e].m_Position, out float t);
            // Vanilla only goes on to the next lane close to this one's end, which it never gets to beside it.
            if ((1f - t) * m_LkCurve[lane.m_Lane].m_Length < math.clamp(1.1f * math.abs(off), 2f, 8f)) EnterRoad(e, st, ref lane, exit, line);
            return true;
        }

        private void Steer(Entity e, ref CarCurrentLane lane, float line, bool free)
        {
            m_FreeEnd = free;
            SetLateral(e, ref lane, line, slide: false); // pulls out while driving, no crab-walking
            m_FreeEnd = false;
        }

        /// <summary>Decides, every 4th frame, whether and how to pass the queue at the exit.</summary>
        private void PlanExit(Entity e, EvState st, Entity road)
        {
            if (st.Exit != null && st.Exit.Lane != road) st.Exit = null;
            if (st.Exit != null && st.Exit.Out) return;
            var cw = GetCw(road);
            if (cw == null || HasTrailer(e) || !ExitQueue(e, road)) { st.Exit = null; return; }
            Activate(cw, JamHoldFrames);
            NeedSide(cw, road, own: true, JamHoldFrames);
            if (st.Exit != null && st.Exit.Other != null) { if (!SideFree(st.Exit, cw)) st.Exit = null; return; }
            if (m_Frame < st.ExitRetry) return;
            st.ExitRetry = m_Frame + ExitRetryFrames;
            st.Exit = null;
            if (NearOwnBuilding(e)) return;

            var exit = new RingExit { Lane = road };
            var other = Entity.Null;
            if (cw.TwoWay) other = cw.Lanes[cw.Lanes[0] == road ? 1 : 0];
            else if (cw.Opposite == Entity.Null) (other, exit.Split) = EntryPiece(road);
            if (other != Entity.Null)
            {
                exit.Other = new OncomingPass { Own = road, Oncoming = other, Entries = OncomingEntries(other) };
                if (SideFree(exit, cw)) { st.Exit = exit; return; }
            }
            if (cw.TwoWay) return; // its line runs over the centre line: only with the other side free
            exit.Other = null; exit.Split = null;
            bool formed = cw.Highway ? cw.Progress >= RoomMade : m_Frame - cw.ActiveSince >= FormedFrames;
            if (formed && LineClear(e, road, ExitLine(exit, cw, 0f))) st.Exit = exit;
        }

        /// <summary>A slow car stands where the vehicle would have to fit in behind it.</summary>
        private bool ExitQueue(Entity e, Entity road)
        {
            if (!m_LkObjects.TryGetBuffer(road, out var objects)) return false;
            float length = m_LkCurve[road].m_Length, need = VehicleLength(e) + 10f;
            for (int i = 0; i < objects.Length; i++)
                if (objects[i].m_LaneObject != e && objects[i].m_CurvePosition.x * length < need && IsCivilian(Tractor(objects[i].m_LaneObject)) && Speed(objects[i].m_LaneObject) < 3f) return true;
            return false;
        }

        /// <summary>The cars at the start of the exit leave room for the vehicle on <paramref name="line"/>.</summary>
        private bool LineClear(Entity e, Entity road, float line)
        {
            var objects = m_LkObjects[road];
            float length = m_LkCurve[road].m_Length, near = VehicleLength(e) + 10f, own = VehicleWidth(e);
            for (int i = 0; i < objects.Length; i++)
            {
                var car = objects[i].m_LaneObject;
                if (car == e || objects[i].m_CurvePosition.x * length > near) continue;
                LateralFrom(road, car, out float x);
                if (math.abs(x - line) < (own + VehicleWidth(car)) * 0.5f - 0.1f) return false;
            }
            return true;
        }

        /// <summary>Nobody on the oncoming side within OvertakeView metres of the roundabout, nor about to turn into that part.</summary>
        private bool SideFree(RingExit exit, Cw cw)
        {
            if (exit.Split != null)
            {
                foreach (var l in exit.Split) if (!m_LkObjects.TryGetBuffer(l, out var on) || on.Length > 0) return false;
            }
            else
            {
                if (!m_LkObjects.TryGetBuffer(exit.Other.Oncoming, out var on)) return false;
                float length = m_LkCurve[exit.Other.Oncoming].m_Length;
                for (int i = 0; i < on.Length; i++) if ((1f - on[i].m_CurvePosition.y) * length < OvertakeView) return false;
                if (length >= OvertakeView) return true;
            }
            foreach (var (_, feeder) in exit.Other.Entries)
                if (m_LkObjects.TryGetBuffer(feeder, out var on) && on.Length > 0) return false;
            return true;
        }

        /// <summary>
        /// The road was split before the roundabout: <paramref name="road"/> is a short one-way piece out of the ring, and
        /// another one into it starts at the same junction. That one's lane nearest to ours, and all its lanes.
        /// </summary>
        private (Entity lane, List<Entity> all) EntryPiece(Entity road)
        {
            var em = EntityManager;
            var none = (Entity.Null, (List<Entity>)null);
            if (m_LkCurve[road].m_Length > SplitMax || !LeavesRoundabout(road)) return none;
            var ownEdge = m_LkOwner[road].m_Owner;
            var ends = em.GetComponentData<Edge>(ownEdge);
            bool forward = m_LkEdgeLane[road].m_EdgeDelta.x < 0.5f;
            Entity ring = forward ? ends.m_Start : ends.m_End, join = forward ? ends.m_End : ends.m_Start;
            if (!em.HasBuffer<ConnectedEdge>(join)) return none;
            float3 here = MathUtils.Position(m_LkCurve[road].m_Bezier, 0.3f);
            foreach (var ce in em.GetBuffer<ConnectedEdge>(join, true))
            {
                if (ce.m_Edge == ownEdge || !em.HasComponent<Edge>(ce.m_Edge) || !em.HasBuffer<SubLane>(ce.m_Edge)) continue;
                var other = em.GetComponentData<Edge>(ce.m_Edge);
                if (!(other.m_Start == ring && other.m_End == join || other.m_End == ring && other.m_Start == join)) continue;
                float inwards = other.m_End == ring ? 1f : 0f; // EdgeDelta where a lane reaches the ring
                var all = new List<Entity>();
                Entity best = Entity.Null; float nearest = SplitFarthest;
                bool oneWay = true;
                foreach (var sl in em.GetBuffer<SubLane>(ce.m_Edge, true))
                {
                    var l = sl.m_SubLane;
                    if (!m_LkCarLane.HasComponent(l) || !m_LkEdgeLane.TryGetComponent(l, out var part) || em.HasComponent<MasterLane>(l) || !m_LkCurve.TryGetComponent(l, out var curve)) continue;
                    all.Add(l);
                    oneWay &= math.abs(part.m_EdgeDelta.y - inwards) < math.abs(part.m_EdgeDelta.x - inwards) && curve.m_Length <= SplitMax && !PedestrianStreet(l);
                    float distance = Nearest(curve.m_Bezier, here, out float _);
                    if (distance < nearest) { nearest = distance; best = l; }
                }
                if (oneWay && best != Entity.Null) return (best, all);
            }
            return none;
        }

        /// <summary>The line past the queue at curve position <paramref name="t"/> of the exit lane, from that lane's centre.</summary>
        private float ExitLine(RingExit exit, Cw cw, float t)
        {
            int at = math.max(0, Array.IndexOf(cw.Lanes, exit.Lane));
            float corridor = cw.EvTarget(at, t);
            if (exit.Other == null) return corridor;
            if (exit.Split == null) return cw.Ev[at] + cw.Ev[1 - at]; // centre of the oncoming lane
            var bez = m_LkCurve[exit.Lane].m_Bezier;
            var other = m_LkCurve[exit.Other.Oncoming].m_Bezier;
            float3 p = MathUtils.Position(bez, t);
            Nearest(other, p, out float ot);
            float over = math.dot(MathUtils.Position(other, ot).xz - p.xz, MathUtils.Right(math.normalizesafe(MathUtils.Tangent(bez, t).xz))) * m_Side;
            return math.lerp(corridor, over, SplitShare((1f - t) * m_LkCurve[exit.Lane].m_Length));
        }

        /// <summary>How far over on the entry piece, <paramref name="left"/> metres before the pieces join: back on the own side at the end.</summary>
        private static float SplitShare(float left) => math.saturate((left - 10f) / 12f);

        /// <summary>Puts the vehicle on the road lane after the ring, as vanilla does at a lane's end; the corridor takes over from there.</summary>
        private void EnterRoad(Entity e, EvState st, ref CarCurrentLane lane, RingExit exit, float line)
        {
            var em = EntityManager;
            var nav = em.GetBuffer<CarNavigationLane>(e);
            if (nav.Length == 0 || nav[0].m_Lane != exit.Lane || !em.HasBuffer<LaneObject>(exit.Lane)) return;
            var next = nav[0];
            VehicleOps.Unlist(em, lane.m_Lane, e); // before the field goes: a stale entry crashes the game
            lane.m_Lane = next.m_Lane;
            lane.m_ChangeLane = Entity.Null;
            lane.m_ChangeProgress = 0f;
            lane.m_CurvePosition = next.m_CurvePosition.xxy;
            lane.m_LaneFlags = next.m_Flags | (lane.m_LaneFlags & CarLaneFlags.PushBlockers);
            nav.RemoveAt(0);
            VehicleOps.Relist(em, lane.m_Lane, e, lane.m_CurvePosition.xy);
            st.InGap = true; st.GapGrace = GapGraceFrames; st.GapStill = 0;
            if (exit.Split != null) return; // DriveSplit
            st.LineLane = exit.Lane; st.Line = line;
            st.Over = st.OncomingFree = exit.Other != null;
            st.Exit = null;
        }

        /// <summary>On the short piece out of the ring: drives over on the entry piece, back to the own side before they join.</summary>
        private void DriveSplit(Entity e, EvState st, ref CarCurrentLane lane)
        {
            var exit = st.Exit;
            if (!(GetCw(exit.Lane) is Cw cw)) { st.Exit = null; return; }
            CloseOncoming(exit.Other);
            lane.m_LaneFlags |= CarLaneFlags.FixedLane;
            st.Pinned.Add(lane.m_Lane);
            Nearest(m_LkCurve[lane.m_Lane].m_Bezier, m_LkTransform[e].m_Position, out float t);
            Steer(e, ref lane, ExitLine(exit, cw, t), free: (1f - t) * m_LkCurve[lane.m_Lane].m_Length > 10f);
            CapSpeed(e, GapSpeed);
            st.InGap = true; st.GapGrace = GapGraceFrames;
            if (!m_Turn) return;
            Activate(cw, JamHoldFrames);
            ClearLane(e, lane.m_Lane, -(VehicleLength(e) * 0.5f + 4f), 30f);
        }

        private static void ExitSelfCheck()
        {
            if (SplitShare(SplitMax) != 1f || SplitShare(10f) != 0f || SplitShare(0f) != 0f) throw new Exception("roundabout exit: not back on its own side where the pieces join");
            for (float left = 0f; left < SplitMax; left += 0.5f)
                if (SplitShare(left + 0.5f) < SplitShare(left)) throw new Exception($"roundabout exit: swings out again {left} m before the end");
        }
    }
}
