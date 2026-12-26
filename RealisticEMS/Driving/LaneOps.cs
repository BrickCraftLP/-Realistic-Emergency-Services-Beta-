using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Vehicles;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using CarLane = Game.Net.CarLane;
using CarLaneFlags = Game.Vehicles.CarLaneFlags;
using SubLane = Game.Net.SubLane;

namespace RealisticEMS
{
    /// <summary>
    /// Lane geometry and the low-level mechanics every manoeuvre uses. All lateral values are in metres in the
    /// "traffic frame": positive = towards the kerb side (right in right-hand traffic, left in left-hand traffic).
    /// m_Side converts to world right/left, so every caller is written once for right-hand traffic.
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        private float m_Side = 1f; // 1 = right-hand traffic, -1 = left-hand traffic
        private int m_Frame;

        // Direct reads for the helpers called thousands of times per frame (EntityManager checks and syncs on every call).
        private ComponentLookup<Car> m_LkCar;
        private ComponentLookup<Moving> m_LkMoving;
        private ComponentLookup<Controller> m_LkController;
        private ComponentLookup<Deleted> m_LkDeleted;
        private ComponentLookup<CarCurrentLane> m_LkCurrent;
        private ComponentLookup<Transform> m_LkTransform;
        private ComponentLookup<Curve> m_LkCurve;
        private ComponentLookup<Owner> m_LkOwner;
        private ComponentLookup<CarLane> m_LkCarLane;
        private ComponentLookup<Node> m_LkNode;
        private ComponentLookup<PedestrianLane> m_LkPedestrian;
        private ComponentLookup<LaneSignal> m_LkSignal;
        private ComponentLookup<Game.Vehicles.PublicTransport> m_LkBus;
        private ComponentLookup<Game.Prefabs.PrefabRef> m_LkPrefab;
        private ComponentLookup<Game.Prefabs.ObjectGeometryData> m_LkGeometry;
        private ComponentLookup<Game.Prefabs.NetLaneData> m_LkNetLane;
        private ComponentLookup<Game.Prefabs.CarData> m_LkCarData;
        private ComponentLookup<EdgeLane> m_LkEdgeLane;
        private ComponentLookup<CarTrailerLane> m_LkTrailerLane;
        private ComponentLookup<CarNavigation> m_LkNavigation; // written too (Freeze, CapSpeed)
        private BufferLookup<CarNavigationLane> m_LkNav;
        private BufferLookup<LaneObject> m_LkObjects;
        private BufferLookup<LaneOverlap> m_LkOverlap;
        private BufferLookup<LayoutElement> m_LkLayout;

        private void CreateLookups()
        {
            m_LkCar = GetComponentLookup<Car>(true);
            m_LkMoving = GetComponentLookup<Moving>(true);
            m_LkController = GetComponentLookup<Controller>(true);
            m_LkDeleted = GetComponentLookup<Deleted>(true);
            m_LkCurrent = GetComponentLookup<CarCurrentLane>(true);
            m_LkTransform = GetComponentLookup<Transform>(true);
            m_LkCurve = GetComponentLookup<Curve>(true);
            m_LkOwner = GetComponentLookup<Owner>(true);
            m_LkCarLane = GetComponentLookup<CarLane>(true);
            m_LkNode = GetComponentLookup<Node>(true);
            m_LkPedestrian = GetComponentLookup<PedestrianLane>(true);
            m_LkSignal = GetComponentLookup<LaneSignal>(true);
            m_LkBus = GetComponentLookup<Game.Vehicles.PublicTransport>(true);
            m_LkPrefab = GetComponentLookup<Game.Prefabs.PrefabRef>(true);
            m_LkGeometry = GetComponentLookup<Game.Prefabs.ObjectGeometryData>(true);
            m_LkNetLane = GetComponentLookup<Game.Prefabs.NetLaneData>(true);
            m_LkCarData = GetComponentLookup<Game.Prefabs.CarData>(true);
            m_LkEdgeLane = GetComponentLookup<EdgeLane>(true);
            m_LkTrailerLane = GetComponentLookup<CarTrailerLane>(true);
            m_LkNavigation = GetComponentLookup<CarNavigation>(false);
            m_LkNav = GetBufferLookup<CarNavigationLane>(true);
            m_LkObjects = GetBufferLookup<LaneObject>(true);
            m_LkOverlap = GetBufferLookup<LaneOverlap>(true);
            m_LkLayout = GetBufferLookup<LayoutElement>(true);
        }

        /// <summary>Before the helpers below are used in an update, and again after a structural change: waits for vanilla jobs writing these.</summary>
        private void RefreshLookups()
        {
            var em = EntityManager;
            em.CompleteDependencyBeforeRO<Car>();
            em.CompleteDependencyBeforeRO<Moving>();
            em.CompleteDependencyBeforeRO<Controller>();
            em.CompleteDependencyBeforeRO<CarCurrentLane>();
            em.CompleteDependencyBeforeRO<Transform>();
            em.CompleteDependencyBeforeRO<Curve>();
            em.CompleteDependencyBeforeRO<Owner>();
            em.CompleteDependencyBeforeRO<CarLane>();
            em.CompleteDependencyBeforeRO<Node>();
            em.CompleteDependencyBeforeRO<PedestrianLane>();
            em.CompleteDependencyBeforeRO<LaneSignal>();
            em.CompleteDependencyBeforeRO<Game.Vehicles.PublicTransport>();
            em.CompleteDependencyBeforeRO<EdgeLane>();
            em.CompleteDependencyBeforeRO<CarTrailerLane>();
            em.CompleteDependencyBeforeRW<CarNavigation>();
            em.CompleteDependencyBeforeRO<CarNavigationLane>();
            em.CompleteDependencyBeforeRO<LaneObject>();
            em.CompleteDependencyBeforeRO<LaneOverlap>();
            em.CompleteDependencyBeforeRO<LayoutElement>();
            m_LkCar.Update(this); m_LkMoving.Update(this); m_LkController.Update(this);
            m_LkEdgeLane.Update(this); m_LkTrailerLane.Update(this); m_LkNavigation.Update(this);
            m_LkDeleted.Update(this); m_LkCurrent.Update(this); m_LkTransform.Update(this);
            m_LkCurve.Update(this); m_LkOwner.Update(this); m_LkCarLane.Update(this); m_LkNode.Update(this); m_LkPedestrian.Update(this); m_LkSignal.Update(this); m_LkBus.Update(this); m_LkPrefab.Update(this); m_LkGeometry.Update(this); m_LkNetLane.Update(this); m_LkCarData.Update(this); m_LkNav.Update(this); m_LkObjects.Update(this); m_LkOverlap.Update(this); m_LkLayout.Update(this);
        }

        /// <summary>Pedestrian street lane: vanilla marks its car lanes Forbidden, only service vehicles may enter.</summary>
        // ponytail: Forbidden is the only marker; if another road type ever uses it, it is treated as pedestrian too.
        // Our own closures (fire street) also set Forbidden: those are normal roads, or a unit on another
        // call into the closed street got no driving help and waited forever behind the parked engines.
        public static bool IsPedestrianStreet(EntityManager em, Entity lane)
        {
            if (lane == Entity.Null || !em.HasComponent<CarLane>(lane) || (em.GetComponentData<CarLane>(lane).m_Flags & Game.Net.CarLaneFlags.Forbidden) == 0) return false;
            var road = em.HasComponent<Owner>(lane) ? em.GetComponentData<Owner>(lane).m_Owner : Entity.Null;
            foreach (var s in FireAlarmSystem.Scenes.Values) if (s.Roads.Contains(road)) return false;
            return true;
        }

        /// <summary>IsPedestrianStreet for every vehicle on every frame: nearly all lanes are ruled out by one flag.</summary>
        private bool PedestrianStreet(Entity lane) =>
            m_LkCarLane.TryGetComponent(lane, out var cl) && (cl.m_Flags & Game.Net.CarLaneFlags.Forbidden) != 0 && IsPedestrianStreet(EntityManager, lane);

