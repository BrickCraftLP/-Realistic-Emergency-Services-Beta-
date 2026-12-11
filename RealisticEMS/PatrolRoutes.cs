using Colossal.Entities;
using Colossal.Serialization.Entities;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Game.Vehicles;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using PoliceCar = Game.Vehicles.PoliceCar;
using PoliceStation = Game.Buildings.PoliceStation;
using Transform = Game.Objects.Transform;
using Edge = Game.Net.Edge;
using TripSource = Game.Objects.TripSource;

namespace RealisticEMS
{
    /// <summary>How much harder crime is to keep low (CrimePressureSystem). Vanilla = no extra crime.</summary>
    public enum CrimeDifficulty { Vanilla, Easy, Medium, Hard }

    /// <summary>One patrol route of a police station (buffer on the station). Stats included. Saved with the city.</summary>
    public struct PatrolRoute : IBufferElementData, ISerializable
    {
        private const int Version = 1;
        public int m_Id;
        public FixedString64Bytes m_Name;
        public uint m_Color;           // 0xRRGGBB
        public byte m_Mode;            // 0 = continuous (m_Cars cars always on it), 1 = timetable (a run every m_Interval hours)
        public byte m_Cars;            // continuous: cars at once; timetable: cars per departure
        public byte m_From, m_To;      // active hours [from, to); from == to = all day
        public byte m_Interval;        // timetable: hours between departures
        public byte m_StopMinutes;     // stand time at check stops
        public byte m_Enabled;
        public int m_Laps, m_Missed, m_Interrupts;
        public uint m_LastLap, m_LastDeparture;

        public void Serialize<TWriter>(TWriter w) where TWriter : IWriter
        {
            w.Write(Version); w.Write(m_Id); w.Write(m_Name.ToString()); w.Write(m_Color);
            w.Write(m_Mode); w.Write(m_Cars); w.Write(m_From); w.Write(m_To); w.Write(m_Interval); w.Write(m_StopMinutes); w.Write(m_Enabled);
            w.Write(m_Laps); w.Write(m_Missed); w.Write(m_Interrupts); w.Write(m_LastLap); w.Write(m_LastDeparture);
        }

        public void Deserialize<TReader>(TReader r) where TReader : IReader
        {
            r.Read(out int version); r.Read(out m_Id); r.Read(out string name); m_Name = name ?? ""; r.Read(out m_Color);
            r.Read(out m_Mode); r.Read(out m_Cars); r.Read(out m_From); r.Read(out m_To); r.Read(out m_Interval); r.Read(out m_StopMinutes); r.Read(out m_Enabled);
            r.Read(out m_Laps); r.Read(out m_Missed); r.Read(out m_Interrupts); r.Read(out m_LastLap); r.Read(out m_LastDeparture);
        }
    }

    /// <summary>Waypoint of a route (buffer on the station, all routes, in driving order): a road segment, optionally a check stop.</summary>
    public struct PatrolWaypoint : IBufferElementData, ISerializable
    {
        public int m_Route;
        public Entity m_Edge;
        public float m_Curve;
        public byte m_Stop; // stand minutes at this waypoint, 0 = drive through; 1 (old saves) = the route's default (PatrolRoutes.StopMinutes)
        public float3 m_Pos; // clicked point on a driving lane, like a bus line's waypoint: picks the side of the road. Zero = any lane (old saves, hotspot routes)
        public bool HasSide => math.any(m_Pos != 0f);

        // Old saves have no version here. Route ids are never negative, so a negative first number (~m_Route) marks the format with m_Pos.
        public void Serialize<TWriter>(TWriter w) where TWriter : IWriter { w.Write(~m_Route); w.Write(m_Edge); w.Write(m_Curve); w.Write(m_Stop); w.Write(m_Pos); }
        public void Deserialize<TReader>(TReader r) where TReader : IReader
        {
            r.Read(out m_Route); r.Read(out m_Edge); r.Read(out m_Curve); r.Read(out m_Stop);
            m_Pos = default;
            if (m_Route < 0) { m_Route = ~m_Route; r.Read(out m_Pos); }
        }
    }

    /// <summary>A police car driving a route. Saved, so cars keep their route after loading.</summary>
    public struct PatrolCar : IComponentData, ISerializable
    {
        public Entity m_Station;
        public int m_Route, m_Next, m_Done; // m_Next: waypoint it drives to; m_Done: waypoints reached in this lap
        public byte m_OneRun;               // timetable run: home after one lap
        public uint m_Sent, m_StopUntil;    // frame the current target was set; check stop: frame it drives on (0 = not stopped)
        public void Serialize<TWriter>(TWriter w) where TWriter : IWriter
        { w.Write(m_Station); w.Write(m_Route); w.Write(m_Next); w.Write(m_Done); w.Write(m_OneRun); w.Write(m_Sent); w.Write(m_StopUntil); }
        public void Deserialize<TReader>(TReader r) where TReader : IReader
        { r.Read(out m_Station); r.Read(out m_Route); r.Read(out m_Next); r.Read(out m_Done); r.Read(out m_OneRun); r.Read(out m_Sent); r.Read(out m_StopUntil); }
    }

    /// <summary>Route reading/writing on the station, and the lane a waypoint is on. The way between waypoints: PatrolLeg.</summary>
    public static class PatrolRoutes
    {
        /// <summary>Stand time of a waypoint in game minutes.</summary>
        public static int StopMinutes(PatrolWaypoint wp, PatrolRoute route) => wp.m_Stop == 1 ? route.m_StopMinutes : wp.m_Stop;

        public static readonly uint[] Palette = { 0x2f6fde, 0xd23c3c, 0x1f9d55, 0xe08a00, 0x8e44ad, 0x00a5a8, 0xd6338a, 0x6b7280 };
        public const float LapSpeed = 12f; // m/s, for the lap time estimate

        public static float FramesPerHour => 60f * OnSceneCareSystem.FramesPerGameMinute;

