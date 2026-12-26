using System;
using Unity.Entities;
using Unity.Mathematics;

namespace RealisticEMS
{
    /// <summary>
    /// v2: cars stopped for the vehicle where it does not fit past them drive on, moved aside, and stop again where it does.
    /// They count as Pinched meanwhile (Highway.cs): never held or driven through, the vehicle follows.
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        private const int MoveOnAfter = 90;    // ~1.5 s in the way: time to move aside first
        private const int MoveOnClear = 20;    // out of the way this long: stop there, the vehicle passes
        private const int MoveOnMax = 480;     // ~8 s without finding a place: the vehicle gets through as before
        private const int MoveOnPause = 600;   // ~10 s before they are asked to drive on again
        private const float MoveOnReach = 25f; // metres to the car in the way
        private const float MoveOnKeep = 40f;  // the same once they drive on: out of reach is not yet out of the way

        /// <summary>Since when a car is (or no longer is) in the way, and until when the cars drive on.</summary>
        private struct MoveOnTimer { public int Blocked, Clear, Until, Retry; public bool Active; public Entity Car; }

        /// <summary>Asked every 4th frame while in the gap. <paramref name="gaveUp"/>: they found no place in time.</summary>
        private static bool MoveOnStep(ref MoveOnTimer t, bool blocked, int frame, out bool gaveUp)
        {
            gaveUp = false;
            if (blocked) { t.Clear = 0; if (t.Blocked == 0) t.Blocked = frame; }
            else { t.Blocked = 0; if (t.Clear == 0) t.Clear = frame; }
            if (!t.Active)
            {
                if (blocked && frame - t.Blocked >= MoveOnAfter && frame >= t.Retry) { t.Active = true; t.Until = frame + MoveOnMax; }
            }
            else if (!blocked && frame - t.Clear >= MoveOnClear) { t.Active = false; t.Blocked = 0; }
            else if (frame >= t.Until) { t.Active = false; gaveUp = true; t.Retry = frame + MoveOnPause; }
            return t.Active;
        }

        /// <summary>After UpdateNear: the nearest car of our queue standing in our line, and whether the queue has to drive on.</summary>
        private void MoveOn(Entity e, EvState st, Game.Vehicles.CarCurrentLane lane, Cw cw, float tail)
        {
            int at = Array.IndexOf(cw.Lanes, lane.m_Lane);
            if (m_Roll || at < 0 || Pushing(st) || st.Over || st.GivesWay != Entity.Null) { st.MoveOn = default; return; }
            float line = st.LineLane == lane.m_Lane ? st.Line : cw.EvTarget(at, lane.m_CurvePosition.x), own = VehicleWidth(e);
            Entity first = Entity.Null; // in the way
            float nearest = float.MaxValue, reach = st.MoveOn.Active ? MoveOnKeep : MoveOnReach;
            bool wall = false; // a unit at its call in our line: whoever is before it cannot drive on
            m_PinchNear.Clear();
            foreach (var c in m_GapCars) m_PinchNear.Add(c.car);
            foreach (var c in st.Near) m_PinchNear.Add(c); // town: held cars are out of the lane lists, only remembered here
            foreach (var c in m_PinchNear)
            {
                float along = Along(e, c);
                if (along <= 0f || along - (tail + VehicleLength(c)) * 0.5f > reach || !IsCivilian(c) || !SameWay(e, c)) continue;
                bool inWay = BesideAt(e, lane.m_Lane, c, out float x) && math.abs(x - line) < (own + VehicleWidth(c)) * 0.5f - 0.1f;
                if (StandsForGood(c)) { wall |= inWay; continue; }
                if (inWay && along < nearest) { first = c; nearest = along; }
            }
            // Past them as before, at once: waiting for them only cost time.
            if (wall) { st.MoveOn = default; return; }
            // Stops behind it instead of driving into it, unless they had their chance (Retry). Already beside it: goes on.
            if (first != Entity.Null && (st.MoveOn.Active || m_Frame >= st.MoveOn.Retry) && nearest - (tail + VehicleLength(first)) * 0.5f is float room && room > -1f)
                st.SideCap = math.min(st.SideCap, ApproachSpeed(room - 2f, Speed(first), Braking(e)));
            bool was = st.MoveOn.Active;
            bool active = MoveOnStep(ref st.MoveOn, first != Entity.Null, m_Frame, out bool gaveUp);
            if (active != was)
                Log.Info($"vehicle={e.Index} {(active ? "does not fit past, cars drive on" : gaveUp ? "cars found no place to let it pass" : "cars made room further on")} lane={lane.m_Lane.Index} car={first.Index}");
            if (gaveUp) st.PushUntil = m_Frame + StillGiveUp; // as before: past them anyway
            if (!active) return;
            // Just out of the way: the same one drives on a little more (MoveOnClear), not the next one, which stands aside already.
            if (first != Entity.Null) st.MoveOn.Car = first;
            var car = st.MoveOn.Car;
            // The one nearest to us counts: it and those it has to follow (Pinched) drive on.
            if (IsCivilian(car) && Along(e, car) > 0f && (st.PinchCar == Entity.Null || Along(e, car) < Along(e, st.PinchCar))) st.PinchCar = m_PinchCar = car;
            if (Mod.Setting.ClearRedLight && RemainingDistance(lane) < 60f) ClearCarsAtRedLight(e, lane);
        }

        private static void MoveOnSelfCheck()
        {
            var t = new MoveOnTimer();
            int f = 1000;
            for (; f < 1000 + MoveOnAfter - 4; f += 4) if (MoveOnStep(ref t, true, f, out _)) throw new Exception("move on: no time to move aside first");
            for (int i = 0; i < 3; i++, f += 4) MoveOnStep(ref t, true, f, out _);
            if (!t.Active) throw new Exception("move on: cars in the way stay there");
            for (int i = 0; i <= MoveOnClear / 4; i++, f += 4) MoveOnStep(ref t, false, f, out _);
            if (t.Active) throw new Exception("move on: cars drive on although there is room");
            bool gave = false; int start = f, ended = 0;
            for (; f < start + MoveOnAfter + MoveOnMax + MoveOnPause - 20; f += 4)
            {
                bool on = MoveOnStep(ref t, true, f, out bool g);
                if (g) { gave = true; ended = f; }
                if (gave && on) throw new Exception("move on: asked again too soon");
            }
            if (!gave || ended - start > MoveOnAfter + MoveOnMax + 12) throw new Exception("move on: never gives up");
        }
    }
}