        /// <summary>
        /// Same as MathUtils.Distance (nearest point of the curve, metres to it), which takes ~5.5 us in Mono: hundreds of calls per
        /// step were most of this system's time. This one ~0.4 us: 11 points, then Newton steps around the nearest.
        /// </summary>
        // ponytail: in Burst jobs MathUtils is fine. 11 points are enough for lanes (up to a U-turn), not for any curve.
        internal static float Nearest(in Bezier4x3 b, in float3 p, out float t)
        {
            float ax = b.a.x - p.x, ay = b.a.y - p.y, az = b.a.z - p.z;
            float bx = 3f * (b.b.x - b.a.x), by = 3f * (b.b.y - b.a.y), bz = 3f * (b.b.z - b.a.z);
            float cx = 3f * (b.c.x - b.b.x) - bx, cy = 3f * (b.c.y - b.b.y) - by, cz = 3f * (b.c.z - b.b.z) - bz;
            float dx = b.d.x - b.a.x - bx - cx, dy = b.d.y - b.a.y - by - cy, dz = b.d.z - b.a.z - bz - cz;
            const int N = 10;
            float best = float.MaxValue, x, y, z;
            int at = 0;
            for (int i = 0; i <= N; i++)
            {
                float s = i * (1f / N);
                x = ax + s * (bx + s * (cx + s * dx)); y = ay + s * (by + s * (cy + s * dy)); z = az + s * (bz + s * (cz + s * dz));
                float q = x * x + y * y + z * z;
                if (q < best) { best = q; at = i; }
            }
            float lo = at == 0 ? 0f : (at - 1) * (1f / N), hi = at >= N - 1 ? 1f : (at + 1) * (1f / N), u = at * (1f / N);
            for (int i = 0; i < 4; i++)
            {
                x = ax + u * (bx + u * (cx + u * dx)); y = ay + u * (by + u * (cy + u * dy)); z = az + u * (bz + u * (cz + u * dz));
                float vx = bx + u * (2f * cx + u * 3f * dx), vy = by + u * (2f * cy + u * 3f * dy), vz = bz + u * (2f * cz + u * 3f * dz);
                float v = vx * vx + vy * vy + vz * vz;
                float g = v + x * (2f * cx + u * 6f * dx) + y * (2f * cy + u * 6f * dy) + z * (2f * cz + u * 6f * dz);
                if (g < 0.25f * v) g = v;
                if (g < 1e-9f) break;
                float next = u - (x * vx + y * vy + z * vz) / g;
                next = next < lo ? lo : next > hi ? hi : next;
                float step = next - u;
                u = next;
                if (step < 1e-5f && step > -1e-5f) break;
            }
            t = u;
            x = ax + u * (bx + u * (cx + u * dx)); y = ay + u * (by + u * (cy + u * dy)); z = az + u * (bz + u * (cz + u * dz));
            return (float)System.Math.Sqrt(x * x + y * y + z * z);
        }

        private static void NearestSelfCheck()
        {
            var straight = new Bezier4x3(new float3(0f, 0f, 0f), new float3(0f, 1f, 20f), new float3(0f, 2f, 40f), new float3(0f, 3f, 60f));
            var turn = new Bezier4x3(new float3(0f, 0f, 0f), new float3(0f, 0f, 11f), new float3(9f, 0f, 20f), new float3(20f, 0f, 20f));
            var back = new Bezier4x3(new float3(0f, 0f, 0f), new float3(0f, 0f, 12f), new float3(9f, 0f, 12f), new float3(9f, 0f, 0f)); // U-turn
            foreach (var road in new[] { straight, turn, back })
                for (float s = 0f; s <= 1f; s += 0.09f)
                    foreach (float side in new[] { -3f, 0f, 2f })
                    {
                        float3 p = MathUtils.Position(road, s) + new float3(side, 0f, 0f);
                        float want = MathUtils.Distance(road, p, out _), got = Nearest(road, p, out float t);
                        if (math.abs(got - want) > 0.05f || math.abs(math.distance(MathUtils.Position(road, t), p) - got) > 0.01f) throw new System.Exception($"nearest: {got:F2} m instead of {want:F2} m at {s:F2}, {side} m beside");
                    }
            Nearest(straight, new float3(0f, 0f, -5f), out float before);
            Nearest(straight, new float3(0f, 3f, 70f), out float past);
            if (before != 0f || past != 1f) throw new System.Exception("nearest: beyond the ends of a lane counts as on it");
        }

        private float LaneWidth(Entity lane) =>
            m_LkPrefab.TryGetComponent(lane, out var p) && m_LkNetLane.TryGetComponent(p.m_Prefab, out var d) ? d.m_Width : 0f;

        // Same values as VehicleOps.Width / Length.
        private float VehicleWidth(Entity v) =>
            m_LkPrefab.TryGetComponent(v, out var p) && m_LkGeometry.TryGetComponent(p.m_Prefab, out var g) ? g.m_Bounds.max.x - g.m_Bounds.min.x : 2f;

        private float VehicleLength(Entity v) =>
            (m_LkPrefab.TryGetComponent(v, out var p) && m_LkGeometry.TryGetComponent(p.m_Prefab, out var g) ? g.m_Size.z : 4.5f) + (HasTrailer(v) ? 4f : 0f); // camper, caravan, semi: count the trailer too

        private bool HasTrailer(Entity v) => m_LkLayout.TryGetBuffer(v, out var layout) && layout.Length > 1;

        private float Speed(Entity v) => m_LkMoving.TryGetComponent(v, out var m) ? math.length(m.m_Velocity) : 0f;

        private float Braking(Entity car) =>
            m_LkPrefab.TryGetComponent(car, out var p) && m_LkCarData.TryGetComponent(p.m_Prefab, out var d) ? math.max(1f, d.m_Braking) : 5f;

        /// <summary>Metres from the vehicle to <paramref name="other"/> along the vehicle's heading.</summary>
        private float Along(Entity v, Entity other)
        {
            // Without a position (being deleted): far behind, so every caller drops it.
            if (!m_LkTransform.TryGetComponent(v, out var tr) || !m_LkTransform.TryGetComponent(other, out var to)) return -100000f;
            return math.dot(to.m_Position - tr.m_Position, math.forward(tr.m_Rotation));
        }

        /// <summary>
        /// A normal road user that makes room: a car on a lane without emergency lights. Ambulances on a normal
        /// transport or returning count too; they used to be excluded and then blocked the gap for everyone behind.
        /// </summary>
        private bool IsCivilian(Entity car) =>
            m_LkCar.TryGetComponent(car, out var c) && (c.m_Flags & CarFlags.Emergency) == 0 && m_LkCurrent.HasComponent(car) && !m_LkDeleted.HasComponent(car);

        /// <summary>
        /// A bus only stops, it never moves aside: it fills its lane, so a sideways target while it creeps turns it
        /// across the road. The emergency vehicle goes around it (AroundBuses, or the oncoming overtake).
        /// </summary>
        private bool IsBus(Entity car) => m_LkBus.HasComponent(car);

        /// <summary>A trailer is listed on lanes by itself; the vehicle pulling it is the one that steers.</summary>
        private Entity Tractor(Entity v) =>
            !m_LkCar.HasComponent(v) && m_LkController.TryGetComponent(v, out var c) ? c.m_Controller : v;

        /// <summary>Metres a car can move from its lane centre to the lane edge without leaving it; into a free parking space beside it when held.</summary>
        private float EdgeShift(Entity car)
        {
            if (IsBus(car)) return 0f;
            var cl = EntityManager.GetComponentData<CarCurrentLane>(car);
            return WithPark(car, math.max(0f, LaneWidth(cl.m_Lane) * 0.5f - VehicleWidth(car) * 0.5f - 0.05f));
        }

        /// <summary>Metres left on the current lane in driving direction.</summary>
        private float RemainingDistance(CarCurrentLane lane)
        {
            if (!m_LkCurve.TryGetComponent(lane.m_Lane, out var curve)) return 0f;
            float len = curve.m_Length;
            bool forward = lane.m_CurvePosition.z >= lane.m_CurvePosition.x;
            return len * (forward ? 1f - lane.m_CurvePosition.x : lane.m_CurvePosition.x);
        }

        private float LaneRemaining(Entity lane, float pos) =>
            m_LkCurve.TryGetComponent(lane, out var curve) ? curve.m_Length * (1f - pos) : 0f;

        private void Freeze(Entity car)
        {
            if (!m_LkNavigation.TryGetComponent(car, out var nav)) return;
            nav.m_MaxSpeed = 0f; // CarMoveSystem brakes to a stop
            m_LkNavigation[car] = nav;
        }

        private void CapSpeed(Entity car, float max)
        {
            if (!m_LkNavigation.TryGetComponent(car, out var nav) || nav.m_MaxSpeed <= max) return;
            nav.m_MaxSpeed = max;
            m_LkNavigation[car] = nav;
        }