        /// <summary>Routes a station may run, by its patrol car slots: post 1, small 2, medium 3, large 4.</summary>
        public static int MaxRoutes(int carSlots) => carSlots <= 2 ? 1 : carSlots <= 5 ? 2 : carSlots <= 10 ? 3 : 4;

        /// <summary>Patrol cars the station may have out: slider (StationCaps) or its slots.</summary>
        public static int CarLimit(EntityManager em, Entity station)
        {
            int slots = StationFleetSystem.CarSlots(em, station);
            return em.TryGetComponent(station, out StationCaps c) && c.m_Cars >= 0 ? math.min(c.m_Cars, slots) : slots;
        }

        /// <summary>hour in [from, to), wrapping past midnight; from == to = all day.</summary>
        public static bool Active(int from, int to, float hour) =>
            from == to || (from < to ? hour >= from && hour < to : hour >= from || hour < to);

        /// <summary>Hours since the current timetable slot started (departures at from, from+interval, ...).</summary>
        public static float IntoSlot(int from, int interval, float hour) => ((hour - from + 24f) % 24f) % math.max(1, interval);

        public static bool TryGet(EntityManager em, Entity station, int id, out PatrolRoute route, List<PatrolWaypoint> wps)
        {
            route = default;
            wps?.Clear();
            if (!em.Exists(station) || !em.TryGetBuffer(station, true, out DynamicBuffer<PatrolRoute> routes)) return false;
            bool found = false;
            for (int i = 0; i < routes.Length; i++) if (routes[i].m_Id == id) { route = routes[i]; found = true; break; }
            if (!found) return false;
            if (wps != null && em.TryGetBuffer(station, true, out DynamicBuffer<PatrolWaypoint> all))
                for (int i = 0; i < all.Length; i++)
                    if (all[i].m_Route == id && em.Exists(all[i].m_Edge) && !em.HasComponent<Deleted>(all[i].m_Edge)) wps.Add(all[i]);
            return true;
        }

        public static void Set(EntityManager em, Entity station, PatrolRoute route)
        {
            if (!em.TryGetBuffer(station, false, out DynamicBuffer<PatrolRoute> routes)) return;
            for (int i = 0; i < routes.Length; i++) if (routes[i].m_Id == route.m_Id) { routes[i] = route; return; }
        }

        public static List<PatrolRoute> All(EntityManager em, Entity station)
        {
            var list = new List<PatrolRoute>();
            if (em.TryGetBuffer(station, true, out DynamicBuffer<PatrolRoute> routes)) for (int i = 0; i < routes.Length; i++) list.Add(routes[i]);
            return list;
        }

        /// <summary>New route with defaults: continuous, 1 car, all day, next palette colour. -1 if the station has no room.</summary>
        public static int Add(EntityManager em, Entity station)
        {
            var existing = All(em, station);
            if (existing.Count >= MaxRoutes(StationFleetSystem.CarSlots(em, station))) return -1;
            int id = existing.Count == 0 ? 1 : existing.Max(r => r.m_Id) + 1;
            var route = new PatrolRoute
            {
                m_Id = id, m_Name = Mod.T($"Streife {id}", $"Patrol {id}", $"Patrouille {id}", $"Patrulla {id}"),
                m_Color = Palette[(id - 1) % Palette.Length], m_Mode = 0, m_Cars = 1, m_From = 0, m_To = 0, m_Interval = 4, m_StopMinutes = 10, m_Enabled = 1,
            };
            // One buffer at a time: adding the second buffer invalidates the first one's handle.
            if (!em.HasBuffer<PatrolWaypoint>(station)) em.AddBuffer<PatrolWaypoint>(station);
            (em.HasBuffer<PatrolRoute>(station) ? em.GetBuffer<PatrolRoute>(station) : em.AddBuffer<PatrolRoute>(station)).Add(route);
            return id;
        }

        public static void Remove(EntityManager em, Entity station, int id)
        {
            if (em.TryGetBuffer(station, false, out DynamicBuffer<PatrolRoute> routes))
                for (int i = routes.Length - 1; i >= 0; i--) if (routes[i].m_Id == id) routes.RemoveAt(i);
            SetWaypoints(em, station, id, new List<PatrolWaypoint>());
        }

        public static void SetWaypoints(EntityManager em, Entity station, int id, List<PatrolWaypoint> points)
        {
            if (!em.TryGetBuffer(station, false, out DynamicBuffer<PatrolWaypoint> all)) return;
            for (int i = all.Length - 1; i >= 0; i--) if (all[i].m_Route == id) all.RemoveAt(i);
            foreach (var p in points) { var q = p; q.m_Route = id; all.Add(q); }
        }

        // ---- side of the road: the lane nearest to the clicked point, like vanilla's RouteToolSystem ----

        /// <summary>Car lane of the road nearest to pos. Multi-lane directions count as one (their master lane), which is also what a path can end on.</summary>
        public static bool NearestLane(EntityManager em, Entity edge, float3 pos, out Entity lane, out float t)
        {
            lane = Entity.Null; t = 0f;
            if (!em.TryGetBuffer(edge, true, out DynamicBuffer<Game.Net.SubLane> lanes)) return false;
            float best = float.MaxValue;
            for (int i = 0; i < lanes.Length; i++)
            {
                if (!Usable(em, lanes[i], out var c)) continue;
                float dist = Colossal.Mathematics.MathUtils.Distance(c.m_Bezier, pos, out float at);
                if (dist < best) { best = dist; lane = lanes[i].m_SubLane; t = at; }
            }
            return lane != Entity.Null;
        }

        /// <summary>A lane a patrol car's path can start or end on.</summary>
        public static bool Usable(EntityManager em, Game.Net.SubLane sub, out Curve curve)
        {
            curve = default;
            var l = sub.m_SubLane;
            return (sub.m_PathMethods & PathMethod.Road) != 0 && !em.HasComponent<SlaveLane>(l)
                && em.TryGetComponent(l, out Game.Net.CarLane cl) && (cl.m_Flags & Game.Net.CarLaneFlags.Unsafe) == 0
                && em.TryGetComponent(l, out PrefabRef pr) && em.TryGetComponent(pr.m_Prefab, out CarLaneData d) && (d.m_RoadTypes & RoadTypes.Car) != 0
                && em.TryGetComponent(l, out curve);
        }

