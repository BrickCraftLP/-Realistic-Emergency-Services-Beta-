using System;
using Game.Net;
using Unity.Entities;
using Unity.Mathematics;

namespace RealisticEMS
{
    /// <summary>
    /// v2: two emergency vehicles meet on one road and one of them is, or is about to be, on the other's side. That one stops
    /// and pulls in as far as its queue allows, the one on its own side passes at its kerb.
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        private const float GiveWayLost = 120f;  // metres between them: the other one took another road
        private const int GiveWayMax = 1200;     // ~20 s: the other one does not get through either
        private const int GiveWayPause = 600;    // ~10 s before it waits again after that

        /// <summary>
        /// Whether we wait. <paramref name="committed"/>: beside a queue taken out of the lane lists or beside a tram, there is no way
        /// back in, so the other one waits even on its own side. Both alike: whoever is asked first waits, the other one sees that.
        /// </summary>
        private static bool Waits(bool over, bool committed, bool otherCommitted, bool otherWaits) =>
            !otherWaits && (committed == otherCommitted ? over || committed : otherCommitted);

        private static bool Committed(EvState st) => st.Oncoming != null && st.Oncoming.There || st.Tram != null && st.Tram.Out;

        /// <summary>It is over the edge of its own carriageway, or its line in the corridor goes there.</summary>
        private bool Crossing(Entity e, EvState st, Game.Vehicles.CarCurrentLane lane)
        {
            if (st.Over || st.InSqueeze || st.Oncoming != null && st.Oncoming.Out || Committed(st)) return true;
            var cw = GetCw(lane.m_Lane);
            if (cw != null && st.InGap) return OverCentre(e, st, lane, cw);
            int at = cw == null ? -1 : Array.IndexOf(cw.Lanes, lane.m_Lane);
            if (at > 0 && !cw.TwoWay) return false; // another lane of its own between it and the centre line
            LateralFrom(lane.m_Lane, e, out float now);
            return now - VehicleWidth(e) * 0.5f < -LaneWidth(lane.m_Lane) * 0.5f - 0.3f;
        }

        /// <summary>On the vehicle's turn: sets EvState.GivesWay (we wait for that one) and EvState.Meets (that one waits for us).</summary>
        private void GiveWay(Entity e, EvState st, Game.Vehicles.CarCurrentLane lane)
        {
            var was = st.GivesWay;
            st.GivesWay = FindOpponent(e, st, lane);
            if (st.GivesWay == was) return;
            if (was == Entity.Null) st.GiveWaySince = m_Frame;
            Log.Info(st.GivesWay != Entity.Null ? $"vehicle={e.Index} waits for oncoming emergency vehicle={st.GivesWay.Index} lane={lane.m_Lane.Index}"
                : $"vehicle={e.Index} drives on after waiting for vehicle={was.Index} frames={m_Frame - st.GiveWaySince}");
        }

        private Entity FindOpponent(Entity e, EvState st, Game.Vehicles.CarCurrentLane lane)
        {
            st.Meets = Entity.Null;
            // Never stops inside a junction or a ring.
            if (!UseV2 || st.Track != null || !m_LkEdgeLane.HasComponent(lane.m_Lane) || IsRoundabout(lane.m_Lane)) return Entity.Null;
            var found = Entity.Null;
            foreach (var (segment, _, _) in RouteAhead(e, lane))
            {
                var cw = GetCw(segment);
                var other = cw != null ? cw.TwoWay ? cw.Lanes[cw.Lanes[0] == segment ? 1 : 0] : cw.Opposite : segment == lane.m_Lane ? OncomingLane(e, lane) : Entity.Null;
                if (other == Entity.Null || !m_LkObjects.TryGetBuffer(other, out var objects)) continue;
                for (int i = 0; i < objects.Length; i++)
                {
                    var o = objects[i].m_LaneObject;
                    if (o == e || !Opposes(e, o, OverView, out var os) || os.Track != null) continue;
                    if (os.GivesWay == e) { st.Meets = o; return Entity.Null; } // decided: we go
                    if (found == Entity.Null && Waits(Crossing(e, st, lane), Committed(st), Committed(os), false)) found = o;
                }
            }
            if (m_Frame < st.VanillaUntil || m_Frame < st.GiveWayRetry) return Entity.Null;
            // Pulled in it is not over the centre line any more: it still waits until the other one is past.
            if (st.GivesWay != Entity.Null && Opposes(e, st.GivesWay, GiveWayLost, out var same) && same.GivesWay != e) found = st.GivesWay;
            if (found != Entity.Null && st.GivesWay != Entity.Null && m_Frame - st.GiveWaySince > GiveWayMax) { st.GiveWayRetry = m_Frame + GiveWayPause; return Entity.Null; }
            return found;
        }

        /// <summary>An emergency vehicle on its way, coming towards us and not past us yet.</summary>
        private bool Opposes(Entity e, Entity other, float view, out EvState state) =>
            m_State.TryGetValue(other, out state) && !state.Arrived && m_LkMoving.HasComponent(other) && m_LkCurrent.HasComponent(other) && !IsCivilian(other)
            && !SameWay(e, other) && Along(e, other) is float along && along < view && along > -(VehicleLength(e) + VehicleLength(other)) * 0.5f;

        /// <summary>Kerb side of its own lane, where the cars of a corridor go: room for the one waiting at the centre line.</summary>
        private float KerbLine(Entity e, Game.Vehicles.CarCurrentLane lane)
        {
            if (GetCw(lane.m_Lane) is Cw cw) return cw.TwoWay ? math.max(0f, cw.CarShift(Array.IndexOf(cw.Lanes, lane.m_Lane), lane.m_CurvePosition.x, VehicleWidth(e))) : 0f;
            return math.max(0f, (LaneWidth(lane.m_Lane) - VehicleWidth(e)) * 0.5f);
        }

        private static void GiveWaySelfCheck()
        {
            for (int i = 0; i < 16; i++)
            {
                bool aIn = (i & 1) != 0, bIn = (i & 2) != 0, aOver = aIn || (i & 4) != 0, bOver = bIn || (i & 8) != 0; // committed is always over
                bool a = Waits(aOver, aIn, bIn, false), b = Waits(bOver, bIn, aIn, a);
                if (a && b) throw new Exception("give way: both wait");
                if ((aOver || bOver) != (a || b)) throw new Exception("give way: nobody waits, or without need");
                if (aOver && !bOver && a == aIn) throw new Exception("give way: the wrong one waits");
            }
        }
    }
}