        /// <summary>
        /// v2: drives past a car that stays in the lane lists. Vanilla then limits us to what it allows behind that car,
        /// so this puts back the speed we could drive without it: at most one vanilla update of acceleration above the
        /// current speed, <paramref name="cap"/>, the curves ahead, the end of the path, <paramref name="room"/> metres to
        /// something at <paramref name="roomSpeed"/> we must not pass, and with <paramref name="signals"/> the next signal
        /// that is not green. Only for a blocker the caller knows is out of our way; any other blocker keeps vanilla's speed.
        /// </summary>
        private void RaiseSpeed(Entity e, CarCurrentLane lane, float cap, float room, float roomSpeed, bool signals)
        {
            var em = EntityManager;
            var prefab = em.GetComponentData<Game.Prefabs.PrefabRef>(e).m_Prefab;
            if (!em.HasComponent<CarNavigation>(e) || !em.HasComponent<Game.Prefabs.CarData>(prefab)) return;
            var car = em.GetComponentData<Game.Prefabs.CarData>(prefab);
            float braking = math.max(1f, car.m_Braking);
            float max = math.min(cap, ApproachSpeed(room, roomSpeed, braking));

            float d = 0f, look = cap * cap / (2f * braking) + 10f;
            void Lane(Entity l, float metres, CarLaneFlags flags)
            {
                if (em.HasComponent<CarLane>(l))
                {
                    var data = em.GetComponentData<CarLane>(l);
                    // Curves only: the vehicle may drive faster than the sign (cap decides).
                    max = math.min(max, ApproachSpeed(d, Game.Vehicles.VehicleUtils.GetMaxDriveSpeed(car, cap, data.m_Curviness), braking));
                }
                if (signals && em.HasComponent<LaneSignal>(l))
                {
                    var signal = em.GetComponentData<LaneSignal>(l).m_Signal;
                    if (signal != LaneSignalType.Go && signal != LaneSignalType.None) max = math.min(max, ApproachSpeed(d - 2f - VehicleLength(e) * 0.5f, 0f, braking));
                }
                d += metres;
                if ((flags & (CarLaneFlags.EndOfPath | CarLaneFlags.ParkingSpace | CarLaneFlags.TransformTarget | CarLaneFlags.Waypoint)) != 0)
                    max = math.min(max, ApproachSpeed(d - 2f, 0f, braking));
            }
            float Metres(Entity l, float from, float to) => em.HasComponent<Curve>(l) ? em.GetComponentData<Curve>(l).m_Length * math.abs(to - from) : 0f;
            Lane(lane.m_Lane, Metres(lane.m_Lane, lane.m_CurvePosition.x, lane.m_CurvePosition.z), lane.m_LaneFlags);
            if (em.HasBuffer<CarNavigationLane>(e))
            {
                var nav = em.GetBuffer<CarNavigationLane>(e, true);
                for (int k = 0; k < nav.Length && d < look; k++) Lane(nav[k].m_Lane, Metres(nav[k].m_Lane, nav[k].m_CurvePosition.x, nav[k].m_CurvePosition.y), nav[k].m_Flags);
            }

            float speed = RaisedSpeed(Speed(e), car.m_Acceleration, max);
            var n = em.GetComponentData<CarNavigation>(e);
            if (n.m_MaxSpeed < 0f || n.m_MaxSpeed >= speed) return; // reversing, or vanilla already allows it
            // Vanilla put the point it steers to one step ahead at the lower speed; at the higher one the vehicle would
            // overshoot it and turn back. It moves on along the lane by the distance gained (a few metres: straight enough).
            if (em.HasComponent<Curve>(lane.m_Lane))
            {
                float3 ahead = math.normalizesafe(MathUtils.Tangent(em.GetComponentData<Curve>(lane.m_Lane).m_Bezier, lane.m_CurvePosition.x));
                n.m_TargetPosition += ahead * ((lane.m_CurvePosition.z >= lane.m_CurvePosition.x ? 1f : -1f) * (speed - n.m_MaxSpeed) * VanillaStep);
            }
            n.m_MaxSpeed = speed;
            em.SetComponentData(e, n);
        }

        private const float VanillaStep = 4f / 15f; // seconds between two vanilla updates of one car

        /// <summary>Highest speed now that still brakes to <paramref name="then"/> within <paramref name="metres"/>, with one vanilla update of reaction time.</summary>
        private static float ApproachSpeed(float metres, float then, float braking)
        {
            if (metres >= 10000f) return float.MaxValue;
            float step = braking * VanillaStep;
            return math.max(0f, math.sqrt(step * step + 2f * braking * math.max(0f, metres) + then * then) - step);
        }

        private static float RaisedSpeed(float current, float acceleration, float max) => math.max(0f, math.min(max, current + acceleration * VanillaStep));

        /// <summary>
        /// Takes a vehicle and its trailers out of the lane lists, so an emergency vehicle no longer brakes for it.
        /// Vanilla re-lists it only when it moves, so <paramref name="track"/> puts it back once nobody hides it any
        /// more (RestoreHidden, Corridor.cs); the obstacle pass restores its vehicle itself.
        /// </summary>
        private void RemoveFromLanes(Entity car, bool track = true)
        {
            var em = EntityManager;
            if (track) m_Hidden[car] = m_Frame;
            var cl = em.GetComponentData<CarCurrentLane>(car);
            Remove(cl.m_Lane, car);
            Remove(cl.m_ChangeLane, car);
            if (!em.HasBuffer<LayoutElement>(car)) return;
            using var layout = em.GetBuffer<LayoutElement>(car, true).ToNativeArray(Allocator.Temp);
            foreach (var le in layout)
            {
                if (le.m_Vehicle == car || !em.HasComponent<CarTrailerLane>(le.m_Vehicle)) continue;
                var tl = em.GetComponentData<CarTrailerLane>(le.m_Vehicle);
                Remove(tl.m_Lane, le.m_Vehicle);
                Remove(tl.m_NextLane, le.m_Vehicle);
            }
            void Remove(Entity l, Entity v) { VehicleOps.Unlist(em, l, v); }
        }

        // Lane position targets eased per vehicle; vanilla pulls a driving car's value back towards [-0.5, 0.5] on each
        // navigation update, so easing from the stored value would never get there.
        private readonly Dictionary<Entity, (float value, int frame)> m_Eased = new Dictionary<Entity, (float, int)>();

        private const float LateralStep = 0.035f; // metres per frame (~2 m/s) a driving vehicle's lateral target moves

        // Vanilla moves each car only every 16th frame (UpdateFrame groups), so a value up to EaseFresh frames old still counts.
        private const int EaseFresh = 32;

        /// <summary>Moves the stored target <paramref name="step"/> towards <paramref name="wanted"/> (0.02 per frame, ~0.3 per vanilla update).</summary>
        private float Ease(Entity v, float current, float wanted, float step = 0.02f)
        {
            float value = m_Eased.TryGetValue(v, out var x) && m_Frame - x.frame <= EaseFresh ? x.value : current;
            value += math.clamp(wanted - value, -step, step);
            m_Eased[v] = (value, m_Frame);
            return value;
        }

        private readonly Dictionary<Entity, (float step, int frame)> m_Slide = new Dictionary<Entity, (float, int)>(); // last slide step per vehicle

        private void CleanupEased()
        {
            if ((m_Frame & 63) != 0) return;
            m_Keys.Clear();
            foreach (var kv in m_Eased) if (m_Frame - kv.Value.frame > EaseFresh) m_Keys.Add(kv.Key);
            foreach (var v in m_Keys) m_Eased.Remove(v);
            m_Keys.Clear();
            foreach (var kv in m_Slide) if (m_Frame - kv.Value.frame > 2) m_Keys.Add(kv.Key);
            foreach (var v in m_Keys) m_Slide.Remove(v);
        }

