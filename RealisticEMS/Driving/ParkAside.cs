using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Vehicles;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using SubLane = Game.Net.SubLane;
using Transform = Game.Objects.Transform;

namespace RealisticEMS
{
    /// <summary>
    /// A car stopped for an emergency vehicle (Hold) that has a free parking space on its kerb side pulls into it
    /// instead of only hugging the kerb. Only the lateral target changes: every caller that places a held car
    /// (EdgeShift, ApplyCorridors, Glide) asks ParkAside, so the existing slide / ease / SteerBack machinery moves the
    /// car there and, once ReleaseHeld lets it go, back out into its lane. In moving traffic PullAside stops cars
    /// ahead of the vehicle only when they have such a space.
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        private const int ParkRetry = 120;     // ~2 s before a car without a space looks again
        private const float PullAhead = 60f;   // moving traffic: cars this far ahead of the vehicle pull in
        private const float ParkMargin = 0.3f; // kept from the road-side edge of a wide (angled/perpendicular) parking lane

        private struct Park { public float Metres; public int Frame; public Entity Lane; public float2 Range; }
        private readonly Dictionary<Entity, Park> m_ParkAside = new Dictionary<Entity, Park>(); // car -> its space (Metres 0: none)
        private SidewalkParkingSystem m_Sidewalk;

        /// <summary>The target lateral offset when <paramref name="car"/> has a space: <paramref name="metres"/> or the space, whichever is further to the kerb.</summary>
        private float WithPark(Entity car, float metres)
        {
            float park = ParkAside(car);
            return park != 0f ? math.max(metres, park) : metres;
        }

        /// <summary>
        /// Metres from the car's lane centre to a free parking space beside it (traffic frame, kerb side); 0 = none.
        /// Held cars only, unless <paramref name="probe"/> (PullAside, which holds the car right after a hit).
        /// </summary>
        private float ParkAside(Entity car, bool probe = false)
        {
            if ((!probe && !m_Held.ContainsKey(car)) || !Mod.Setting.CarsPullIntoParking) return 0f;
            var em = EntityManager;
            m_ParkAside.TryGetValue(car, out var p);
            // Keeps its space while held, but not onto another road (junction) or a lane change.
            if (p.Metres != 0f && !SameEdge(em.GetComponentData<CarCurrentLane>(car), p.Lane)) p = default;
            if (p.Metres == 0f && (p.Frame == 0 || m_Frame - p.Frame >= ParkRetry)) p = FindPark(car);
            m_ParkAside[car] = p;
            if (p.Metres != 0f) m_ShiftedAt[car] = m_Frame; // keeps SteerBack off it while it is held
            return p.Metres;
        }

        /// <summary>Misses stored by PullAside for cars that were never held.</summary>
        private void CleanupParkAside()
        {
            m_Keys.Clear();
            foreach (var kv in m_ParkAside) if (!m_Held.ContainsKey(kv.Key) && m_Frame - kv.Value.Frame >= ParkRetry) m_Keys.Add(kv.Key);
            foreach (var k in m_Keys) m_ParkAside.Remove(k);
        }

        private bool SameEdge(CarCurrentLane cl, Entity parkingLane)
        {
            var em = EntityManager;
            return cl.m_ChangeLane == Entity.Null && em.HasComponent<Owner>(cl.m_Lane) && em.HasComponent<Owner>(parkingLane)
                && em.GetComponentData<Owner>(cl.m_Lane).m_Owner == em.GetComponentData<Owner>(parkingLane).m_Owner;
        }

