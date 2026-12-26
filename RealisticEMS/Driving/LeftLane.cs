using Game.Net;
using Game.Vehicles;
using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using CarLaneFlags = Game.Vehicles.CarLaneFlags;

namespace RealisticEMS
{
    /// <summary>
    /// v2, two or more lanes in our direction and traffic that is not dense: the vehicle drives in the lane at the centre
    /// line (lane 0) and the cars ahead in it change to the next lane, with real lane changes. Nobody stops. Where that does
    /// not work (dense or standing traffic, a car that finds no slot, our route or theirs leaves from another lane) the
    /// normal Rettungsgasse (DriveGap) takes over.
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        private const float LeftStart = 0.7f, LeftKeep = 0.9f; // share of the other lanes the traffic may fill: to begin, to go on
        private const float LeftSlow = 3f;        // m/s: a car in the left lane slower than this cannot change lane
        private const float LeftClose = 60f;      // metres: a car this close that cannot leave the left lane ends it
        private const int LeftGrace = 180;        // ~3 s: stays left after the last car
        private const int LeftWait = 300;         // ~5 s behind someone who does not get out of the way
        private const int LeftRetryFrames = 300;  // ~5 s before the next try

        private readonly List<(Entity car, Cw cw, float along)> m_LeftCars = new List<(Entity, Cw, float)>();

        /// <summary>Room <paramref name="need"/> metres of traffic take, against the metres of lane beside the left one.</summary>
        private static bool LeftFits(float need, float room, bool already) => need <= room * (already ? LeftKeep : LeftStart);

        /// <summary>Metres of lane a moving car needs, with half a second to the next one.</summary>
        private static float LeftNeed(float length, float speed) => length + 2f + 0.5f * speed;

        /// <summary>Every frame. True: driving left in thin traffic, nothing else is tried.</summary>
        private bool DriveLeft(Entity e, EvState st, ref CarCurrentLane lane, float speed)
        {
            if (!UseV2 || st.InGap || m_Frame < st.LeftRetry) return st.Left = false;
            if (!m_LkEdgeLane.HasComponent(lane.m_Lane)) return st.Left; // in a junction: as on the road before it
            var cw = GetCw(lane.m_Lane);
            int at = cw == null || cw.TwoWay || cw.Lanes.Length < 2 ? -1 : Array.IndexOf(cw.Lanes, lane.m_Lane);
            bool scan = m_Turn, was = st.Left;
            if (at < 0) st.Left = false;
            else if (scan) st.Left = LeftPossible(e, st, lane, cw, at, speed);
            if (st.Left != was) Log.Debug($"vehicle={e.Index} {(st.Left ? "keeps left, cars change to the right" : "left lane ended")} lane={lane.m_Lane.Index}");
            if (!st.Left)
            {
                if (was) st.LeftRetry = m_Frame + LeftRetryFrames;
                st.LeftBlocked = 0;
                return false;
            }
            st.RouteLane = Entity.Null; // no merging back: this lane leads on
            if (KeepsChanging(e, st, ref lane)) return true;
            // Vanilla keeps us in this lane and plans the next ones from it.
            if (st.Pinned.Add(lane.m_Lane)) lane.m_LaneFlags |= CarLaneFlags.UpdateOptimalLane;
            lane.m_LaneFlags |= CarLaneFlags.FixedLane;
            float left = RemainingDistance(lane);
            if (left < RetargetDistance) RetargetJunction(e, st, lane);
            else if (scan && at > 0 && IsFreeWindow(cw.Lanes[at - 1], lane.m_CurvePosition.x, e, -(VehicleLength(e) + 3f), math.max(12f, speed * 1.5f)))
                StartChange(e, st, ref lane, cw.Lanes[at - 1], "keeping left");
            return true;
        }