        /// <summary>
        /// Target offset from the lane centre in traffic-frame metres; returns the current offset (same frame).
        /// <paramref name="slide"/> moves a standing car there (transform and its interpolation frames, so it glides
        /// instead of jumping): a standing car cannot steer. A driving vehicle only gets the eased target and steers.
        /// </summary>
        private float SetLateral(Entity v, ref CarCurrentLane cl, float metres, bool slide)
        {
            var em = EntityManager;
            if (!em.HasComponent<Curve>(cl.m_Lane)) return 0f;
            metres *= m_Side;
            var bez = em.GetComponentData<Curve>(cl.m_Lane).m_Bezier;
            var tr = em.GetComponentData<Transform>(v);
            // Measure from the lane point beside the vehicle, not at its curve position: on a curve that one can lie
            // ahead, and the along-road error would read as sideways offset and push the vehicle off the road.
            Nearest(bez, tr.m_Position, out float t);
            float3 centre = MathUtils.Position(bez, t);
            float2 tangent = math.normalizesafe(MathUtils.Tangent(bez, t).xz);
            float sign = math.dot(math.forward(tr.m_Rotation).xz, tangent) >= 0f ? 1f : -1f; // lane offsets are relative to the curve
            float2 right = MathUtils.Right(tangent) * sign;
            float room = math.max(0.1f, LaneWidth(cl.m_Lane) - VehicleWidth(v));
            float lateral = math.dot(tr.m_Position.xz - centre.xz, right);
            bool steer = UseV2 && cl.m_ChangeLane == Entity.Null;
            if (steer && !m_FreeEnd)
            {
                bool against = cl.m_CurvePosition.z < cl.m_CurvePosition.x;
                float heading = math.dot(math.normalizesafe(math.forward(tr.m_Rotation).xz), tangent) * (against ? -1f : cl.m_CurvePosition.z > cl.m_CurvePosition.x ? 1f : sign);
                if (Lost(heading, math.abs(metres - lateral), against ? 0f : (cl.m_CurvePosition.z - t) * math.max(1f, m_LkCurve[cl.m_Lane].m_Length), against)) return lateral * m_Side;
            }
            if (steer) metres = KeepProgress(v, ref cl, t, lateral, metres);
            float wanted = sign * metres / room;
            if (!slide)
            {
                cl.m_LanePosition = Ease(v, cl.m_LanePosition, wanted, LateralStep / room * (v == m_Driving ? m_Dt : 1)); // same sideways speed for every width
                if (steer) SteerWide(v, bez, tr, sign, cl.m_LanePosition * room * sign);
                return lateral * m_Side;
            }
            // Glide: speeds up over ~0.5 s to at most ~2 m/s sideways (60 fps) and slows down as it gets there.
            float prev = m_Slide.TryGetValue(v, out var p) && m_Frame - p.frame <= 2 ? p.step : 0f;
            float cap = math.min(0.03f, math.abs(prev) + 0.001f);
            float step = math.clamp((metres - lateral) * 0.05f, -cap, cap);
            m_Slide[v] = (step, m_Frame);
            if (v == m_Driving && math.abs(metres - lateral) > 0.02f) m_Slides = true;
            // Remembered for Ease: when the car drives off it keeps this target instead of swerving back.
            cl.m_LanePosition = wanted;
            m_Eased[v] = (wanted, m_Frame);
            if (math.abs(step) > 0.001f)
            {
                float3 shift = new float3(right.x, 0f, right.y) * step;
                Shift(v, shift);
                tr.m_Position += shift;
            }
            // Crawling: the glide moves it sideways, so it drives straight on. Vanilla would turn it back into its lane meanwhile.
            if (steer) SteerWide(v, bez, tr, sign, lateral + step);
            return (lateral + step) * m_Side;
        }

        /// <summary>
        /// v2: turned away from its lane, or so far beside it that no point on the rest of the lane lies ahead: only vanilla can
        /// turn it round. Steered along the road by us at the same time it never got to its lane and reversed again and again,
        /// drifting off up to 100 m.
        /// </summary>
        private static bool Lost(float heading, float off, float left, bool against) => heading < 0.5f || off > (against ? 1f : 4f) && left < 2.5f * off;

        /// <summary>
        /// v2: vanilla finds its place on the lane by the distance to the lane's own line. A vehicle as wide as its lane gets no
        /// sideways offset there, so beside the line it was "not there yet" for good: the point to steer to stayed behind,
        /// it braked, reversed and missed the next lane. Its place on the lane is moved along with it here. Returns the
        /// offset to drive: just before the lane's end no further out than vanilla accepts as having reached it.
        /// A narrower vehicle has its offset there, so this is only needed once it is a metre off that offset.
        /// </summary>
        // ponytail: a fire engine slower than ~20 km/h comes in up to 0.7 m on the last metres; own lane hand-over if it scrapes.
        private float KeepProgress(Entity v, ref CarCurrentLane cl, float t, float lateral, float metres)
        {
            if (cl.m_CurvePosition.z < cl.m_CurvePosition.x) return metres;
            float room = LaneWidth(cl.m_Lane) - VehicleWidth(v);
            bool narrow = !m_FreeEnd && room >= 0.1f;
            float off = math.abs(narrow ? lateral - cl.m_LanePosition * room : lateral);
            if (narrow && off < 1f) return metres;
            float length = math.max(1f, m_LkCurve[cl.m_Lane].m_Length), step = math.max(1f, Speed(v) * VanillaStep);
            // Far enough ahead that vanilla sees it in front of the vehicle, not beside it (it brakes for that).
            float x = Place(t + math.max(step, 2.5f * off) / length, cl.m_CurvePosition.z, m_LkNav.TryGetBuffer(v, out var nav) && nav.Length > 0 ? step / length : 0f);
            if (x > cl.m_CurvePosition.x)
            {
                cl.m_CurvePosition.x = x;
                cl.m_CurvePosition.y = math.max(x, cl.m_CurvePosition.y);
            }
            return !m_FreeEnd && !narrow && (cl.m_CurvePosition.z - t) * length < 10f ? math.clamp(metres, -0.8f * step, 0.8f * step) : metres;
        }

        /// <summary>
        /// Place on the lane, never beyond where the vehicle leaves it. Turning off in the middle of a segment (driveway) the
        /// last step is vanilla's: put there from beside the lane, it counted as at the end, stopped and never turned in.
        /// </summary>
        private static float Place(float wanted, float end, float step) => math.min(wanted, end > 0.99f ? end : end - step);

        /// <summary>Vanilla plans and moves this vehicle in this frame (every 16th). Only then its steering point counts.</summary>
        private bool MovesNow(Entity v) =>
            !EntityManager.HasComponent<Game.Simulation.UpdateFrame>(v) || EntityManager.GetSharedComponent<Game.Simulation.UpdateFrame>(v).m_Index == (m_Simulation.frameIndex & 15);

        /// <summary>
        /// v2: vanilla turns the lane position into metres with lane width minus vehicle width, which is nothing for a fire
        /// engine in a town lane, and pulls anything beyond the lane back towards it: vehicles leaned into their own lane.
        /// The point it steers to is moved over directly instead. Not between two moves: vanilla has to find the old point
        /// reached, or it does not go on along the lane.
        /// </summary>
        private void SteerWide(Entity v, Bezier4x3 bez, Transform tr, float sign, float metres)
        {
            var em = EntityManager;
            if (!em.HasComponent<CarNavigation>(v) || !MovesNow(v)) return;
            var nav = em.GetComponentData<CarNavigation>(v);
            if (!(nav.m_MaxSpeed > 0f)) return; // standing or reversing
            nav.m_TargetPosition = WideTarget(bez, nav.m_TargetPosition, tr.m_Position, sign, metres, math.max(1f, nav.m_MaxSpeed * VanillaStep));
            em.SetComponentData(v, nav);
        }

        private const float MaxSteer = 0.35f; // metres sideways per metre ahead
        private const float SteerTime = 0.8f; // seconds over which a driving vehicle closes most of its distance to its line

        /// <summary>
        /// The steering point on the way to the line <paramref name="metres"/> to the right (seen in driving direction) of the
        /// lane, at least <paramref name="ahead"/> metres (one vanilla update) in front of the vehicle. It closes only a share
        /// of the distance per update: aiming at the line itself swung the nose out and back every time.
        /// </summary>
        private static float3 WideTarget(Bezier4x3 bez, float3 target, float3 from, float sign, float metres, float ahead)
        {
            Nearest(bez, target, out float t);
            float2 dir = math.normalizesafe(MathUtils.Tangent(bez, t).xz) * sign, right = MathUtils.Right(dir);
            float3 p = MathUtils.Position(bez, t);
            // Sideways from the lane beside the vehicle: in a curve the lane ahead already points elsewhere.
            Nearest(bez, from, out float ft);
            float now = math.dot(from.xz - MathUtils.Position(bez, ft).xz, MathUtils.Right(math.normalizesafe(MathUtils.Tangent(bez, ft).xz) * sign));
            float along = math.dot(p.xz - from.xz, dir);
            // At most ~20 degrees off the road's direction: a slow vehicle told to go all the way over at once turned across it.
            float forward = math.max(along, ahead), reach = MaxSteer * forward;
            float share = math.min(1f, forward / math.max(4f, ahead / VanillaStep * SteerTime));
            p.xz += right * (now + math.clamp((metres - now) * share, -reach, reach));
            if (along < ahead) p.xz += dir * (ahead - along); // beside us: it would turn across the road or stop
            return p;
        }