        /// <summary>Where the waypoint's dot is drawn.</summary>
        public static bool Position(EntityManager em, PatrolWaypoint wp, out float3 pos)
        {
            pos = wp.m_Pos;
            if (wp.HasSide) return true;
            if (!em.TryGetComponent(wp.m_Edge, out Curve c)) return false;
            pos = Colossal.Mathematics.MathUtils.Position(c.m_Bezier, wp.m_Curve);
            return true;
        }

        private static readonly Dictionary<(Entity, float3), Entity> Targets = new Dictionary<(Entity, float3), Entity>();

        /// <summary>
        /// What a route car drives to. A road or lane entity as target means "any lane of the road" to vanilla's pathfind; only
        /// RouteLane (what bus waypoints have) pins it to one lane, so a waypoint with a side gets a small helper entity with it.
        ///  - Owner = the road: if the lane is gone (road upgraded on the way), the pathfind falls back to the whole road.
        ///  - VerifiedPath: keeps RoutesModifiedSystem off it, which would treat it as a real line waypoint after loading.
        ///  - Never give it Created/Updated/Deleted: WaypointConnectionSystem expects a full waypoint then.
        ///  - Not saved (no PrefabRef): PatrolRouteSystem.Drive sends cars again whose target is gone after loading.
        /// </summary>
        public static Entity TargetOf(EntityManager em, PatrolWaypoint wp)
        {
            if (!wp.HasSide || !NearestLane(em, wp.m_Edge, wp.m_Pos, out var lane, out float t)) return wp.m_Edge;
            var key = (wp.m_Edge, wp.m_Pos);
            if (!Targets.TryGetValue(key, out var e) || !em.Exists(e))
            {
                Targets[key] = e = em.CreateEntity(ComponentType.ReadWrite<Game.Routes.RouteLane>(), ComponentType.ReadWrite<Owner>(), ComponentType.ReadWrite<Game.Routes.VerifiedPath>());
                em.SetComponentData(e, new Owner(wp.m_Edge));
            }
            em.SetComponentData(e, new Game.Routes.RouteLane(lane, lane, t, t));
            return e;
        }

        public static void ClearTargets(EntityManager em)
        {
            foreach (var e in Targets.Values) if (em.Exists(e)) em.DestroyEntity(e);
            Targets.Clear();
        }

        internal static void SelfCheck()
        {
            void Expect(bool ok, string what) { if (!ok) Log.Error("PatrolRoutes self-check failed: " + what); }
            Expect(Active(0, 0, 13.5f), "all day");
            Expect(Active(22, 6, 23f) && Active(22, 6, 3f) && !Active(22, 6, 12f), "night window wraps midnight");
            Expect(Active(6, 22, 6f) && !Active(6, 22, 22f), "day window is [from, to)");
            Expect(math.abs(IntoSlot(6, 4, 11.5f) - 1.5f) < 1e-4f, "timetable slot 10:00 -> 1.5 h in at 11:30");
            Expect(math.abs(IntoSlot(22, 3, 1f) - 0f) < 1e-4f, "slot across midnight: 22, 1, 4");
            Expect(MaxRoutes(1) == 1 && MaxRoutes(4) == 2 && MaxRoutes(8) == 3 && MaxRoutes(20) == 4, "route limit by car slots");
        }
    }

    /// <summary>
    /// Patrol routes (Setting.PatrolRoutes). Police stations run their routes like transit lines; route cars drive from waypoint
    /// to waypoint with Patrol purpose and no lights, so vanilla's PoliceCarAISystem lowers crime along every road they pass.
    ///  - Continuous: m_Cars cars loop the route while it is active (hours window), spaced over the waypoints.
    ///  - Timetable: every m_Interval hours m_Cars cars drive one lap and go home. No free car = missed departure.
    ///  - Check stops: the car stands the waypoint's minutes and lowers crime around the stop the whole time (longer stand = lower crime).
    ///  - A route car may be pulled to P0/P1 police calls and Delta/Echo ambulance or fire calls (PoliceDispatchSystem,
    ///    ResponderDispatchSystem); another car of the station then finishes the lap from where it left off.
    ///  - Shift end: the crew drives home and a fresh car takes over the same way.
    ///  - No vanilla patrols: only route cars patrol, every other car waits at its station for calls.
    ///  - Costs every game hour: route upkeep plus a cost per route car on the road.
    /// </summary>
    public partial class PatrolRouteSystem : GameSystemBase
    {
        private EntityQuery m_Stations, m_Cars, m_Requests, m_Config;
        private SimulationSystem m_Sim;
        private TimeSystem m_Time;
        private CitySystem m_City;
        private ResponderDispatchSystem m_Responders;
        private uint m_LastCost, m_LastSample;
        private readonly Dictionary<(Entity, int), (int next, int done)> m_Resume = new Dictionary<(Entity, int), (int, int)>();
        private readonly Dictionary<(Entity, int), uint> m_EmptySince = new Dictionary<(Entity, int), uint>();
        private readonly List<PatrolWaypoint> m_Wps = new List<PatrolWaypoint>();

        /// <summary>Current warning per route (unstaffed, missed departure), for the station panel and the tablet.</summary>
        public static readonly Dictionary<(Entity, int), string> Warnings = new Dictionary<(Entity, int), string>();
        /// <summary>Hourly crime level along the route (0-100 % of the maximum), last 24 samples, oldest first. Not saved.</summary>
        public static readonly Dictionary<(Entity, int), List<int>> Trend = new Dictionary<(Entity, int), List<int>>();
        /// <summary>Route cars on the road per route, refreshed every 64 frames.</summary>
        public static readonly Dictionary<(Entity, int), int> Running = new Dictionary<(Entity, int), int>();