        /// <summary>Looks at the traffic ahead and, where it fits into the other lanes, sends the cars in the left one over.</summary>
        private bool LeftPossible(Entity e, EvState st, CarCurrentLane lane, Cw cw, int at, float speed)
        {
            // An open corridor (jam, another vehicle): the cars already stand aside for that one.
            if (lane.m_CurvePosition.z < lane.m_CurvePosition.x || cw.Active(m_Frame) || NearOwnBuilding(e) || !NextRoad(e, out _, out _, out _)) return false;
            // The left lane has to lead on, or there has to be room to come back from it.
            int exit = cw.Highway ? ExitAhead(e, st, lane, cw, 0) : ExitLaneCached(e, st, lane, cw, 0);
            if (cw.Highway ? exit > 0 : exit < 0 || exit > 0 && RemainingDistance(lane) < LateExit(exit, speed) + RetargetDistance) return false;

            // Behind a queue with no room left to change over before the junction: the corridor at once.
            if (at > 0 && st.Blocked > 0 && RemainingDistance(lane) < RetargetDistance) return false;

            float window = math.clamp(speed * 7f, 100f, GapScan), d = 0f, need = 0f, room = 0f;
            bool near = false;
            m_LeftCars.Clear();
            m_GapDone.Clear();
            foreach (var (segment, from, to) in RouteAhead(e, lane))
            {
                var on = GetCw(segment);
                if (d >= window || on == null || on.TwoWay || on.Lanes.Length < 2) break; // from there on it is decided again
                if (on.Active(m_Frame)) { if (d < LeftClose) return false; break; }
                float metres = math.min(window - d, m_LkCurve[segment].m_Length * (to - from));
                d += metres;
                room += metres * (on.Lanes.Length - 1);
                for (int k = 0; k < on.Lanes.Length; k++)
                {
                    if (!m_LkObjects.TryGetBuffer(on.Lanes[k], out var objects)) continue;
                    for (int i = 0; i < objects.Length; i++)
                    {
                        var car = Tractor(objects[i].m_LaneObject);
                        if (car == e || m_GapDone.Contains(car)) continue;
                        float along = Along(e, car);
                        if (along <= 0f || along > window) continue;
                        m_GapDone.Add(car);
                        float v = Speed(car);
                        if (k == 0 && v < LeftSlow) return false; // a queue, a wreck, a unit at its call
                        need += LeftNeed(VehicleLength(car), v);
                        if (k != 0 || !IsCivilian(car)) continue;
                        near |= along < 40f;
                        m_LeftCars.Add((car, on, along));
                    }
                }
            }
            if (need > 0f) st.LeftUntil = m_Frame + LeftGrace;
            else if (m_Frame >= st.LeftUntil) return false; // nobody there: vanilla drives
            if (m_LeftCars.Count > 0 && !LeftFits(need, room, st.Left)) return false;

            // Behind someone who does not get over, or no way into the left lane ourselves.
            if (!(at == 0 ? near : st.Blocked > 0)) st.LeftBlocked = 0;
            else if (st.LeftBlocked == 0) st.LeftBlocked = m_Frame;
            else if (m_Frame - st.LeftBlocked > LeftWait) return false;

            // After the loop above: these change the lane lists it reads.
            foreach (var (car, on, along) in m_LeftCars) if (!SendRight(car, on) && along < LeftClose) return false;
            return true;
        }

        /// <summary>A car in the left lane starts changing to the one beside it once there is a slot. False: it cannot, its own way leaves from the left lane.</summary>
        private bool SendRight(Entity car, Cw cw)
        {
            var cl = m_LkCurrent[car];
            Entity from = cw.Lanes[0], to = cw.Lanes[1];
            if (cl.m_Lane != from) { if (cl.m_ChangeLane == from) SettleLaneChange(car); return true; } // about to come over here: stays where it is
            if (cl.m_ChangeLane != Entity.Null) return true; // on its way
            // Only within one group of lanes, like vanilla: paths know the group, not the lane.
            var em = EntityManager;
            if (!em.HasComponent<SlaveLane>(from) || !em.HasComponent<SlaveLane>(to) || em.GetComponentData<SlaveLane>(from).m_MasterIndex != em.GetComponentData<SlaveLane>(to).m_MasterIndex) return false;
            if (!NextRoad(car, out var node, out var next, out var onto) || !Reaches(to, node, next, onto)) return false;
            // Too close to the junction to finish: asked again on the next segment.
            if (RemainingDistance(cl) < math.max(15f, 2.5f * Speed(car))) return true;
            float half = VehicleLength(car) * 0.5f;
            if (!IsFreeWindow(to, cl.m_CurvePosition.x, car, -(half + 4f), half + 4f)) return true; // waits for a slot (LeftWait)
            cl.m_ChangeLane = to;
            cl.m_ChangeProgress = 0f;
            // Fixed for this segment, or vanilla brings it back; its next lanes are planned again from the new one.
            cl.m_LaneFlags &= ~(CarLaneFlags.TurnLeft | CarLaneFlags.TurnRight);
            cl.m_LaneFlags |= CarLaneFlags.FixedLane | CarLaneFlags.UpdateOptimalLane | (m_Side > 0f ? CarLaneFlags.TurnRight : CarLaneFlags.TurnLeft);
            em.SetComponentData(car, cl);
            return true;
        }

        private static void LeftSelfCheck()
        {
            float Traffic(int cars, float speed) => cars * LeftNeed(4.5f, speed);
            if (!LeftFits(Traffic(4, 14f), 100f, false)) throw new Exception("left lane: refused in thin traffic");
            if (LeftFits(Traffic(16, 4f), 100f, true)) throw new Exception("left lane: tried in dense traffic");
            if (!LeftFits(80f, 100f, true) || LeftFits(80f, 100f, false)) throw new Exception("left lane: flips between left lane and corridor");
        }
    }
}