        /// <summary>Moves a vehicle and its trailers sideways together (a trailer left behind would twist).</summary>
        private void Shift(Entity v, float3 shift)
        {
            ShiftOne(v, shift);
            if (!HasTrailer(v)) return;
            using var layout = EntityManager.GetBuffer<LayoutElement>(v, true).ToNativeArray(Allocator.Temp);
            foreach (var le in layout) if (le.m_Vehicle != v) ShiftOne(le.m_Vehicle, shift);
        }

        /// <summary>Moves one vehicle sideways, with its TransformFrame history (moving objects are drawn from it, else it snaps).</summary>
        private void ShiftOne(Entity v, float3 shift)
        {
            var em = EntityManager;
            if (!em.HasComponent<Transform>(v)) return;
            var tr = em.GetComponentData<Transform>(v);
            tr.m_Position += shift;
            em.SetComponentData(v, tr);
            if (!em.HasBuffer<TransformFrame>(v)) return;
            var frames = em.GetBuffer<TransformFrame>(v);
            for (int i = 0; i < frames.Length; i++) { var f = frames[i]; f.m_Position += shift; frames[i] = f; }
        }

        /// <summary>Same as SetLateral, writing the lane back to the car.</summary>
        private float Steer(Entity car, float metres, bool slide)
        {
            var cl = EntityManager.GetComponentData<CarCurrentLane>(car);
            float lateral = SetLateral(car, ref cl, metres, slide);
            EntityManager.SetComponentData(car, cl);
            return lateral;
        }

        /// <summary>
        /// All car lanes of the same road segment and carriageway that run in the direction of <paramref name="lane"/>
        /// at curve position <paramref name="t"/> (also turn lanes, which vanilla keeps in a separate SlaveLane group),
        /// with the closest curve position on each and the traffic-frame offset from <paramref name="lane"/>.
        /// Sorted from the centre-line side (index 0 = leftmost in right-hand traffic) to the kerb side.
        /// </summary>
        private List<(Entity lane, float pos, float offset)> Carriageway(Entity lane, float t)
        {
            var em = EntityManager;
            var result = new List<(Entity, float, float)>();
            if (!em.HasComponent<Owner>(lane) || !em.HasComponent<CarLane>(lane) || !em.HasComponent<Curve>(lane)) return result;
            var owner = em.GetComponentData<Owner>(lane).m_Owner;
            if (!em.HasBuffer<SubLane>(owner)) return result;
            ushort carriageway = em.GetComponentData<CarLane>(lane).m_CarriagewayGroup;
            var myCurve = em.GetComponentData<Curve>(lane).m_Bezier;
            float3 here = MathUtils.Position(myCurve, t);
            float3 dir = math.normalizesafe(MathUtils.Tangent(myCurve, t));
            float3 right = math.normalizesafe(math.cross(new float3(0f, 1f, 0f), dir)) * m_Side;

            foreach (var sl in em.GetBuffer<SubLane>(owner, true))
            {
                var c = sl.m_SubLane;
                if (!em.HasComponent<CarLane>(c) || !em.HasComponent<Curve>(c) || em.GetComponentData<CarLane>(c).m_CarriagewayGroup != carriageway) continue;
                if (c == lane) { result.Add((c, t, 0f)); continue; }
                // A master lane is the invisible lane of a lane group that paths use, lying between its real lanes:
                // counted as a lane it put an extra lane into every multi-lane carriageway.
                if (IsPedestrianStreet(em, c) || em.HasComponent<MasterLane>(c)) continue;
                var bez = em.GetComponentData<Curve>(c).m_Bezier;
                float dist = Nearest(bez, here, out float ct);
                if (dist > 12f || ct <= 0f || ct >= 1f) continue; // too far away, or the lane does not exist here
                if (math.dot(math.normalizesafe(MathUtils.Tangent(bez, ct)), dir) < 0.8f) continue; // other direction
                result.Add((c, ct, math.dot(MathUtils.Position(bez, ct) - here, right)));
            }
            result.Sort((a, b) => a.Item3.CompareTo(b.Item3));
            return result;
        }

        private const float ShoulderMargin = 0.3f; // a yielding car keeps this far from the road edge / median
        private const float ShoulderMax = 3f;      // sanity cap for odd compositions

        /// <summary>
        /// Highway shoulder next to <paramref name="lane"/> in metres: on the kerb side up to the road edge; on the
        /// centre side up to the road edge (one-way road) or half the median to the oncoming lanes (two-way road).
        /// 0 for other roads: there the kerb side is parking, bike lane or sidewalk.
        /// </summary>
        // ponytail: assumes the composition is centred on the edge curve (ignores m_MiddleOffset).
        private float ShoulderRoom(Entity lane, bool centre)
        {
            var em = EntityManager;
            if (!IsHighway(lane) || !em.HasComponent<Curve>(lane)) return 0f;
            var edge = em.GetComponentData<Owner>(lane).m_Owner;
            if (!em.HasComponent<Composition>(edge) || !em.HasComponent<Curve>(edge) || !em.HasBuffer<SubLane>(edge)) return 0f;
            var composition = em.GetComponentData<Composition>(edge).m_Edge;
            if (!em.HasComponent<Game.Prefabs.NetCompositionData>(composition)) return 0f;
            float half = em.GetComponentData<Game.Prefabs.NetCompositionData>(composition).m_Width * 0.5f;
            var bez = em.GetComponentData<Curve>(lane).m_Bezier;
            float3 p = MathUtils.Position(bez, 0.5f);
            float3 dir = math.normalizesafe(MathUtils.Tangent(bez, 0.5f));
            float3 right = math.normalizesafe(math.cross(new float3(0f, 1f, 0f), dir)) * m_Side;
            var edgeBez = em.GetComponentData<Curve>(edge).m_Bezier;
            Nearest(edgeBez, p, out float et);
            float3 mid = MathUtils.Position(edgeBez, et);
            float own = math.dot(p - mid, right), w = LaneWidth(lane) * 0.5f;
            float room;
            if (!centre) room = half - (own + w);
            else
            {
                float limit = -half; // one-way road: the road edge
                foreach (var sl in em.GetBuffer<SubLane>(edge, true))
                {
                    var c = sl.m_SubLane;
                    if (c == lane || !em.HasComponent<CarLane>(c) || !em.HasComponent<Curve>(c)) continue;
                    var cb = em.GetComponentData<Curve>(c).m_Bezier;
                    Nearest(cb, p, out float ct);
                    if (math.dot(math.normalizesafe(MathUtils.Tangent(cb, ct)), dir) > -0.8f) continue; // oncoming lanes only
                    float edgeOfOncoming = math.dot(MathUtils.Position(cb, ct) - mid, right) + LaneWidth(c) * 0.5f;
                    if (edgeOfOncoming < own) limit = math.max(limit, (edgeOfOncoming + own - w) * 0.5f); // share the median
                }
                room = own - w - limit;
            }
            return math.clamp(room - ShoulderMargin, 0f, ShoulderMax);
        }

        private const float WideWalk = 3f;     // a sidewalk this wide has room for cars making way
        private const float Footway = 1.2f;    // metres always left to pedestrians
        private const float WalkMax = 2f;      // cars never go further onto it

        private static float SidewalkSpare(float walk) => walk < WideWalk ? 0f : math.clamp(walk - Footway, 0f, WalkMax);

