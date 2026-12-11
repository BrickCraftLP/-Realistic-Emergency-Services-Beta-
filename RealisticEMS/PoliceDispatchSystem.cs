using Colossal.Entities;
using Colossal.Serialization.Entities;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Events;
using Game.Net;
using Game.Objects;
using Game.Pathfind;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Game.Vehicles;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using PoliceCar = Game.Vehicles.PoliceCar;
using PoliceStation = Game.Buildings.PoliceStation;
using Prison = Game.Buildings.Prison;
using Transform = Game.Objects.Transform;

namespace RealisticEMS
{
    /// <summary>Police call state on the call site (building / road of the AccidentSite): current priority and when the scene clears.</summary>
    public struct PoliceCall : IComponentData, ISerializable
    {
        public const byte Changed = 1; // priority changed on the way
        public byte m_Prio, m_Flags;
        public ushort m_ClearMin;      // on-scene time of this call type, game minutes
        public uint m_ClearAt;         // frame the scene is done; 0 = not secured yet
        public void Serialize<TWriter>(TWriter w) where TWriter : IWriter { w.Write(m_Prio); w.Write(m_Flags); w.Write(m_ClearMin); w.Write(m_ClearAt); }
        public void Deserialize<TReader>(TReader r) where TReader : IReader { r.Read(out m_Prio); r.Read(out m_Flags); r.Read(out m_ClearMin); r.Read(out m_ClearAt); }
    }

    /// <summary>Patrol car held on scene until m_Until (TripSource keeps vanilla off it). Saved, so a held car is released after loading too.</summary>
    public struct PoliceHold : IComponentData, ISerializable
    {
        public Entity m_Site;
        public uint m_Until;
        public void Serialize<TWriter>(TWriter w) where TWriter : IWriter { w.Write(m_Site); w.Write(m_Until); }
        public void Deserialize<TReader>(TReader r) where TReader : IReader { r.Read(out m_Site); r.Read(out m_Until); }
    }

    /// <summary>An officer of this car got hurt: the car is out of service until m_Until (one shift).</summary>
    public struct PoliceInjured : IComponentData, ISerializable
    {
        public uint m_Until;
        public void Serialize<TWriter>(TWriter w) where TWriter : IWriter => w.Write(m_Until);
        public void Deserialize<TReader>(TReader r) where TReader : IReader => r.Read(out m_Until);
    }

    /// <summary>What a police call is: priority (P0-P4), code suffix, reason, on-scene time.</summary>
    public struct PoliceCallType
    {
        public int Prio, ClearMin;
        public string SuffixDe, SuffixEn, ReasonDe, ReasonEn;
        public bool Violent; // officers can get hurt
        public bool Report;  // offender gone: report taking
        public string Suffix => Mod.T(SuffixDe, SuffixEn);
        public string Reason => Mod.T(ReasonDe, ReasonEn) + (Report ? Mod.T(" – Anzeige", " – report") : "");
        public string Code(int prio) => $"PD-P{prio}-{Suffix}";
        /// <summary>Level letter for the UI colours and stats buckets: P0 E, P1 D, P2 C, P3 B, P4 A.</summary>
        public static string Level(int prio) => "EDCBA"[math.clamp(prio, 0, 4)].ToString();
    }