        /// <summary>
        /// A parking lane of the car's own road segment, right beside its lane on the kerb side, with room for the car
        /// from just behind it to where it comes to a stop: free of parked cars, of spaces taken by other held cars,
        /// and of bus stops and trees. In a wide (angled/perpendicular) lane the car stays parallel to the road in its
        /// road-side part, across the empty slots.
        /// </summary>
        // ponytail: no turning into the slot angle; add when parallel across empty angled slots looks wrong.
        private Park FindPark(Entity car)
        {
            var none = new Park { Frame = m_Frame };
            var em = EntityManager;
            var cl = em.GetComponentData<CarCurrentLane>(car);
            if (cl.m_ChangeLane != Entity.Null || !em.HasComponent<EdgeLane>(cl.m_Lane) || !em.HasComponent<Curve>(cl.m_Lane) || !em.HasComponent<Owner>(cl.m_Lane)) return none;
            if (HasTrailer(car) || VehicleLength(car) > BigVehicleLength) return none; // trucks, buses, campers keep their line
            var edge = em.GetComponentData<Owner>(cl.m_Lane).m_Owner;
            if (!em.HasBuffer<SubLane>(edge)) return none;
            m_Sidewalk ??= World.GetExistingSystemManaged<SidewalkParkingSystem>();

            var tr = em.GetComponentData<Transform>(car);
            float3 fwd = math.forward(tr.m_Rotation); fwd.y = 0f; fwd = math.normalizesafe(fwd);
            float3 right = math.normalizesafe(math.cross(math.up(), fwd)) * m_Side;
            var laneBez = em.GetComponentData<Curve>(cl.m_Lane).m_Bezier;
            Nearest(laneBez, tr.m_Position, out float lt);
            float3 centre = MathUtils.Position(laneBez, lt);
            float half = LaneWidth(cl.m_Lane) * 0.5f, width = VehicleWidth(car);
            float v = Speed(car), reach = VehicleLength(car) * 0.5f + 0.75f;
            float lo = -reach, hi = v * v / (2f * Braking(car)) + reach; // metres along the heading

            foreach (var sl in em.GetBuffer<SubLane>(edge, true))
            {
                var c = sl.m_SubLane;
                if (!em.HasComponent<Game.Net.ParkingLane>(c) || !em.HasComponent<Curve>(c) || !em.HasBuffer<LaneObject>(c)) continue;
                var curve = em.GetComponentData<Curve>(c);
                Nearest(curve.m_Bezier, tr.m_Position, out float t);
                float side = math.dot(MathUtils.Position(curve.m_Bezier, t) - centre, right);
                float near = side - LaneWidth(c) * 0.5f; // road-side edge of the parking lane
                if (near < half - 0.5f || near > half + 1.5f) continue; // not the one right beside our lane on the kerb side
                float metres = math.min(side, near + width * 0.5f + ParkMargin);
                float len = math.max(1f, curve.m_Length);
                float dir = math.dot(math.normalizesafe(MathUtils.Tangent(curve.m_Bezier, t)), fwd) >= 0f ? 1f : -1f;
                float a = t + dir * lo / len, b = t + dir * hi / len;
                var range = new float2(math.min(a, b), math.max(a, b));
                if (range.x < 0f || range.y > 1f || !ParkFree(car, c, range)) continue;
                if (m_Sidewalk != null && m_Sidewalk.SpotBlocked(centre + right * metres + fwd * ((lo + hi) * 0.5f), hi - lo, fwd, width, emptyStopOk: UseV2)) continue; // v2: an empty bus stop will do while it is held
                return new Park { Metres = metres, Frame = m_Frame, Lane = c, Range = range };
            }
            return none;
        }

        private readonly List<Entity> m_PullLanes = new List<Entity>();

        private bool ParkFree(Entity car, Entity lane, float2 range)
        {
            foreach (var o in EntityManager.GetBuffer<LaneObject>(lane, true))
                if (o.m_CurvePosition.y >= range.x && o.m_CurvePosition.x <= range.y) return false;
            foreach (var kv in m_ParkAside)
                if (kv.Key != car && kv.Value.Metres != 0f && kv.Value.Lane == lane && kv.Value.Range.y >= range.x && kv.Value.Range.x <= range.y) return false;
            return true;
        }

        /// <summary>
        /// Moving traffic (no corridor, squeeze or oncoming pass): cars up to PullAhead metres ahead of the vehicle in
        /// its carriageway that have a free space stop and pull into it; once out of the lane the vehicle no longer
        /// brakes for them. Cars without a space drive on as before.
        /// </summary>
        private void PullAside(Entity e, EvState st, CarCurrentLane lane)
        {
            var em = EntityManager;
            if (!m_Turn)
            {
                // Between two looks around only the cars already on their way: they move a little every frame.
                foreach (var (car, l) in st.Pull)
                    if (!m_Hidden.ContainsKey(car) && m_LkCurrent.TryGetComponent(car, out var cl) && (cl.m_Lane == l || cl.m_ChangeLane == l)) PullIn(e, car, l);
                return;
            }
            st.Pull.Clear();
            if (!Mod.Setting.CarsPullIntoParking || lane.m_ChangeLane != Entity.Null || !em.HasComponent<EdgeLane>(lane.m_Lane)) return;
            if (lane.m_CurvePosition.z < lane.m_CurvePosition.x) return;
            // The cached carriageway; measured only where there is none (alley) or it lacks our lane (short turn lane).
            m_PullLanes.Clear();
            var cw = GetCw(lane.m_Lane);
            if (cw == null || System.Array.IndexOf(cw.Lanes, lane.m_Lane) < 0) foreach (var p in ParallelLanes(lane)) m_PullLanes.Add(p.lane);
            else if (cw.TwoWay) m_PullLanes.Add(lane.m_Lane);
            else m_PullLanes.AddRange(cw.Lanes);
            foreach (var l in m_PullLanes)
            {
                if (!m_LkObjects.TryGetBuffer(l, out var buffer) || buffer.Length == 0) continue;
                using var objects = buffer.ToNativeArray(Allocator.Temp); // RemoveFromLanes edits the buffer
                foreach (var o in objects)
                {
                    var car = Tractor(o.m_LaneObject);
                    if (car != e && PullIn(e, car, l)) st.Pull.Add((car, l));
                }
            }
        }

        /// <summary>One car up to PullAhead metres ahead on lane <paramref name="l"/>; false when it has no space beside it.</summary>
        private bool PullIn(Entity e, Entity car, Entity l)
        {
            if (!IsCivilian(car) || !m_LkTransform.HasComponent(car)) return false;
            float along = Along(e, car);
            if (along <= 0f || along > PullAhead) return false;
            float metres = ParkAside(car, probe: true);
            if (metres == 0f) return false;
            Hold(car, e);
            float lateral = Steer(car, metres, slide: Speed(car) < 0.5f);
            if (lateral >= LaneWidth(l) * 0.5f + VehicleWidth(car) * 0.5f) RemoveFromLanes(car); // out of the lane: pass it
            return true;
        }
    }
}