        /// <summary>
        /// v2, town roads: metres of paved sidewalk beside the outermost lane <paramref name="lane"/> that cars may use to
        /// make way, on its kerb side (<paramref name="kerb"/>) or, on a one-way road, the other side. 0 with grass or trees,
        /// with anything between lane and sidewalk (parking, bike lane, track), on bridges and in tunnels, with a narrow
        /// sidewalk. Stretches with a tree or bus shelter, or a bus stop (usable while empty), go to <paramref name="blocks"/>.
        /// </summary>
        // ponytail: lamp posts are not seen; per-car checks if that looks wrong.
        private float SidewalkRoom(Entity lane, bool kerb, List<WalkBlock> blocks)
        {
            var em = EntityManager;
            if (!UseV2 || !em.HasComponent<Curve>(lane)) return 0f;
            var edge = em.GetComponentData<Owner>(lane).m_Owner;
            if (!em.HasComponent<Composition>(edge) || !em.HasComponent<Curve>(edge) || !em.HasBuffer<SubLane>(edge)) return 0f;
            var composition = em.GetComponentData<Composition>(edge).m_Edge;
            if (!em.HasComponent<Game.Prefabs.NetCompositionData>(composition)) return 0f;
            var data = em.GetComponentData<Game.Prefabs.NetCompositionData>(composition);
            if ((data.m_Flags.m_General & (Game.Prefabs.CompositionFlags.General.Elevated | Game.Prefabs.CompositionFlags.General.Tunnel)) != 0) return 0f;

            var bez = em.GetComponentData<Curve>(lane).m_Bezier;
            var edgeBez = em.GetComponentData<Curve>(edge).m_Bezier;
            float3 p = MathUtils.Position(bez, 0.5f), dir = math.normalizesafe(MathUtils.Tangent(bez, 0.5f));
            float3 outward = math.normalizesafe(math.cross(new float3(0f, 1f, 0f), dir)) * m_Side * (kerb ? 1f : -1f);
            Nearest(edgeBez, p, out float et);
            float3 mid = MathUtils.Position(edgeBez, et);
            // Side flags follow the edge curve's own direction, not the lane's.
            bool right = math.dot(outward, math.cross(new float3(0f, 1f, 0f), MathUtils.Tangent(edgeBez, et))) > 0f;
            var side = right ? data.m_Flags.m_Right : data.m_Flags.m_Left;
            const Game.Prefabs.CompositionFlags.Side No = Game.Prefabs.CompositionFlags.Side.PrimaryBeautification | Game.Prefabs.CompositionFlags.Side.SecondaryBeautification
                | Game.Prefabs.CompositionFlags.Side.ParkingSpaces | Game.Prefabs.CompositionFlags.Side.SoundBarrier;
            if ((side & No) != 0) return 0f;

            float kerbLine = math.dot(p - mid, outward) + LaneWidth(lane) * 0.5f; // the lane's outer edge, from the road's middle
            bool walkway = false;
            foreach (var sl in em.GetBuffer<SubLane>(edge, true))
            {
                var c = sl.m_SubLane;
                if (c == lane || !em.HasComponent<EdgeLane>(c) || !em.HasComponent<Curve>(c) || em.HasComponent<MasterLane>(c)) continue;
                bool walk = em.HasComponent<Game.Net.PedestrianLane>(c);
                if (!walk && !em.HasComponent<CarLane>(c) && !em.HasComponent<Game.Net.ParkingLane>(c) && !em.HasComponent<Game.Net.TrackLane>(c)) continue;
                var cb = em.GetComponentData<Curve>(c).m_Bezier;
                Nearest(cb, mid, out float ct);
                float off = math.dot(MathUtils.Position(cb, ct) - mid, outward);
                if (off < kerbLine) continue;
                if (!walk) return 0f; // something drives or parks between us and the sidewalk
                walkway = true;
            }
            float room = walkway ? SidewalkSpare(data.m_Width * 0.5f - kerbLine) : 0f;
            if (room <= 0f) return 0f;

            m_Sidewalk ??= World.GetExistingSystemManaged<SidewalkParkingSystem>();
            if (m_Sidewalk == null) return 0f;
            float length = math.max(1f, em.GetComponentData<Curve>(lane).m_Length), beside = LaneWidth(lane) * 0.5f + room * 0.5f;
            int steps = math.max(1, (int)math.ceil(length / 6f)), free = 0, first = blocks.Count; // the other side's come before ours
            var stops = new List<Entity>();
            for (int i = 0; i < steps; i++)
            {
                float t = (i + 0.5f) / steps;
                float3 fwd = math.normalizesafe(MathUtils.Tangent(bez, t));
                float3 o = math.normalizesafe(math.cross(new float3(0f, 1f, 0f), fwd)) * m_Side * (kerb ? 1f : -1f);
                stops.Clear();
                // 5 m more at each end: half a car, and the way back to the lane before the obstacle.
                bool blocked = m_Sidewalk.SpotBlocked(MathUtils.Position(bez, t) + o * beside, length / steps + 10f, fwd, room, stops: stops);
                float from = i / (float)steps, to = (i + 1f) / steps;
                if (blocked) blocks.Add(new WalkBlock { From = from, To = to, On = true });
                else free++;
                if (!blocked) foreach (var stop in stops) blocks.Add(new WalkBlock { From = from, To = to, Stop = stop });
            }
            if (free > 0) return room;
            blocks.RemoveRange(first, blocks.Count - first);
            return 0f;
        }

        /// <summary>Carriageway at the vehicle's own position; empty when it drives its lane against the curve direction.</summary>
        private List<(Entity lane, float pos, float offset)> ParallelLanes(CarCurrentLane lane) =>
            lane.m_CurvePosition.z < lane.m_CurvePosition.x ? new List<(Entity, float, float)>() : Carriageway(lane.m_Lane, lane.m_CurvePosition.x);

        /// <summary>Two or more lanes in our direction. From the cached carriageway; roads without one (alleys) are measured.</summary>
        private bool MultiLane(CarCurrentLane lane)
        {
            if (lane.m_CurvePosition.z < lane.m_CurvePosition.x) return false;
            var cw = GetCw(lane.m_Lane);
            return cw != null ? !cw.TwoWay && cw.Lanes.Length > 1 : ParallelLanes(lane).Count > 1;
        }

        /// <summary>The oncoming car lane right next to us on the centre-line side, on the same road segment; Null if none.</summary>
        private Entity OncomingLane(Entity e, CarCurrentLane lane)
        {
            var em = EntityManager;
            if (!em.HasComponent<Owner>(lane.m_Lane)) return Entity.Null;
            var owner = em.GetComponentData<Owner>(lane.m_Lane).m_Owner;
            if (!em.HasBuffer<SubLane>(owner)) return Entity.Null;
            var tr = em.GetComponentData<Transform>(e);
            float3 heading = math.forward(tr.m_Rotation);
            float3 right = math.normalizesafe(math.cross(new float3(0f, 1f, 0f), heading)) * m_Side;
            foreach (var sl in em.GetBuffer<SubLane>(owner, true))
            {
                var c = sl.m_SubLane;
                if (c == lane.m_Lane || !em.HasComponent<CarLane>(c) || !em.HasComponent<Curve>(c) || !em.HasBuffer<LaneObject>(c)) continue;
                var bez = em.GetComponentData<Curve>(c).m_Bezier;
                Nearest(bez, tr.m_Position, out float t);
                if (math.dot(math.normalizesafe(MathUtils.Tangent(bez, t)), heading) > -0.8f) continue; // not oncoming
                float lateral = math.dot(MathUtils.Position(bez, t) - tr.m_Position, right);
                if (lateral < 0f && lateral >= -6f) return c;
            }
            return Entity.Null;
        }

        /// <summary>No other vehicle on the lane between <paramref name="behind"/> and <paramref name="ahead"/> metres from pos.</summary>
        private bool IsFreeWindow(Entity lane, float pos, Entity self, float behind, float ahead)
        {
            var em = EntityManager;
            if (!em.HasBuffer<LaneObject>(lane) || !em.HasComponent<Curve>(lane)) return false;
            float len = math.max(1f, em.GetComponentData<Curve>(lane).m_Length);
            float from = pos + behind / len, to = pos + ahead / len;
            foreach (var o in em.GetBuffer<LaneObject>(lane, true))
            {
                if (o.m_LaneObject == self) continue;
                if (o.m_CurvePosition.y >= from && o.m_CurvePosition.x <= to) return false;
            }
            return true;
        }