    /// <summary>
    /// Police dispatch by priority (Setting.PoliceDispatch). Vanilla's emergency requests (crime scenes, traffic accidents) are
    /// claimed before PoliceEmergencyDispatchSystem sees them, the way vanilla itself dispatches: Dispatched(handler) on the request
    /// plus ServiceDispatch in the handler's buffer. Vanilla's car AI then drives there and secures the scene as usual.
    ///  - P1/P2: patrol cars and free cars (returning or parked at a station), never cars on another call.
    ///  - P3/P4: free cars only (returning or parked), no patrol cars; P4 drives without blue lights.
    ///  - P0 (cardiac arrest, ResponderDispatchSystem): nearest 3 cars, may pull cars off P2-P4 calls (PullablePrio).
    /// No car allowed: the request waits on itself (its own ServiceDispatch buffer, so vanilla's handler check passes) and is retried.
    /// On scene the car is held for the call type's clear time; then rarely an officer is hurt and the car is out for a shift.
    /// Prisoner transport (Setting.PoliceTransporter): an arrest on scene calls a prison van of the city theme (EU/US) from the
    /// nearest prison. It drives to the scene, the prisoner changes over from the patrol car and the van takes them to the car's
    /// station (jail; vanilla's vans take sentenced ones on to the prison). The patrol car is free at the handover.
    /// Personnel costs (station base + per officer, 6 or 8 per car by shift model) are charged every game hour.
    /// </summary>
    public partial class PoliceDispatchSystem : GameSystemBase
    {
        private EntityQuery m_New, m_Claimed, m_Cars, m_Stations, m_Calls, m_Held, m_Injured;
        private SimulationSystem m_Sim;
        private TransportVehicleSelectData m_VanSelect;
        private EntityQuery m_VanSelectQuery, m_Prisons;
        private Game.City.CityConfigurationSystem m_CityConfig;
        private sealed class Van { public Entity E; public uint At; public int Tries; }
        private readonly Dictionary<Entity, Van> m_Vans = new Dictionary<Entity, Van>(); // held police car -> its prison van
        private CitySystem m_City;
        private RoadReachSystem m_Reach;
        private TimeSystem m_Time;
        private Unity.Mathematics.Random m_Random = new Unity.Mathematics.Random(0x5eed1u);
        private readonly Dictionary<Entity, uint> m_AssignedAt = new Dictionary<Entity, uint>(); // request -> frame we gave it a handler
        private uint m_LastCost;
        private const uint CheckFrames = 16, Grace = 128; // vanilla needs a few frames to move a request from station to the new car

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Sim = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_City = World.GetOrCreateSystemManaged<CitySystem>();
            m_Reach = World.GetOrCreateSystemManaged<RoadReachSystem>();
            m_Time = World.GetOrCreateSystemManaged<TimeSystem>();
            m_New = GetEntityQuery(ComponentType.ReadOnly<PoliceEmergencyRequest>(), ComponentType.ReadOnly<ServiceRequest>(), ComponentType.Exclude<Dispatched>(), ComponentType.Exclude<Deleted>());
            m_Claimed = GetEntityQuery(ComponentType.ReadOnly<PoliceEmergencyRequest>(), ComponentType.ReadOnly<Dispatched>(), ComponentType.Exclude<Deleted>());
            m_Cars = GetEntityQuery(ComponentType.ReadOnly<PoliceCar>(), ComponentType.ReadOnly<Owner>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Stations = GetEntityQuery(ComponentType.ReadOnly<PoliceStation>(), ComponentType.ReadOnly<OwnedVehicle>(), ComponentType.ReadOnly<Transform>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Calls = GetEntityQuery(ComponentType.ReadOnly<PoliceCall>(), ComponentType.Exclude<Deleted>());
            m_Held = GetEntityQuery(ComponentType.ReadOnly<PoliceHold>(), ComponentType.Exclude<Deleted>());
            m_Injured = GetEntityQuery(ComponentType.ReadOnly<PoliceInjured>(), ComponentType.Exclude<Deleted>());
            m_CityConfig = World.GetOrCreateSystemManaged<Game.City.CityConfigurationSystem>();
            m_VanSelect = new TransportVehicleSelectData(this);
            m_VanSelectQuery = GetEntityQuery(TransportVehicleSelectData.GetEntityQueryDesc());
            m_Prisons = GetEntityQuery(ComponentType.ReadOnly<Prison>(), ComponentType.ReadOnly<Transform>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        }

        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            m_AssignedAt.Clear(); m_Vans.Clear(); m_LastCost = 0;
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            uint now = m_Sim.frameIndex;
            Costs(now);
            if (!Mod.Setting.PoliceDispatch) { if (now % 256 == 0) Off(); return; }
            Claim(now);
            if (now % CheckFrames != 0) return;
            Redispatch(now);
            Scenes(now);
            Injuries(now);
        }

        // ---- call types ----

        /// <summary>What vanilla's emergency at this site is. Robbery is the only vanilla crime: the kind picked at the call (CrimeCall), else the building type tells what it looks like.</summary>
        public static PoliceCallType Classify(EntityManager em, Entity site)
        {
            em.TryGetComponent(site, out AccidentSite a);
            if ((a.m_Flags & AccidentSiteFlags.CrimeScene) != 0)
            {
                bool done = (a.m_Flags & AccidentSiteFlags.CrimeFinished) != 0; // offender gone: report taking, lower priority, shorter
                if (em.TryGetComponent(site, out CrimeCall cc) && cc.m_Kind != 0) return CrimeTypes.Type((CrimeKind)cc.m_Kind, done);
                switch (CrimeTypes.ClassOf(em, site))
                {
                    case 0: return CrimeTypes.Type(CrimeKind.ShopRobbery, done);
                    case 1: return CrimeTypes.Type(CrimeKind.Burglary, done);
                    case 2: return CrimeTypes.Type(CrimeKind.Theft, done);
                    case 3: return CrimeTypes.Type(CrimeKind.BreakIn, done);
                    default: return CrimeTypes.Type(CrimeKind.Robbery, done);
                }
            }
            if ((a.m_Flags & AccidentSiteFlags.TrafficAccident) != 0)
            {
                bool highway = em.TryGetComponent(site, out PrefabRef pr) && em.TryGetComponent<RoadData>(pr.m_Prefab, out var rd) && (rd.m_Flags & Game.Prefabs.RoadFlags.UseHighwayRules) != 0;
                return highway
                    ? new PoliceCallType { Prio = 2, SuffixDe = "VUAB", SuffixEn = "HWY", ReasonDe = "Verkehrsunfall Autobahn", ReasonEn = "Highway collision", ClearMin = 45 }
                    : new PoliceCallType { Prio = 3, SuffixDe = "VU", SuffixEn = "RTC", ReasonDe = "Verkehrsunfall", ReasonEn = "Traffic accident", ClearMin = 30 };
            }
            return new PoliceCallType { Prio = 4, SuffixDe = "ALLG", SuffixEn = "GEN", ReasonDe = "Polizeieinsatz", ReasonEn = "Police call", ClearMin = 20 };
        }

        /// <summary>Current priority of the call this car drives to or stands at (PoliceCall on its site); -1 = none of ours.</summary>
        public static int PrioOf(EntityManager em, Entity car)
        {
            var site = SiteOf(em, car);
            return site != Entity.Null && em.TryGetComponent(site, out PoliceCall c) ? c.m_Prio : -1;
        }

        /// <summary>Site of the emergency request at the head of the car's dispatch buffer, or of its hold.</summary>
        public static Entity SiteOf(EntityManager em, Entity car)
        {
            if (em.TryGetComponent(car, out PoliceHold h)) return h.m_Site;
            if (!em.TryGetBuffer(car, true, out DynamicBuffer<ServiceDispatch> d) || d.Length == 0) return Entity.Null;
            return em.TryGetComponent(d[0].m_Request, out PoliceEmergencyRequest r) ? r.m_Site : Entity.Null;
        }

        /// <summary>P0 may pull a car off a call of this priority or lower urgency (P2-P4), never off P0/P1.</summary>
        public static bool PullablePrio(int prio) => prio >= 2;

        // ---- dispatch ----

        private void Claim(uint now)
        {
            if (m_New.IsEmpty) return;
            var em = EntityManager;
            using var reqs = m_New.ToEntityArray(Allocator.Temp);
            foreach (var req in reqs)
            {
                if ((em.GetComponentData<ServiceRequest>(req).m_Flags & ServiceRequestFlags.Reversed) != 0) continue; // a station / car asking for work: vanilla's
                var site = em.GetComponentData<PoliceEmergencyRequest>(req).m_Site;
                if (!em.TryGetComponent(site, out AccidentSite a) || (a.m_Flags & (AccidentSiteFlags.Secured | AccidentSiteFlags.RequirePolice)) != AccidentSiteFlags.RequirePolice) continue; // vanilla drops it
                if (!em.TryGetComponent(site, out PoliceCall call))
                {
                    if (Mod.Setting.CrimeTypes && (a.m_Flags & AccidentSiteFlags.CrimeScene) != 0)
                    {
                        bool hunt = ManhuntSystem.Kinds.TryGetValue(a.m_Event, out var huntKind); if (hunt) ManhuntSystem.Kinds.Remove(a.m_Event); // manhunt scene: same kind as the crime they fled, no new victim or damage
                        var kind = hunt && huntKind != 0 ? (CrimeKind)huntKind : CrimeTypes.Pick(CrimeTypes.ClassOf(em, site), CrimeTypes.Night(m_Time.GetCurrentDateTime().Hour), m_Random.NextFloat());
                        if (hunt) Convoy(req, site);
                        if (em.HasComponent<CrimeCall>(site)) em.SetComponentData(site, new CrimeCall { m_Kind = (byte)kind });
                        else em.AddComponentData(site, new CrimeCall { m_Kind = (byte)kind });
                        if (!hunt) CrimeTypes.Effects(em, site, kind, ref m_Random);
                    }
                    var type = Classify(em, site);
                    call = new PoliceCall { m_Prio = (byte)type.Prio, m_ClearMin = (ushort)type.ClearMin };
                    em.AddComponentData(site, call);
                    Log.Debug($"police call site={site.Index} {type.Code(type.Prio)} {type.ReasonEn}");
                }
                Assign(req, site, call.m_Prio, now);
            }
        }

        /// <summary>Manhunt: more cars to the scene. Extra requests like vanilla's own; Claim hands each one a car.</summary>
        private void Convoy(Entity req, Entity site)
        {
            var em = EntityManager;
            var pr = em.GetComponentData<PoliceEmergencyRequest>(req);
            for (int i = 1; i < Mod.Setting.ManhuntCars; i++)
            {
                var r = em.CreateEntity(typeof(ServiceRequest), typeof(PoliceEmergencyRequest), typeof(RequestGroup));
                em.SetComponentData(r, pr);
                em.SetComponentData(r, new RequestGroup(4u));
            }
            Log.Info($"manhunt: {Mod.Setting.ManhuntCars} cars to site={site.Index}");
        }

        /// <summary>Requests whose handler lost them (car pulled to a P0 call, station without a car) or that wait for a car get another try.</summary>
        private void Redispatch(uint now)
        {
            var em = EntityManager;
            using var reqs = m_Claimed.ToEntityArray(Allocator.Temp);
            foreach (var req in reqs)
            {
                var handler = em.GetComponentData<Dispatched>(req).m_Handler;
                var site = em.GetComponentData<PoliceEmergencyRequest>(req).m_Site;
                if (!em.TryGetComponent(site, out PoliceCall call)) continue; // not ours
                bool waiting = handler == req;
                if (!waiting)
                {
                    if (m_AssignedAt.TryGetValue(req, out var at) && now - at < Grace) continue;
                    if (Handles(handler, req)) continue;
                }
                Assign(req, site, call.m_Prio, now);
            }
            foreach (var gone in new List<Entity>(m_AssignedAt.Keys)) if (!em.Exists(gone)) m_AssignedAt.Remove(gone);
        }

        private bool Handles(Entity handler, Entity req)
        {
            if (!EntityManager.TryGetBuffer(handler, true, out DynamicBuffer<ServiceDispatch> d)) return false;
            for (int i = 0; i < d.Length; i++) if (d[i].m_Request == req) return true;
            return false;
        }

        private void Assign(Entity req, Entity site, int prio, uint now)
        {
            var em = EntityManager;
            if (em.HasBuffer<PathElement>(req)) em.RemoveComponent<PathElement>(req); // vanilla's path from some other origin
            if (em.HasComponent<PathInformation>(req)) em.RemoveComponent<PathInformation>(req);
            var (car, station, parked) = Pick(site, prio);
            Entity handler;
            if (car != Entity.Null) { em.GetBuffer<ServiceDispatch>(car).Add(new ServiceDispatch(req)); handler = car; }
            else if (station != Entity.Null)
            {
                em.GetBuffer<ServiceDispatch>(station).Add(new ServiceDispatch(req));
                // Origin = this parked car: vanilla's SpawnVehicle unparks it instead of creating a new one.
                em.AddComponentData(req, new PathInformation { m_Origin = parked, m_Destination = site });
                handler = station;
            }
            else
            {
                if (!em.HasBuffer<ServiceDispatch>(req)) em.AddBuffer<ServiceDispatch>(req).Add(new ServiceDispatch(req)); // wait on itself
                handler = req;
            }
            if (handler != req && em.HasBuffer<ServiceDispatch>(req)) em.RemoveComponent<ServiceDispatch>(req);
            if (em.HasComponent<Dispatched>(req)) em.SetComponentData(req, new Dispatched(handler)); else em.AddComponentData(req, new Dispatched(handler));
            if (handler != req) { m_AssignedAt[req] = now; Log.Debug($"police P{prio} site={site.Index} -> {(car != Entity.Null ? "car" : "station")}={handler.Index}"); }
        }

        /// <summary>Nearest allowed unit (straight line). ponytail: no drive time; switch to a pathfind if far islands misroute.</summary>
        private (Entity car, Entity station, Entity parked) Pick(Entity site, int prio)
        {
            var em = EntityManager;
            if (!em.TryGetComponent(site, out Transform st)) return default;
            float3 at = st.m_Position;
            Entity bestCar = Entity.Null, bestStation = Entity.Null, bestParked = Entity.Null; float best = float.MaxValue;
            using (var cars = m_Cars.ToEntityArray(Allocator.Temp))
                foreach (var c in cars)
                {
                    if (!FreeOnRoad(em, c, out bool patrol)) continue;
                    if (prio >= 3 && patrol) continue; // P3/P4: no patrol cars
                    if (prio >= 2 && em.HasComponent<PatrolCar>(c)) continue; // route cars (PatrolRouteSystem): P0/P1 only
                    if (!m_Reach.Connected(em.GetComponentData<Owner>(c).m_Owner, site)) continue;
                    float d = math.distance(at, em.GetComponentData<Transform>(c).m_Position);
                    if (d < best) { best = d; bestCar = c; }
                }
            using (var stations = m_Stations.ToEntityArray(Allocator.Temp))
                foreach (var s in stations)
                {
                    if ((em.GetComponentData<PoliceStation>(s).m_Flags & PoliceStationFlags.HasAvailablePatrolCars) == 0) continue;
                    var parked = ParkedFree(em, s);
                    if (parked == Entity.Null || !m_Reach.Connected(s, site)) continue;
                    float d = math.distance(at, em.GetComponentData<Transform>(s).m_Position);
                    if (d < best) { best = d; bestCar = Entity.Null; bestStation = s; bestParked = parked; }
                }
            return (bestCar, bestStation, bestParked);
        }

        /// <summary>On the road and free for a new call: patrolling (patrol = true) or heading home empty. Never on a call, held, hurt or ours.</summary>
        public static bool FreeOnRoad(EntityManager em, Entity c, out bool patrol)
        {
            patrol = false;
            if (em.HasComponent<ParkedCar>(c) || em.HasComponent<TripSource>(c) || em.HasComponent<PoliceInjured>(c) || em.HasComponent<Helicopter>(c)) return false;
            if (!em.HasComponent<Car>(c) || !em.HasComponent<PathOwner>(c) || !em.HasBuffer<ServiceDispatch>(c) || ResponderDispatchSystem.HeldAt.ContainsKey(c)) return false;
            var p = em.GetComponentData<PoliceCar>(c);
            const PoliceCarFlags busy = PoliceCarFlags.AccidentTarget | PoliceCarFlags.AtTarget | PoliceCarFlags.Disembarking | PoliceCarFlags.Full | PoliceCarFlags.Disabled | PoliceCarFlags.ShiftEnded;
            if ((p.m_State & busy) != 0 || p.m_PurposeMask == 0) return false; // purpose 0 = ResponderDispatchSystem's car
            if (em.TryGetBuffer<Passenger>(c, true, out var pass) && pass.Length > 0) return false;
            var d = em.GetBuffer<ServiceDispatch>(c, true);
            for (int i = 0; i < d.Length; i++) if (em.HasComponent<PoliceEmergencyRequest>(d[i].m_Request)) return false; // already given a call
            patrol = (p.m_State & PoliceCarFlags.Returning) == 0;
            return true;
        }

        private static Entity ParkedFree(EntityManager em, Entity station)
        {
            foreach (var v in em.GetBuffer<OwnedVehicle>(station, true))
            {
                var e = v.m_Vehicle;
                if (!em.HasComponent<ParkedCar>(e) || !em.TryGetComponent(e, out PoliceCar p) || em.HasComponent<Helicopter>(e) || em.HasComponent<PoliceInjured>(e)) continue;
                if ((p.m_State & PoliceCarFlags.Disabled) == 0) return e;
            }
            return Entity.Null;
        }

        // ---- on scene ----

        private void Scenes(uint now)
        {
            var em = EntityManager;
            bool roll = now % 256 == 0;
            // Arrived at a secured site: hold for the call type's time.
            using (var cars = m_Cars.ToEntityArray(Allocator.Temp))
                foreach (var c in cars)
                {
                    if (em.HasComponent<PoliceHold>(c) || em.HasComponent<TripSource>(c) || em.HasComponent<ParkedCar>(c)) continue;
                    var p = em.GetComponentData<PoliceCar>(c);
                    if ((p.m_State & (PoliceCarFlags.AccidentTarget | PoliceCarFlags.AtTarget)) != (PoliceCarFlags.AccidentTarget | PoliceCarFlags.AtTarget)) continue;
                    var site = SiteOf(em, c);
                    if (site == Entity.Null || !em.TryGetComponent(site, out PoliceCall call) || !em.TryGetComponent(site, out AccidentSite a) || (a.m_Flags & AccidentSiteFlags.Secured) == 0) continue;
                    if (call.m_ClearAt == 0)
                    {
                        call.m_ClearAt = now + (uint)(call.m_ClearMin * m_Random.NextFloat(0.8f, 1.2f) * OnSceneCareSystem.FramesPerGameMinute);
                        em.SetComponentData(site, call);
                    }
                    ResponderDispatchSystem.HoldVehicle(em, c, call.m_ClearAt - now + 4096);
                    em.AddComponentData(c, new PoliceHold { m_Site = site, m_Until = call.m_ClearAt });
                }
            // Held cars: done, or keep the crime scene open meanwhile (vanilla removes it 1024 frames after securing).
            var heldSites = new HashSet<Entity>();
            using (var held = m_Held.ToEntityArray(Allocator.Temp))
                foreach (var c in held)
                {
                    var h = em.GetComponentData<PoliceHold>(c);
                    if (now >= h.m_Until || h.m_Until - now > 100000u) { Release(c, h, now); continue; } // second test: frame counter wrapped / bad save
                    if (Mod.Setting.PoliceTransporter && Transport(c, h, now)) { Release(c, h, now); continue; } // prisoner handed to the van: car is free
                    heldSites.Add(h.m_Site);
                    if (em.TryGetComponent(h.m_Site, out AccidentSite a) && (a.m_Flags & AccidentSiteFlags.CrimeScene) != 0) { a.m_SecuredFrame = now; em.SetComponentData(h.m_Site, a); }
                }
            if (m_Vans.Count > 0)
                foreach (var car in new List<Entity>(m_Vans.Keys))
                    if (!em.Exists(car) || !em.HasComponent<PoliceHold>(car)) Forget(car, now); // car left first: a van still waiting at the scene leaves
            // Calls: priority may change on the way (rarely); finished ones are forgotten.
            using (var calls = m_Calls.ToEntityArray(Allocator.Temp))
                foreach (var s in calls)
                {
                    var call = em.GetComponentData<PoliceCall>(s);
                    if (!em.HasComponent<AccidentSite>(s) && !heldSites.Contains(s)) { em.RemoveComponent<PoliceCall>(s); em.RemoveComponent<CrimeCall>(s); continue; }
                    if (!roll || call.m_ClearAt != 0 || m_Random.NextFloat() >= 0.005f) continue;
                    int to = math.clamp(call.m_Prio + (m_Random.NextBool() ? 1 : -1), 1, 4);
                    if (to == call.m_Prio) continue;
                    Log.Info($"police call site={s.Index}: priority P{call.m_Prio} -> P{to} on the way");
                    call.m_Prio = (byte)to; call.m_Flags |= PoliceCall.Changed;
                    em.SetComponentData(s, call);
                }
        }

        // ---- prisoner transport ----

        /// <summary>Held car with prisoners: call the van, and once it stands at the scene change the prisoners over. True = handed over.</summary>
        private bool Transport(Entity car, PoliceHold h, uint now)
        {
            var em = EntityManager;
            if (!em.TryGetBuffer(car, true, out DynamicBuffer<Passenger> pass) || pass.Length == 0) return false;
            if (!m_Vans.TryGetValue(car, out var v)) m_Vans[car] = v = new Van();
            if (v.E != Entity.Null && (!em.Exists(v.E) || em.HasComponent<Deleted>(v.E))) { v.E = Entity.Null; v.At = now; } // van lost
            if (v.E == Entity.Null)
            {
                // ponytail: 3 tries, then the car takes the prisoner home like in vanilla (no prison, no van free, no road).
                if (v.Tries >= 3 || v.Tries > 0 && now - v.At < 512) return false;
                v.Tries++; v.At = now;
                v.E = SpawnVan(car, h);
                return false;
            }
            if (!Handover(car, v.E, pass)) return false;
            m_Vans.Remove(car);
            return true;
        }

        private Entity SpawnVan(Entity car, PoliceHold h)
        {
            var em = EntityManager;
            var station = em.GetComponentData<Owner>(car).m_Owner;
            if (!em.HasComponent<PoliceStation>(station) || !em.HasComponent<Transform>(car)) return Entity.Null;
            float3 at = em.GetComponentData<Transform>(car).m_Position;
            Entity prison = Entity.Null; float best = float.MaxValue;
            using (var all = m_Prisons.ToEntityArray(Allocator.Temp))
                foreach (var p in all)
                {
                    if ((em.GetComponentData<Prison>(p).m_Flags & PrisonFlags.HasAvailablePrisonVans) == 0 || !m_Reach.Connected(p, h.m_Site)) continue;
                    float d = math.distance(at, em.GetComponentData<Transform>(p).m_Position);
                    if (d < best) { best = d; prison = p; }
                }
            if (prison == Entity.Null) { Log.Debug($"police car={car.Index}: no prison with a free van"); return Entity.Null; }

            // Vanilla's pick: a prison van of the city theme (EU / US), like the ones the prison sends itself.
            m_VanSelect.PreUpdate(this, m_CityConfig, m_VanSelectQuery, Allocator.TempJob, out var job);
            job.Complete();
            var pax = new int2(1, int.MaxValue); var cargo = int2.zero;
            Entity prefab;
            try
            {
                m_VanSelect.SelectVehicle(ref m_Random, TransportType.Bus, EnergyTypes.FuelAndElectricity, SizeClass.Large, PublicTransportPurpose.PrisonerTransport,
                    Game.Economy.Resource.NoResource, out prefab, out _, ref pax, ref cargo);
            }
            finally { m_VanSelect.PostUpdate(default); }
            if (prefab == Entity.Null) { Log.Warn("police: no prison van prefab"); return Entity.Null; }

            using var created = new NativeArray<Entity>(1, Allocator.Temp); // array overload, see NefDispatchSystem.Spawn
            em.CreateEntity(em.GetComponentData<ObjectData>(prefab).m_Archetype, created);
            var e = created[0];
            em.SetComponentData(e, em.GetComponentData<Transform>(prison));
            em.SetComponentData(e, new PrefabRef(prefab));
            em.SetComponentData(e, new PseudoRandomSeed(ref m_Random));
            em.AddComponent<PrisonerTransport>(e);
            em.AddComponentData(e, new TripSource(prison));
            em.AddComponentData(e, default(Unspawned));
            em.AddComponentData(e, new Owner(prison));
            // EnRoute: vanilla neither asks for work of its own nor takes a request on the way; it drives to the target and boards there.
            em.SetComponentData(e, new Game.Vehicles.PublicTransport { m_State = PublicTransportFlags.PrisonerTransport | PublicTransportFlags.EnRoute });
            em.SetComponentData(e, new Target(h.m_Site));
            Log.Info($"police car={car.Index}: prison van={e.Index} from prison={prison.Index} ({best:0} m) for {em.GetBuffer<Passenger>(car, true).Length} prisoner(s)");
            return e;
        }

        /// <summary>Van stands at the scene (boarding) and every prisoner sits ready in the car: they change over, the van drives them to the car's station.</summary>
        private bool Handover(Entity car, Entity van, DynamicBuffer<Passenger> pass)
        {
            var em = EntityManager;
            if (!em.TryGetComponent(van, out Game.Vehicles.PublicTransport pt) || (pt.m_State & (PublicTransportFlags.Boarding | PublicTransportFlags.Returning)) != PublicTransportFlags.Boarding) return false;
            if (!em.HasComponent<Transform>(van) || math.distance(em.GetComponentData<Transform>(van).m_Position, em.GetComponentData<Transform>(car).m_Position) > 80f) return false;
            var station = em.GetComponentData<Owner>(car).m_Owner;
            if (!em.Exists(station) || !em.HasBuffer<Passenger>(van) || !em.TryGetComponent(em.GetComponentData<PrefabRef>(van).m_Prefab, out PublicTransportVehicleData vd)) return false;
            const Game.Creatures.CreatureVehicleFlags moving = Game.Creatures.CreatureVehicleFlags.Entering | Game.Creatures.CreatureVehicleFlags.Exiting;
            var vp = em.GetBuffer<Passenger>(van);
            if (vp.Length + pass.Length > vd.m_PassengerCapacity) return false;
            foreach (var p in pass)
                if (!em.TryGetComponent(p.m_Passenger, out Game.Creatures.CurrentVehicle cv) || cv.m_Vehicle != car || (cv.m_Flags & Game.Creatures.CreatureVehicleFlags.Ready) == 0 || (cv.m_Flags & moving) != 0) return false;
            foreach (var p in pass)
            {
                var cv = em.GetComponentData<Game.Creatures.CurrentVehicle>(p.m_Passenger);
                cv.m_Vehicle = van;
                em.SetComponentData(p.m_Passenger, cv);
                if (em.HasComponent<Target>(p.m_Passenger)) em.SetComponentData(p.m_Passenger, new Target(station)); // they get out at the station (jail)
                vp.Add(new Passenger(p.m_Passenger));
            }
            Log.Info($"police car={car.Index}: {pass.Length} prisoner(s) handed to van={van.Index}");
            em.GetBuffer<Passenger>(car).Clear();
            // Like vanilla's ReturnToDepot, but to the station: arriving there with passengers makes them disembark.
            pt.m_State = (pt.m_State & ~(PublicTransportFlags.Boarding | PublicTransportFlags.EnRoute | PublicTransportFlags.Refueling)) | PublicTransportFlags.Returning;
            pt.m_RequestCount = 0;
            em.SetComponentData(van, pt);
            var c = em.GetComponentData<Car>(van);
            c.m_Flags &= ~CarFlags.Emergency;
            em.SetComponentData(van, c);
            var po = em.GetComponentData<PathOwner>(van);
            var t = em.GetComponentData<Target>(van);
            VehicleUtils.SetTarget(ref po, ref t, station);
            em.SetComponentData(van, po);
            em.SetComponentData(van, t);
            return true;
        }

        /// <summary>Car released without a handover: a van standing at the scene is not needed any more.</summary>
        private void Forget(Entity car, uint now)
        {
            var em = EntityManager;
            var v = m_Vans[car];
            m_Vans.Remove(car);
            if (v.E == Entity.Null || !em.Exists(v.E) || !em.TryGetComponent(v.E, out Game.Vehicles.PublicTransport pt) || (pt.m_State & PublicTransportFlags.Boarding) == 0) return;
            pt.m_DepartureFrame = now; // vanilla waits ~4096 frames for prisoners, then drives home
            em.SetComponentData(v.E, pt);
        }

        private void Release(Entity car, PoliceHold h, uint now)
        {
            var em = EntityManager;
            em.RemoveComponent<PoliceHold>(car);
            ResponderDispatchSystem.ReleaseVehicle(em, car);
            if (em.TryGetComponent(h.m_Site, out AccidentSite a) && (a.m_Flags & AccidentSiteFlags.CrimeScene) != 0 && now >= 1024) { a.m_SecuredFrame = now - 1024; em.SetComponentData(h.m_Site, a); } // done: vanilla closes it
            int prio = em.TryGetComponent(h.m_Site, out PoliceCall call) ? call.m_Prio : 4;
            bool violent = prio <= 1 || (em.HasComponent<AccidentSite>(h.m_Site) && Classify(em, h.m_Site).Violent);
            if (violent && m_Random.NextFloat() < Mod.Setting.PoliceInjuryPermille / 1000f) Injure(car, now);
        }

        /// <summary>Officer hurt: the car goes home and stays out of service for one shift (Disabled: vanilla returns it, StationFleetSystem caps the station).</summary>
        public void Injure(Entity car, uint now)
        {
            var em = EntityManager;
            if (!em.Exists(car) || em.HasComponent<PoliceInjured>(car)) return;
            uint shift = (uint)((Mod.Setting.PoliceShift12h ? 12 : 24) * 60 * OnSceneCareSystem.FramesPerGameMinute);
            em.AddComponentData(car, new PoliceInjured { m_Until = now + shift });
            MarkDisabled(em, car, true);
            if (em.TryGetComponent(car, out Car c) && (c.m_Flags & CarFlags.Emergency) != 0) { c.m_Flags &= ~CarFlags.Emergency; em.SetComponentData(car, c); } // vanilla returns a Disabled car only without Emergency
            Log.Info($"police car={car.Index}: officer injured, out of service for {(Mod.Setting.PoliceShift12h ? 12 : 24)} h");
        }

        private void Injuries(uint now)
        {
            var em = EntityManager;
            using var hurt = m_Injured.ToEntityArray(Allocator.Temp);
            foreach (var c in hurt)
            {
                var i = em.GetComponentData<PoliceInjured>(c);
                if (now >= i.m_Until || i.m_Until - now > 1000000u) { em.RemoveComponent<PoliceInjured>(c); MarkDisabled(em, c, false); Log.Info($"police car={c.Index}: crew back on duty"); continue; }
                MarkDisabled(em, c, true); // vanilla re-enables parked cars it counts as available
            }
        }

        private static void MarkDisabled(EntityManager em, Entity car, bool on)
        {
            if (!em.TryGetComponent(car, out PoliceCar p) || ((p.m_State & PoliceCarFlags.Disabled) != 0) == on) return;
            p.m_State ^= PoliceCarFlags.Disabled;
            em.SetComponentData(car, p);
        }

        /// <summary>Option switched off: give every held car and waiting request back to vanilla.</summary>
        private void Off()
        {
            var em = EntityManager;
            using (var held = m_Held.ToEntityArray(Allocator.Temp))
                foreach (var c in held) { em.RemoveComponent<PoliceHold>(c); ResponderDispatchSystem.ReleaseVehicle(em, c); }
            using (var reqs = m_Claimed.ToEntityArray(Allocator.Temp))
                foreach (var r in reqs)
                    if (em.GetComponentData<Dispatched>(r).m_Handler == r) { em.RemoveComponent<ServiceDispatch>(r); em.RemoveComponent<Dispatched>(r); }
        }

        // ---- personnel costs ----

        public static int OfficersPerCar => Mod.Setting.PoliceShift12h ? 8 : 6; // crews of 2: 3 crews (24 on / 48 off) or 4 crews (12 h)

        /// <summary>Stations, officers and the cost per game day (PoliceBoard shows it).</summary>
        public (int stations, int officers, int perDay) Personnel()
        {
            var em = EntityManager;
            int stations = 0, cars = 0;
            using (var all = m_Stations.ToEntityArray(Allocator.Temp))
                foreach (var s in all) { stations++; cars += StationFleetSystem.CarSlots(em, s); }
            int officers = cars * OfficersPerCar;
            return (stations, officers, Mod.Setting.PolicePersonnelCosts ? stations * Mod.Setting.PoliceStationUpkeep + officers * Mod.Setting.PoliceOfficerCost : 0);
        }

        private void Costs(uint now)
        {
            uint hour = (uint)(60 * OnSceneCareSystem.FramesPerGameMinute);
            if (!Mod.Setting.PolicePersonnelCosts || now - m_LastCost < hour) return;
            if (m_LastCost == 0) { m_LastCost = now; return; } // not right after loading
            m_LastCost = now;
            var city = m_City.City;
            if (city == Entity.Null || !EntityManager.TryGetComponent(city, out Game.City.PlayerMoney money)) return;
            int cost = (int)math.round(Personnel().perDay / 24f);
            if (cost <= 0) return;
            money.Subtract(cost);
            EntityManager.SetComponentData(city, money);
        }
    }