        private const uint CheckFrames = 64, SentGrace = 30;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Sim = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_Time = World.GetOrCreateSystemManaged<TimeSystem>();
            m_City = World.GetOrCreateSystemManaged<CitySystem>();
            m_Responders = World.GetOrCreateSystemManaged<ResponderDispatchSystem>();
            m_Stations = GetEntityQuery(ComponentType.ReadOnly<PoliceStation>(), ComponentType.ReadOnly<PatrolRoute>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Cars = GetEntityQuery(ComponentType.ReadOnly<PatrolCar>(), ComponentType.ReadOnly<PoliceCar>(), ComponentType.Exclude<Deleted>());
            m_Requests = GetEntityQuery(ComponentType.ReadOnly<PolicePatrolRequest>(), ComponentType.Exclude<Deleted>());
            m_Config = GetEntityQuery(ComponentType.ReadOnly<PoliceConfigurationData>());
        }

        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            m_Resume.Clear(); m_EmptySince.Clear(); Warnings.Clear(); Trend.Clear(); Running.Clear(); PatrolLeg.Clear(EntityManager); PatrolRoutes.ClearTargets(EntityManager);
            m_LastCost = m_LastSample = 0;
        }

        private float Hour { get { var t = m_Time.GetCurrentDateTime(); return t.Hour + t.Minute / 60f; } }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            uint now = m_Sim.frameIndex;
            if (!Mod.Setting.PatrolRoutes) { if (now % 256 == 0 && !m_Cars.IsEmpty) ReleaseAll(); return; }
            Drive(now);
            if (now % CheckFrames != 0) return;
            SuppressVanillaPatrol();
            Schedule(now);
            Stops();
            Costs(now);
            Sample(now);
        }

        // ---- driving ----

        private void Drive(uint now)
        {
            var em = EntityManager;
            using var cars = m_Cars.ToEntityArray(Allocator.Temp);
            foreach (var car in cars)
            {
                if (!em.Exists(car)) continue;
                var pc = em.GetComponentData<PatrolCar>(car);
                if (!PatrolRoutes.TryGet(em, pc.m_Station, pc.m_Route, out var route, m_Wps) || m_Wps.Count == 0 || route.m_Enabled == 0) { Drop(car, pc); continue; }
                if (pc.m_Next >= m_Wps.Count) pc.m_Next = 0;
                var p = em.GetComponentData<PoliceCar>(car);
                if ((p.m_State & PoliceCarFlags.ShiftEnded) != 0) { HandOver(car, pc, false); continue; }
                if (Taken(car, p)) { HandOver(car, pc, true); continue; }
                // Lane targets are not saved: after loading the car gets its waypoint again before vanilla sends it home.
                if (pc.m_StopUntil == 0 && em.TryGetComponent(car, out Target target) && !em.Exists(target.m_Target))
                {
                    SendTo(car, PatrolRoutes.TargetOf(em, m_Wps[pc.m_Next]));
                    pc.m_Sent = now;
                    em.SetComponentData(car, pc);
                    continue;
                }
                if (em.HasComponent<TripSource>(car))
                {
                    // Check stop over (ours), or still leaving the station (vanilla's spawn timer).
                    if (pc.m_StopUntil == 0 || now < pc.m_StopUntil) continue;
                    ResponderDispatchSystem.ReleaseVehicle(em, car);
                    pc.m_StopUntil = 0;
                    Advance(car, ref pc, route, now);
                    continue;
                }
                if (now - pc.m_Sent < SentGrace || !Arrived(car, p)) continue;
                pc.m_Done++;
                var wp = m_Wps[pc.m_Next];
                CrimePressureSystem.Visited[wp.m_Edge] = now;
                int stand = PatrolRoutes.StopMinutes(wp, route);
                if (stand > 0)
                {
                    uint frames = (uint)(stand * OnSceneCareSystem.FramesPerGameMinute);
                    ResponderDispatchSystem.HoldVehicle(em, car, frames + 4096); // our timer ends the stop; vanilla's is only a fallback
                    pc.m_StopUntil = now + frames;
                    em.SetComponentData(car, pc);
                    continue;
                }
                Advance(car, ref pc, route, now);
            }
        }

        /// <summary>At the end of its path: vanilla turned it home (Returning) or has not yet.</summary>
        private bool Arrived(Entity car, PoliceCar p)
        {
            var em = EntityManager;
            if (!em.TryGetComponent(car, out PathOwner po) || (po.m_State & (PathFlags.Pending | PathFlags.Updated)) != 0) return false;
            if ((p.m_State & PoliceCarFlags.Returning) != 0) return true;
            return em.TryGetComponent(car, out CarCurrentLane lane) && VehicleUtils.PathEndReached(lane);
        }

        /// <summary>Next waypoint, or the lap is done: timetable runs and inactive routes go home, continuous ones go on.</summary>
        private void Advance(Entity car, ref PatrolCar pc, PatrolRoute route, uint now)
        {
            int n = m_Wps.Count;
            if (pc.m_Done >= n)
            {
                pc.m_Done = 0;
                route.m_Laps++; route.m_LastLap = now;
                PatrolRoutes.Set(EntityManager, pc.m_Station, route);
                if (pc.m_OneRun != 0 || !PatrolRoutes.Active(route.m_From, route.m_To, Hour) || route.m_Mode != 0) { Drop(car, pc); return; }
            }
            pc.m_Next = (pc.m_Next + 1) % n;
            SendTo(car, PatrolRoutes.TargetOf(EntityManager, m_Wps[pc.m_Next]));
            pc.m_Sent = now;
            EntityManager.SetComponentData(car, pc);
        }

        /// <summary>Like ResponderDispatchSystem.PickPolice: no vanilla jobs, new target, path from where it is.
        /// EndOfPath must go: vanilla would otherwise send it home again (or delete a returning car at its path end).</summary>
        private void SendTo(Entity car, Entity target)
        {
            var em = EntityManager;
            var p = em.GetComponentData<PoliceCar>(car);
            p.m_State &= ~(PoliceCarFlags.Returning | PoliceCarFlags.AtTarget);
            p.m_PurposeMask = PolicePurpose.Patrol; p.m_RequestCount = 0; p.m_TargetRequest = Entity.Null;
            em.SetComponentData(car, p);
            if (em.HasBuffer<ServiceDispatch>(car)) em.GetBuffer<ServiceDispatch>(car).Clear();
            if (em.TryGetComponent(car, out CarCurrentLane lane) && (lane.m_LaneFlags & Game.Vehicles.CarLaneFlags.EndOfPath) != 0)
            {
                lane.m_LaneFlags &= ~Game.Vehicles.CarLaneFlags.EndOfPath;
                em.SetComponentData(car, lane);
            }
            var po = em.GetComponentData<PathOwner>(car);
            var t = em.GetComponentData<Target>(car);
            VehicleUtils.SetTarget(ref po, ref t, target);
            em.SetComponentData(car, po);
            em.SetComponentData(car, t);
        }

        /// <summary>Pulled to a call: by PoliceDispatchSystem (emergency request), vanilla (accident target, lights) or ResponderDispatchSystem (purpose 0).</summary>
        private bool Taken(Entity car, PoliceCar p)
        {
            var em = EntityManager;
            if (p.m_PurposeMask == 0 || (p.m_State & PoliceCarFlags.AccidentTarget) != 0) return true;
            if (em.TryGetComponent(car, out Car c) && (c.m_Flags & CarFlags.Emergency) != 0) return true;
            if (em.HasComponent<PoliceHold>(car) || em.HasComponent<PoliceInjured>(car) || ResponderDispatchSystem.HeldAt.ContainsKey(car)) return true;
            if (em.TryGetBuffer(car, true, out DynamicBuffer<ServiceDispatch> d))
                for (int i = 0; i < d.Length; i++) if (em.HasComponent<Game.Simulation.PoliceEmergencyRequest>(d[i].m_Request)) return true;
            return false;
        }

        /// <summary>The car leaves the route; another car of the station finishes the lap from its next waypoint.</summary>
        private void HandOver(Entity car, PatrolCar pc, bool interrupt)
        {
            m_Resume[(pc.m_Station, pc.m_Route)] = (pc.m_Next, pc.m_Done);
            if (interrupt && PatrolRoutes.TryGet(EntityManager, pc.m_Station, pc.m_Route, out var route, null))
            {
                route.m_Interrupts++;
                PatrolRoutes.Set(EntityManager, pc.m_Station, route);
            }
            Log.Info($"patrol: car={car.Index} leaves route {pc.m_Route} of station={pc.m_Station.Index} ({(interrupt ? "called away" : "shift end")}), next waypoint {pc.m_Next}");
            Drop(car, pc);
        }

        /// <summary>Off the route. Vanilla then sends it home once it reaches its current target.</summary>
        private void Drop(Entity car, PatrolCar pc)
        {
            var em = EntityManager;
            if (pc.m_StopUntil != 0 && em.HasComponent<TripSource>(car)) ResponderDispatchSystem.ReleaseVehicle(em, car);
            em.RemoveComponent<PatrolCar>(car);
        }

        private void ReleaseAll()
        {
            using var cars = m_Cars.ToEntityArray(Allocator.Temp);
            foreach (var car in cars) Drop(car, EntityManager.GetComponentData<PatrolCar>(car));
        }

        // ---- schedule ----

        private void Schedule(uint now)
        {
            var em = EntityManager;
            float hour = Hour;
            var byRoute = new Dictionary<(Entity, int), List<(Entity car, PatrolCar pc)>>();
            using (var cars = m_Cars.ToEntityArray(Allocator.Temp))
                foreach (var c in cars)
                {
                    var pc = em.GetComponentData<PatrolCar>(c);
                    var key = (pc.m_Station, pc.m_Route);
                    if (!byRoute.TryGetValue(key, out var l)) byRoute[key] = l = new List<(Entity, PatrolCar)>();
                    l.Add((c, pc));
                }
            Running.Clear();
            foreach (var kv in byRoute) Running[kv.Key] = kv.Value.Count;

            using var stations = m_Stations.ToEntityArray(Allocator.Temp);
            foreach (var s in stations)
            {
                int free = FreeCars(s);
                foreach (var r in PatrolRoutes.All(em, s))
                {
                    var key = (s, r.m_Id);
                    if (!PatrolRoutes.TryGet(em, s, r.m_Id, out var route, m_Wps)) continue;
                    byRoute.TryGetValue(key, out var mine);
                    int running = mine?.Count ?? 0;
                    bool active = route.m_Enabled != 0 && m_Wps.Count > 0 && PatrolRoutes.Active(route.m_From, route.m_To, hour);
                    if (route.m_Mode == 0)
                    {
                        int want = active ? route.m_Cars : 0;
                        // Too many (cars lowered, window over): the extra ones finish their current leg and go home.
                        for (int i = running - 1; i >= want && mine != null; i--) { Drop(mine[i].car, mine[i].pc); running--; }
                        while (running < want && free > 0)
                        {
                            var taken = mine?.Select(m => m.pc.m_Next).ToList() ?? new List<int>();
                            if (Spawn(s, key, route, Spaced(running, route.m_Cars, m_Wps.Count, taken), false, now) == Entity.Null) break;
                            running++; free--;
                        }
                        Unstaffed(key, active && running < want, running, want, now);
                    }
                    else if (active)
                    {
                        // Interrupted run first, then the timetable.
                        if (m_Resume.ContainsKey(key) && free > 0 && Spawn(s, key, route, -1, true, now) != Entity.Null) free--;
                        float into = PatrolRoutes.IntoSlot(route.m_From, route.m_Interval, hour);
                        uint slotStart = now - (uint)math.min(now, into * PatrolRoutes.FramesPerHour);
                        if (route.m_LastDeparture < slotStart || route.m_LastDeparture == 0)
                        {
                            int sent = 0;
                            for (int i = 0; i < math.max(1, (int)route.m_Cars) && free > 0; i++)
                                if (Spawn(s, key, route, Spaced(i, route.m_Cars, m_Wps.Count, null), true, now) != Entity.Null) { sent++; free--; }
                            route.m_LastDeparture = now;
                            if (sent == 0)
                            {
                                route.m_Missed++;
                                Warnings[key] = Mod.T($"Abfahrt {Clock(hour - into)} ausgefallen: kein Wagen frei", $"Departure {Clock(hour - into)} missed: no car free",
                                    $"Départ {Clock(hour - into)} annulé : aucune voiture libre", $"Salida {Clock(hour - into)} perdida: ningún coche libre");
                                Log.Info($"patrol: station={s.Index} route {route.m_Id} departure missed (no free car)");
                            }
                            else Warnings.Remove(key);
                            PatrolRoutes.Set(em, s, route);
                        }
                    }
                    else Warnings.Remove(key);
                }
            }
        }

        /// <summary>Waypoint a new car starts at: evenly spread over the route, away from the cars already on it.</summary>
        internal static int Spaced(int k, int cars, int waypoints, List<int> taken)
        {
            for (int i = 0; i < math.max(1, cars); i++)
            {
                int idx = (k + i) % math.max(1, cars) * waypoints / math.max(1, cars);
                if (taken == null || !taken.Contains(idx)) return idx;
            }
            return 0;
        }

        private void Unstaffed((Entity, int) key, bool missing, int running, int want, uint now)
        {
            if (!missing) { m_EmptySince.Remove(key); Warnings.Remove(key); return; }
            if (!m_EmptySince.TryGetValue(key, out var since)) m_EmptySince[key] = since = now;
            if (now - since < 30 * OnSceneCareSystem.FramesPerGameMinute) return;
            Warnings[key] = running == 0
                ? Mod.T("Unbesetzt: kein Wagen frei", "Unstaffed: no car free", "Non pourvue : aucune voiture libre", "Sin cubrir: ningún coche libre")
                : Mod.T($"Unterbesetzt: {running} von {want} Wagen", $"Understaffed: {running} of {want} cars", $"Sous-effectif : {running} sur {want} voitures", $"Faltan coches: {running} de {want}");
        }

        private static string Clock(float hour) { hour = (hour % 24f + 24f) % 24f; return $"{(int)hour:00}:{(int)(hour % 1f * 60f):00}"; }

        /// <summary>Patrol cars the station still has: its limit minus cars on the road (parked ones stay in the count of vanilla's capacity).</summary>
        private int FreeCars(Entity station)
        {
            var em = EntityManager;
            int used = 0;
            if (em.TryGetBuffer(station, true, out DynamicBuffer<OwnedVehicle> owned))
                for (int i = 0; i < owned.Length; i++)
                {
                    var v = owned[i].m_Vehicle;
                    if (em.HasComponent<PoliceCar>(v) && !em.HasComponent<ParkedCar>(v) && !em.HasComponent<Helicopter>(v)) used++;
                }
            if ((em.GetComponentData<PoliceStation>(station).m_Flags & PoliceStationFlags.HasAvailablePatrolCars) == 0) return 0;
            return math.max(0, PatrolRoutes.CarLimit(em, station) - used);
        }

        /// <summary>A car from the station to its first waypoint. start -1 = resume an interrupted run.</summary>
        private Entity Spawn(Entity station, (Entity, int) key, PatrolRoute route, int start, bool oneRun, uint now)
        {
            int done = 0;
            if (start < 0 || m_Resume.ContainsKey(key))
            {
                if (m_Resume.TryGetValue(key, out var r)) { start = r.next; done = r.done; m_Resume.Remove(key); }
                if (start < 0) start = 0;
            }
            start = math.clamp(start, 0, m_Wps.Count - 1);
            var car = m_Responders.SpawnPolice(station, PatrolRoutes.TargetOf(EntityManager, m_Wps[start]), PolicePurpose.Patrol);
            if (car == Entity.Null) return Entity.Null;
            EntityManager.AddComponentData(car, new PatrolCar { m_Station = station, m_Route = route.m_Id, m_Next = start, m_Done = done, m_OneRun = (byte)(oneRun ? 1 : 0), m_Sent = now });
            Log.Info($"patrol: station={station.Index} route {route.m_Id} car={car.Index} starts at waypoint {start}{(done > 0 ? $" (takes over, {done} done)" : "")}");
            return car;
        }

        // ---- check stops: standing cars lower crime around them ----

        private void Stops()
        {
            var em = EntityManager;
            using var cars = m_Cars.ToEntityArray(Allocator.Temp);
            foreach (var car in cars)
            {
                var pc = em.GetComponentData<PatrolCar>(car);
                if (pc.m_StopUntil == 0 || !PatrolRoutes.TryGet(em, pc.m_Station, pc.m_Route, out _, m_Wps) || pc.m_Next >= m_Wps.Count) continue;
                float rate = em.TryGetComponent(em.GetComponentData<PrefabRef>(car).m_Prefab, out PoliceCarData d) ? d.m_CrimeReductionRate : 0f;
                CrimePressureSystem.Reduce(em, m_Wps[pc.m_Next].m_Edge, rate * 0.25f, m_Sim.frameIndex);
            }
        }

        // ---- vanilla patrols: none, only route cars patrol ----

        /// <summary>Vanilla's patrol requests (CrimeAccumulationSystem asks for a patrol at high crime) are dropped: the other
        /// cars stay at their station for calls. Emergency requests (crime scenes, accidents) are untouched.</summary>
        private void SuppressVanillaPatrol()
        {
            if (!m_Requests.IsEmpty) EntityManager.AddComponent<Deleted>(m_Requests);
        }

        // ---- costs and statistics ----

        public static int CostPerDay(PatrolRoute r, int cars) => r.m_Enabled == 0 ? 0
            : Mod.Setting.PatrolRouteUpkeep + (int)math.round(cars * Mod.Setting.PatrolCarHourCost * ActiveHours(r));

        private static float ActiveHours(PatrolRoute r) => r.m_From == r.m_To ? 24f : (r.m_To - r.m_From + 24) % 24;

        private void Costs(uint now)
        {
            uint hour = (uint)PatrolRoutes.FramesPerHour;
            if (now - m_LastCost < hour) return;
            if (m_LastCost == 0) { m_LastCost = now; return; } // not right after loading
            m_LastCost = now;
            var em = EntityManager;
            int cost = 0;
            using (var stations = m_Stations.ToEntityArray(Allocator.Temp))
                foreach (var s in stations)
                    foreach (var r in PatrolRoutes.All(em, s))
                        if (r.m_Enabled != 0) cost += Mod.Setting.PatrolRouteUpkeep / 24 + (Running.TryGetValue((s, r.m_Id), out var n) ? n : 0) * Mod.Setting.PatrolCarHourCost;
            var city = m_City.City;
            if (cost <= 0 || city == Entity.Null || !em.TryGetComponent(city, out Game.City.PlayerMoney money)) return;
            money.Subtract(cost);
            em.SetComponentData(city, money);
        }

        private void Sample(uint now)
        {
            if (now - m_LastSample < (uint)PatrolRoutes.FramesPerHour && m_LastSample != 0) return;
            m_LastSample = now;
            var em = EntityManager;
            float max = m_Config.IsEmptyIgnoreFilter ? 100000f : m_Config.GetSingleton<PoliceConfigurationData>().m_MaxCrimeAccumulation;
            using var stations = m_Stations.ToEntityArray(Allocator.Temp);
            foreach (var s in stations)
                foreach (var r in PatrolRoutes.All(em, s))
                {
                    if (!PatrolRoutes.TryGet(em, s, r.m_Id, out _, m_Wps) || m_Wps.Count == 0) continue;
                    var key = (s, r.m_Id);
                    if (!Trend.TryGetValue(key, out var list)) Trend[key] = list = new List<int>();
                    list.Add((int)math.round(100f * CrimeAlong(em, PatrolLeg.Path(em, m_Wps).edges) / max));
                    if (list.Count > 24) list.RemoveAt(0);
                }
        }

        /// <summary>Mean crime of the buildings along the road segments.</summary>
        public static float CrimeAlong(EntityManager em, List<Entity> edges)
        {
            float sum = 0f; int n = 0;
            foreach (var e in edges)
            {
                if (!em.TryGetBuffer(e, true, out DynamicBuffer<ConnectedBuilding> b)) continue;
                for (int i = 0; i < b.Length; i++) if (em.TryGetComponent(b[i].m_Building, out CrimeProducer cp)) { sum += cp.m_Crime; n++; }
            }
            return n == 0 ? 0f : sum / n;
        }

        /// <summary>Share of the route's road segments a police car drove along in the last 4 game hours, 0-100.</summary>
        public static int Coverage(List<Entity> edges, uint now)
        {
            if (edges.Count == 0) return 0;
            uint window = (uint)(4 * PatrolRoutes.FramesPerHour);
            int seen = edges.Count(e => CrimePressureSystem.Visited.TryGetValue(e, out var v) && now - v < window);
            return 100 * seen / edges.Count;
        }
    }

    /// <summary>
    /// Harder crime (Setting.CrimeDifficulty), on top of vanilla's CrimeAccumulationSystem, for every crime producing building:
    ///  - police coverage alone counts less (Medium: half as effective),
    ///  - roads no police car drove along for 6 game hours get extra crime,
    ///  - extra crime at night (22-6),
    ///  - displacement: roads next to recently patrolled ones, but not patrolled themselves, get some extra crime.
    /// Police cars driving without lights record the road segments they pass (Visited), also used for route coverage.
    /// </summary>
    public partial class CrimePressureSystem : GameSystemBase
    {
        /// <summary>Road segment -> frame a police car last drove along it (without lights). Not saved: after loading every road counts as just patrolled.</summary>
        public static readonly Dictionary<Entity, uint> Visited = new Dictionary<Entity, uint>();
        private EntityQuery m_Buildings, m_Police, m_Config;
        private SimulationSystem m_Sim;
        private TimeSystem m_Time;
        private int m_Slice;
        private uint m_Start;
        private readonly HashSet<Entity> m_PatrolledNodes = new HashSet<Entity>();
        private const int Slices = 32;
        private const uint Every = 64;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Sim = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_Time = World.GetOrCreateSystemManaged<TimeSystem>();
            m_Buildings = GetEntityQuery(ComponentType.ReadWrite<CrimeProducer>(), ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PrefabRef>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Police = GetEntityQuery(ComponentType.ReadOnly<PoliceCar>(), ComponentType.ReadOnly<CarCurrentLane>(), ComponentType.ReadOnly<Car>(), ComponentType.Exclude<ParkedCar>(), ComponentType.Exclude<Deleted>());
            m_Config = GetEntityQuery(ComponentType.ReadOnly<PoliceConfigurationData>());
        }

        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            Visited.Clear(); m_Start = 0; m_Slice = 0;
        }

        /// <summary>Extra crime factors (coverage, unpatrolled, night, displaced) per difficulty, times the building's base crime rate.</summary>
        internal static (float cover, float unvisited, float night, float displaced) Factors(CrimeDifficulty d) => d switch
        {
            CrimeDifficulty.Easy => (0.5f, 0.25f, 0.15f, 0.1f),
            CrimeDifficulty.Medium => (1f, 0.5f, 0.3f, 0.25f),
            CrimeDifficulty.Hard => (1.5f, 1f, 0.6f, 0.5f),
            _ => (0f, 0f, 0f, 0f),
        };

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            uint now = m_Sim.frameIndex;
            if (m_Start == 0) m_Start = now;
            if (now % 16 == 0) Track(now);
            if (now % 4096 == 0) Prune();
            if (now % Every != 0 || Mod.Setting.CrimeDifficulty == CrimeDifficulty.Vanilla || m_Config.IsEmptyIgnoreFilter) return;
            Pressure(now);
        }

        private void Track(uint now)
        {
            var em = EntityManager;
            using var cars = m_Police.ToEntityArray(Allocator.Temp);
            foreach (var c in cars)
            {
                if ((em.GetComponentData<Car>(c).m_Flags & CarFlags.Emergency) != 0) continue;
                var lane = em.GetComponentData<CarCurrentLane>(c).m_Lane;
                if (em.TryGetComponent(lane, out Game.Common.Owner o) && em.HasComponent<Edge>(o.m_Owner)) Visited[o.m_Owner] = now;
            }
        }

        private void Prune()
        {
            var em = EntityManager;
            foreach (var e in Visited.Keys.Where(e => !em.Exists(e)).ToList()) Visited.Remove(e);
        }

        private float LastVisitAge(Entity edge, uint now) => Visited.TryGetValue(edge, out var v) ? now - v : now - m_Start;

        private void Pressure(uint now)
        {
            var em = EntityManager;
            var f = Factors(Mod.Setting.CrimeDifficulty);
            var config = m_Config.GetSingleton<PoliceConfigurationData>();
            float hour = m_Time.GetCurrentDateTime().Hour;
            bool night = hour >= 22 || hour < 6;
            float recent = 2f * PatrolRoutes.FramesPerHour, stale = 6f * PatrolRoutes.FramesPerHour;
            if (m_Slice == 0)
            {
                m_PatrolledNodes.Clear();
                foreach (var kv in Visited)
                    if (now - kv.Value < recent && em.TryGetComponent(kv.Key, out Edge e)) { m_PatrolledNodes.Add(e.m_Start); m_PatrolledNodes.Add(e.m_End); }
            }
            using var all = m_Buildings.ToEntityArray(Allocator.Temp);
            int from = all.Length * m_Slice / Slices, to = all.Length * (m_Slice + 1) / Slices;
            m_Slice = (m_Slice + 1) % Slices;
            float dayShare = (float)Every * Slices / TimeSystem.kTicksPerDay; // each building is visited once per Every*Slices frames
            for (int i = from; i < to; i++)
            {
                var b = all[i];
                float rate = Rate(em, em.GetComponentData<PrefabRef>(b).m_Prefab);
                if (rate <= 0f) continue;
                var building = em.GetComponentData<Building>(b);
                var edge = building.m_RoadEdge;
                if (edge == Entity.Null) continue;
                float g = 1f;
                if (em.TryGetBuffer(edge, true, out DynamicBuffer<Game.Net.ServiceCoverage> cov))
                    g = 5f / (5f + NetUtils.GetServiceCoverage(cov, CoverageService.Police, building.m_CurvePosition));
                float age = LastVisitAge(edge, now);
                float sum = f.cover * (1f - g) + (age > stale ? f.unvisited : 0f) + f.night * HotspotSystem.TimeFactor(em, b, night);
                if (age > recent && em.TryGetComponent(edge, out Edge ed) && (m_PatrolledNodes.Contains(ed.m_Start) || m_PatrolledNodes.Contains(ed.m_End))) sum += f.displaced;
                if (sum <= 0f) continue;
                if (em.HasComponent<Game.Buildings.TransportStation>(b)) sum *= 2f; // train / metro stations are always more criminal (shown by HotspotSystem)
                var cp = em.GetComponentData<CrimeProducer>(b);
                cp.m_Crime = math.min(config.m_MaxCrimeAccumulation, cp.m_Crime + rate * sum * dayShare);
                em.SetComponentData(b, cp);
            }
        }

        /// <summary>Vanilla's base crime per day of a building (CrimeAccumulationSystem.GetBuildingCrimeIncreasePerDay, without modifiers).</summary>
        private static float Rate(EntityManager em, Entity prefab)
        {
            if (em.TryGetComponent(prefab, out SpawnableBuildingData s))
                return em.TryGetComponent(s.m_ZonePrefab, out CrimeAccumulationData z) ? z.m_CrimeRate : 0f;
            if (em.TryGetComponent(prefab, out ServiceObjectData so))
                return em.TryGetComponent(so.m_Service, out CrimeAccumulationData sv) ? sv.m_CrimeRate : 0f;
            return 0f;
        }

        /// <summary>Check stop: lowers crime of the buildings on the stop's road and the roads meeting it, and counts them as patrolled.</summary>
        public static void Reduce(EntityManager em, Entity edge, float amount, uint now)
        {
            if (amount <= 0f || !em.TryGetComponent(edge, out Edge e)) return;
            var edges = new HashSet<Entity> { edge };
            foreach (var n in new[] { e.m_Start, e.m_End })
                if (em.TryGetBuffer(n, true, out DynamicBuffer<ConnectedEdge> conn))
                    for (int i = 0; i < conn.Length; i++) edges.Add(conn[i].m_Edge);
            foreach (var x in edges)
            {
                Visited[x] = now;
                if (!em.TryGetBuffer(x, true, out DynamicBuffer<ConnectedBuilding> b)) continue;
                using var buildings = b.ToNativeArray(Allocator.Temp); // SetComponentData below must not run while the buffer is open
                foreach (var cb in buildings)
                    if (em.TryGetComponent(cb.m_Building, out CrimeProducer cp) && cp.m_Crime > 0f)
                    {
                        cp.m_Crime = math.max(0f, cp.m_Crime - amount);
                        em.SetComponentData(cb.m_Building, cp);
                    }
            }
        }

        internal static void SelfCheck()
        {
            var m = Factors(CrimeDifficulty.Medium);
            if (Factors(CrimeDifficulty.Vanilla).cover != 0f || !(Factors(CrimeDifficulty.Hard).unvisited > m.unvisited && m.unvisited > Factors(CrimeDifficulty.Easy).unvisited))
                Log.Error("CrimePressureSystem self-check failed: difficulty factors not ordered");
        }
    }
}