        // Behind: own length plus a gap, so we never cut in right in front of a truck cab next to our tail.
        /// <summary>
        /// Civilian cars waiting behind an emergency vehicle that stands in a car lane on scene change to a free parallel
        /// lane and repath from there, instead of waiting until vanilla turns them around.
        /// </summary>
        private void PassOnRoadObstacles()
        {
            var em = EntityManager;
            if (m_ObstaclePass.Count > 0) foreach (var v in new List<Entity>(m_ObstaclePass.Keys))
                if (!SidewalkParkingSystem.OnRoad.Contains(v)) EndObstaclePass(v, "emergency vehicle moved on");
            if (m_Queues.Count > 0 && (m_Frame & 63) == 0) foreach (var v in new List<Entity>(m_Queues.Keys)) if (!SidewalkParkingSystem.OnRoad.Contains(v)) m_Queues.Remove(v);
            foreach (var v in SidewalkParkingSystem.OnRoad)
            {
                if (!em.Exists(v) || !em.HasComponent<CarCurrentLane>(v)) continue;
                if (m_ObstaclePass.ContainsKey(v))
                {
                    // One bad pass must not stop all emergency driving (this runs first in every update): drop it, go on.
                    try { ContinueObstaclePass(v); }
                    catch (System.Exception ex) { Log.Warn(ex, $"pass around vehicle={v.Index} failed"); if (m_ObstaclePass.ContainsKey(v)) EndObstaclePass(v, "failed"); }
                    continue;
                }
                if (((v.Index + m_Frame) & 3) != 0) continue; // looking for waiting cars: every 4th frame is enough
                var road = em.GetComponentData<CarCurrentLane>(v).m_Lane;
                if (!em.HasBuffer<LaneObject>(road) || !em.HasComponent<Curve>(road)) continue;
                float laneLength = math.max(1f, em.GetComponentData<Curve>(road).m_Length);
                float vt = -1f;
                foreach (var o in em.GetBuffer<LaneObject>(road, true)) if (o.m_LaneObject == v) vt = o.m_CurvePosition.x;
                if (vt < 0f) continue;
                float view = UseV2 ? 50f : 30f; // v2: also cars still rolling up, so they swing out on the way instead of stopping first
                Entity first = Entity.Null; float firstBehind = float.MaxValue; // nearest car behind v (not of a call)
                bool rearmost = true; // no other vehicle of a call stands behind v: v is the back of the group
                using var objects = em.GetBuffer<LaneObject>(road, true).ToNativeArray(Allocator.Temp);
                foreach (var o in objects)
                {
                    var car = Tractor(o.m_LaneObject);
                    if (car == v || !em.HasComponent<Car>(car) || !UseV2 && Speed(car) > 2f || !em.HasComponent<CarCurrentLane>(car)) continue;
                    var cl = em.GetComponentData<CarCurrentLane>(car);
                    if (cl.m_Lane != road || cl.m_ChangeLane != Entity.Null) continue;
                    // ponytail: "behind" = up to view metres before v in the lane's driving direction.
                    float behind = (vt - o.m_CurvePosition.y) * laneLength * (cl.m_CurvePosition.z >= cl.m_CurvePosition.x ? 1f : -1f);
                    if (behind < 0f || behind > view) continue;
                    // Held units of a call lined up behind v never move: they are part of the obstacle, not traffic.
                    if (AtScene(car)) { rearmost = false; continue; }
                    if (behind < firstBehind) { firstBehind = behind; first = car; }
                    if (!IsCivilian(car) || Speed(car) > 2f || behind > 30f) continue; // lane changes below are for normal traffic only
                    var parallel = ParallelLanes(cl);
                    int me = parallel.FindIndex(p => p.lane == road);
                    if (me < 0) continue;
                    foreach (int k in new[] { me - 1, me + 1 })
                    {
                        if (k < 0 || k >= parallel.Count || !IsFree(parallel[k].lane, parallel[k].pos, car, 20f)) continue;
                        cl.m_ChangeLane = parallel[k].lane;
                        cl.m_ChangeProgress = 0f;
                        cl.m_LaneFlags |= Game.Vehicles.CarLaneFlags.IgnoreBlocker;
                        em.SetComponentData(car, cl);
                        if (em.HasComponent<Game.Pathfind.PathOwner>(car))
                        {
                            var po = em.GetComponentData<Game.Pathfind.PathOwner>(car);
                            po.m_State |= Game.Pathfind.PathFlags.Obsolete; // repath from the new lane
                            em.SetComponentData(car, po);
                        }
                        Log.Debug($"car={car.Index} changing lane to pass emergency vehicle={v.Index}");
                        break;
                    }
                }
                if (rearmost && first != Entity.Null && (UseV2 || Speed(first) < 1f)) TryStartObstaclePass(v, first);
            }
        }

        /// <summary>
        /// Parked at a call (Stopped): on the road on scene, held ambulance, held police/fire, NEF waiting on scene.
        /// Only stopped vehicles: those are the only ones whose lane-list entry we may take out and put back.
        /// </summary>
        private bool AtScene(Entity e) =>
            EntityManager.HasComponent<Stopped>(e) && !EntityManager.HasComponent<Deleted>(e)
            && (SidewalkParkingSystem.OnRoad.Contains(e) || CrewHoldSystem.Held.Contains(e)
                || ResponderDispatchSystem.HeldAt.ContainsKey(e) || NefDispatchSystem.NefByPatient.ContainsValue(e) || BusClosureSystem.Held.Contains(e));

        /// <summary>
        /// <paramref name="v"/> plus the standing call vehicles ahead of it on its lane, each within its length + 15 m of
        /// the previous one: the whole group is passed in one go. Last element = front of the group.
        /// </summary>
        private List<Entity> GroupAhead(Entity v)
        {
            var em = EntityManager;
            var block = new List<Entity> { v };
            var lane = em.GetComponentData<CarCurrentLane>(v).m_Lane;
            if (!em.HasBuffer<LaneObject>(lane)) return block;
            var ahead = new List<(Entity car, float along)>();
            using var objects = em.GetBuffer<LaneObject>(lane, true).ToNativeArray(Allocator.Temp);
            foreach (var o in objects)
            {
                var car = Tractor(o.m_LaneObject);
                if (car == v || !AtScene(car) || !em.HasComponent<Transform>(car) || Speed(car) > 0.5f || ahead.Exists(a => a.car == car)) continue;
                float along = Along(v, car);
                if (along > 0f) ahead.Add((car, along));
            }
            ahead.Sort((a, b) => a.along.CompareTo(b.along));
            float reach = 0f;
            var last = v;
            foreach (var (car, along) in ahead)
            {
                if (along - reach > (VehicleLength(last) + VehicleLength(car)) * 0.5f + 15f) break;
                block.Add(car); reach = along; last = car;
            }
            return block;
        }

        // ---- One lane per direction: pass a standing emergency vehicle on the oncoming lane ----

        private const int PassPatience = 480, PassTurn = 1200; // ~8 s until the oncoming lane is closed, ~20 s for the queue
        private class PassQueue { public int Since, Seen; public OncomingPass Lanes; }
        private readonly Dictionary<Entity, PassQueue> m_Queues = new Dictionary<Entity, PassQueue>(); // v2: standing vehicle -> cars waiting behind it
        private const int ObstaclePassMaxFrames = 900; // ~15 s, then the pass is given up
        private const float EmergencyLookout = 150f;   // emergency vehicles this close on either lane have priority

        private class ObstaclePass { public Entity Car; public OncomingPass Lanes; public List<Entity> Block; public bool Removed; public int Frames; public float Lateral; }
        private readonly Dictionary<Entity, ObstaclePass> m_ObstaclePass = new Dictionary<Entity, ObstaclePass>(); // standing vehicle -> car passing it