    /// <summary>After vanilla's car AI: P4 drives without blue lights, a priority raised on the way switches them on.</summary>
    public partial class PoliceLightsSystem : GameSystemBase
    {
        private EntityQuery m_Cars;
        // PoliceCarAISystem's interval: registered after it, so it runs in the same frame (UpdateSystem hands the offset on).
        public override int GetUpdateInterval(SystemUpdatePhase phase) => 16;
        protected override void OnCreate()
        {
            base.OnCreate();
            m_Cars = GetEntityQuery(ComponentType.ReadOnly<PoliceCar>(), ComponentType.ReadWrite<Car>(), ComponentType.Exclude<ParkedCar>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (!Mod.Setting.PoliceDispatch) return;
            var em = EntityManager;
            using var cars = m_Cars.ToEntityArray(Allocator.Temp);
            foreach (var c in cars)
            {
                var p = em.GetComponentData<PoliceCar>(c);
                if ((p.m_State & (PoliceCarFlags.AccidentTarget | PoliceCarFlags.AtTarget | PoliceCarFlags.Returning)) != PoliceCarFlags.AccidentTarget || em.HasComponent<TripSource>(c)) continue;
                int prio = PoliceDispatchSystem.PrioOf(em, c);
                if (prio < 0) continue;
                var car = em.GetComponentData<Car>(c);
                bool lights = prio <= 3, has = (car.m_Flags & CarFlags.Emergency) != 0;
                if (lights == has) continue;
                car.m_Flags = lights ? car.m_Flags | CarFlags.Emergency | CarFlags.StayOnRoad : car.m_Flags & ~CarFlags.Emergency;
                em.SetComponentData(c, car);
                if (!em.HasComponent<EffectsUpdated>(c)) em.AddComponent<EffectsUpdated>(c);
            }
        }
    }
}