        /// <summary>
        /// One lane per direction, a vehicle stands in it on scene: the first car behind it (any car, also an emergency
        /// vehicle) passes on the oncoming lane - only if that lane is completely free and no emergency vehicle with
        /// lights is on either lane. Otherwise it waits behind. One car at a time.
        /// </summary>
        private void TryStartObstaclePass(Entity v, Entity car)
        {
            var em = EntityManager;
            var cl = em.GetComponentData<CarCurrentLane>(car);
            if (ParallelLanes(cl).Count > 1 || !em.HasComponent<EdgeLane>(cl.m_Lane)) return; // multi-lane: lane change above
            var oncoming = OncomingLane(car, cl);
            if (oncoming == Entity.Null || LaneWidth(oncoming) < 2f) return;
            // Room to get back in after the front of the group before the lane ends.
            var block = GroupAhead(v);
            var front = block[block.Count - 1];
            var fl = em.GetComponentData<CarCurrentLane>(front);
            if (fl.m_Lane != cl.m_Lane || RemainingDistance(fl) < VehicleLength(front) * 0.5f + VehicleLength(car) + 3f) return;
            if (EmergencyApproaching(car, v, cl.m_Lane, oncoming)) return;
            OncomingPass lanes = null;
            if (UseV2)
            {
                // v2: oncoming traffic without a gap would keep them here for good. After PassPatience the oncoming lane is
                // closed at its junctions until it is empty and the queue passes; after PassTurn it is the others' turn again.
                if (!m_Queues.TryGetValue(v, out var q) || m_Frame - q.Seen > 120 || m_Frame - q.Since > PassPatience + PassTurn || q.Lanes.Own != cl.m_Lane)
                    m_Queues[v] = q = new PassQueue { Since = m_Frame, Lanes = new OncomingPass { Own = cl.m_Lane, Oncoming = oncoming, Entries = OncomingEntries(oncoming) } };
                q.Seen = m_Frame;
                lanes = q.Lanes;
                if (m_Frame - q.Since > PassPatience) CloseOncoming(lanes);
            }
            lanes ??= new OncomingPass { Own = cl.m_Lane, Oncoming = oncoming, Entries = OncomingEntries(oncoming) };
            if (!OncomingClear(car, lanes)) return; // oncoming traffic: wait behind
            m_ObstaclePass[v] = new ObstaclePass { Car = car, Lanes = lanes, Block = block };
            Log.Debug($"car={car.Index} overtaking stopped emergency vehicles count={block.Count} first={v.Index} on oncoming lane");
        }

        /// <summary>An emergency vehicle with lights on our lane (behind us) or on the oncoming lane, within EmergencyLookout.</summary>
        private bool EmergencyApproaching(Entity car, Entity standing, Entity own, Entity oncoming)
        {
            var em = EntityManager;
            foreach (var lane in new[] { own, oncoming })
            {
                if (!em.HasBuffer<LaneObject>(lane)) continue;
                foreach (var o in em.GetBuffer<LaneObject>(lane, true))
                {
                    var other = Tractor(o.m_LaneObject);
                    // Held units on scene keep their lights on but go nowhere.
                    if (other == car || other == standing || AtScene(other) || !em.HasComponent<Car>(other) || !em.HasComponent<Transform>(other)) continue;
                    if ((em.GetComponentData<Car>(other).m_Flags & CarFlags.Emergency) == 0) continue;
                    float along = Along(car, other);
                    if (lane == own ? along < 0f && along > -EmergencyLookout : math.abs(along) < EmergencyLookout) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Swing out next to the standing vehicle, then take it out of the lane list (the passing car no longer brakes
        /// for it) while the cars behind wait; once passed, put it back. Same mechanics as OncomingOvertake.
        /// </summary>
        private void ContinueObstaclePass(Entity v)
        {
            var em = EntityManager;
            var p = m_ObstaclePass[v];
            var car = p.Car;
            if (++p.Frames > ObstaclePassMaxFrames || !em.Exists(car) || em.HasComponent<Deleted>(car) || !em.HasComponent<CarCurrentLane>(car))
            {
                EndObstaclePass(v, "aborted");
                return;
            }
            var cl = em.GetComponentData<CarCurrentLane>(car);
            var front = p.Block[p.Block.Count - 1]; // may have been destroyed meanwhile: nothing of it may be read before the check
            if (!em.Exists(front) || !em.HasComponent<Transform>(front) || cl.m_Lane != p.Lanes.Own
                || Along(car, front) < -(VehicleLength(front) * 0.5f + VehicleLength(car) * 0.5f + 2f))
            {
                EndObstaclePass(v, "passed"); // passed (or already on the next lane): vanilla steers it back into its lane
                return;
            }
            CloseOncoming(p.Lanes);   // cars about to turn into the oncoming lane wait
            YieldOncoming(car, cl);   // and late ones on it stop at their kerb
            float target = -(LaneWidth(p.Lanes.Own) + LaneWidth(p.Lanes.Oncoming)) * 0.5f;
            float lateral = SetLateral(car, ref cl, target, slide: Speed(car) < 0.5f && !p.Removed);
            em.SetComponentData(car, cl);
            p.Lateral = math.max(p.Lateral, math.abs(lateral));
            if (!p.Removed && math.abs(lateral) >= math.abs(target) * 0.5f)
            {
                // Halfway out: drive past the whole group (EndObstaclePass puts it back).
                foreach (var b in p.Block) if (b == v || AtScene(b) && em.HasComponent<CarCurrentLane>(b)) RemoveFromLanes(b, track: false);
                p.Removed = true;
            }
            if (!p.Removed || !em.HasBuffer<LaneObject>(p.Lanes.Own)) return;
            // Everyone else behind waits: with v out of the list they would drive through it.
            using var objects = em.GetBuffer<LaneObject>(p.Lanes.Own, true).ToNativeArray(Allocator.Temp);
            foreach (var o in objects)
            {
                var other = Tractor(o.m_LaneObject);
                if (other != car && !p.Block.Contains(other) && em.HasComponent<Car>(other) && em.HasComponent<Transform>(other) && Along(v, other) < 0f) Freeze(other);
            }
        }

        private void EndObstaclePass(Entity v, string why)
        {
            var em = EntityManager;
            var p = m_ObstaclePass[v];
            m_ObstaclePass.Remove(v);
            if (m_Queues.TryGetValue(v, out var q)) q.Seen = m_Frame; // the next one behind goes on in the same turn
            if (p.Removed)
                foreach (var b in p.Block)
                {
                    // Only still-parked vehicles: a moving one is re-listed by vanilla itself (a second entry would go stale).
                    if (!em.Exists(b) || em.HasComponent<Deleted>(b) || em.HasComponent<Moving>(b) || !em.HasComponent<Stopped>(b) || !em.HasComponent<CarCurrentLane>(b)) continue;
                    var lane = em.GetComponentData<CarCurrentLane>(b);
                    VehicleOps.Relist(em, lane.m_Lane, b, lane.m_CurvePosition.xy); // obstacle again for the next car
                }
            Log.Debug($"pass around vehicle={v.Index} ended: {why} car={p.Car.Index} frames={p.Frames} lateral={p.Lateral:0.0}m hidden={p.Removed}");
        }

        private bool IsFree(Entity lane, float pos, Entity self, float ahead) => IsFreeWindow(lane, pos, self, -(VehicleLength(self) + 3f), ahead);

        private bool IsNodeLane(Entity lane) =>
            m_LkOwner.TryGetComponent(lane, out var o) && m_LkNode.HasComponent(o.m_Owner);

        /// <summary>First node (junction) lane in the vehicle's navigation list.</summary>
        private Entity NextNodeLane(Entity e)
        {
            if (!m_LkNav.TryGetBuffer(e, out var nav)) return Entity.Null;
            for (int i = 0; i < nav.Length; i++) if (IsNodeLane(nav[i].m_Lane)) return nav[i].m_Lane;
            return Entity.Null;
        }

        private bool NavContains(Entity e, Entity laneEntity)
        {
            if (!m_LkNav.TryGetBuffer(e, out var nav)) return false;
            for (int i = 0; i < nav.Length; i++) if (nav[i].m_Lane == laneEntity) return true;
            return false;
        }

        /// <summary>A real junction lane that starts at the end of <paramref name="from"/> and ends where <paramref name="nodeLane"/> ends.</summary>
        private Entity ConnectionTowards(Entity from, Entity nodeLane)
        {
            var em = EntityManager;
            if (!em.HasComponent<Lane>(from) || !em.HasComponent<Curve>(nodeLane)) return Entity.Null;
            var node = em.GetComponentData<Owner>(nodeLane).m_Owner;
            if (!em.HasBuffer<SubLane>(node)) return Entity.Null;
            var end = em.GetComponentData<Lane>(from).m_EndNode;
            float3 exit = em.GetComponentData<Curve>(nodeLane).m_Bezier.d;
            foreach (var sl in em.GetBuffer<SubLane>(node, true))
            {
                var c = sl.m_SubLane;
                if (!em.HasComponent<Lane>(c) || !em.HasComponent<CarLane>(c) || !em.HasComponent<Curve>(c)) continue;
                if (!em.GetComponentData<Lane>(c).m_StartNode.EqualsIgnoreCurvePos(end)) continue;
                if (math.distance(em.GetComponentData<Curve>(c).m_Bezier.d, exit) < 8f) return c;
            }
            return Entity.Null;
        }
    }
}
