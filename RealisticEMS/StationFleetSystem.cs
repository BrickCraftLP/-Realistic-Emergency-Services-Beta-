using Colossal.Entities;
using Colossal.Serialization.Entities;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Prefabs;
using Game.Rendering;
using Game.Simulation;
using Game.Tools;
using Game.Vehicles;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Ambulance = Game.Vehicles.Ambulance;
using PoliceCar = Game.Vehicles.PoliceCar;
using PoliceStation = Game.Buildings.PoliceStation;
using Color = UnityEngine.Color;
using FireEngine = Game.Vehicles.FireEngine;
using FireStation = Game.Buildings.FireStation;
using Helicopter = Game.Vehicles.Helicopter;
using Hospital = Game.Buildings.Hospital;

namespace RealisticEMS
{
    /// <summary>Player-set ambulance count of a fire station or depot (building panel slider). Saved with the city.</summary>
    public struct StationFleet : IComponentData, ISerializable
    {
        public int m_Ambulances;
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter => writer.Write(m_Ambulances);
        public void Deserialize<TReader>(TReader reader) where TReader : IReader => reader.Read(out m_Ambulances);
    }

    /// <summary>Player-set limits (building panel sliders), -1 = not set (default): hospital beds, hospital doctor cars (NEF), police patrol cars. Saved with the city.</summary>
    public struct StationCaps : IComponentData, ISerializable
    {
        public int m_Beds, m_Nef, m_Cars;
        public static StationCaps Unset => new StationCaps { m_Beds = -1, m_Nef = -1, m_Cars = -1 };
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter { writer.Write(m_Beds); writer.Write(m_Nef); writer.Write(m_Cars); }
        public void Deserialize<TReader>(TReader reader) where TReader : IReader { reader.Read(out m_Beds); reader.Read(out m_Nef); reader.Read(out m_Cars); }
    }

    /// <summary>Station option (building panel): its ambulances get a colour scheme, m_On = index into StationFleetSystem.Schemes + 1 (1 = fire brigade red, fire stations only). Presence = on. Saved with the city.</summary>
    public struct FireLivery : IComponentData, ISerializable
    {
        public byte m_On;
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter => writer.Write(m_On);
        public void Deserialize<TReader>(TReader reader) where TReader : IReader => reader.Read(out m_On);
    }

    /// <summary>Fire station option (building panel): volunteer fire brigade, see StationFleetSystem.Turnout. Presence = on. Saved with the city.</summary>
    public struct VolunteerStation : IComponentData, ISerializable
    {
        public byte m_On;
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter => writer.Write(m_On);
        public void Deserialize<TReader>(TReader reader) where TReader : IReader => reader.Read(out m_On);
    }

    /// <summary>
    /// Station option (building panel): 1 = its ambulances are NAWs (ambulance with emergency doctor: counts as RTW+NEF,
    /// mainly takes D/Echo calls; a fire station then runs just one), 2 = fire station hosts one NEF. No component = off. Saved with the city.
    /// </summary>
    public struct StationNaw : IComponentData, ISerializable
    {
        public byte m_Mode;
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter => writer.Write(m_Mode);
        public void Deserialize<TReader>(TReader reader) where TReader : IReader => reader.Read(out m_Mode);
    }

    /// <summary>
    /// Ambulances from fire stations (Setting.FireStationAmbulances): every prefab with FireStationData gets HospitalData
    /// (0 beds, ambulance capacity = its fire engine capacity) and the stations get Game.Buildings.Hospital, so vanilla
    /// HospitalAISystem spawns, dispatches and parks ambulances there like at a depot. Off: both are removed again and
    /// ambulances parked at fire stations are deleted. Without the mod the leftover Hospital has capacity 0 and vanilla
    /// deletes the parked ambulances itself.
    /// The station's vehicle slots (fire engine capacity incl. upgrades) are split: N ambulances, the rest fire engines.
    /// Depots with a slider value are capped the same way. Vanilla only knows prefab capacities, so the cap is enforced
    /// every frame: availability flags, Disabled on parked vehicles, and requests beyond the free count are dropped from
    /// ServiceDispatch, exactly as vanilla drops them when no vehicle is free (the dispatcher then tries another station).
    /// </summary>
    public partial class StationFleetSystem : GameSystemBase
    {
        private EntityQuery m_PrefabsToAdd, m_PrefabsToRemove, m_StationsToAdd, m_StationsToRemove, m_Stations, m_Parked, m_Beds, m_Police, m_Painted, m_Ambulances;
        private EntityQuery m_Volunteer, m_Budget, m_Economy;
        private SimulationSystem m_Sim;
        private Game.Simulation.CitySystem m_City;
        private Random m_Random;
        private readonly List<Entity> m_ParkedAmb = new List<Entity>(), m_ParkedEng = new List<Entity>();

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Sim = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_PrefabsToAdd = GetEntityQuery(ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<FireStationData>(), ComponentType.Exclude<HospitalData>());
            m_PrefabsToRemove = GetEntityQuery(ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<FireStationData>(), ComponentType.ReadOnly<HospitalData>());
            m_StationsToAdd = GetEntityQuery(ComponentType.ReadOnly<FireStation>(), ComponentType.ReadOnly<ServiceDispatch>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Hospital>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_StationsToRemove = GetEntityQuery(ComponentType.ReadOnly<FireStation>(), ComponentType.ReadOnly<Hospital>(), ComponentType.Exclude<Patient>());
            m_Stations = GetEntityQuery(ComponentType.ReadWrite<Hospital>(), ComponentType.ReadOnly<OwnedVehicle>(), ComponentType.ReadWrite<ServiceDispatch>(),
                ComponentType.ReadOnly<PrefabRef>(), ComponentType.Exclude<Patient>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Ambulances = GetEntityQuery(ComponentType.ReadOnly<Ambulance>(), ComponentType.ReadOnly<Owner>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Beds = GetEntityQuery(ComponentType.ReadWrite<Hospital>(), ComponentType.ReadOnly<Patient>(), ComponentType.ReadOnly<StationCaps>(), ComponentType.Exclude<Deleted>());
            // StationCaps optional: stations without a slider value are still capped while a crew is injured (PoliceInjured).
            m_Police = GetEntityQuery(ComponentType.ReadOnly<PoliceStation>(), ComponentType.ReadOnly<OwnedVehicle>(), ComponentType.ReadWrite<ServiceDispatch>(),
                ComponentType.Exclude<Deleted>());
            // IgnoreComponentEnabledState: a station not painted yet has CustomMeshColor disabled.
            m_Painted = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Hospital>(), ComponentType.ReadOnly<CustomMeshColor>(), ComponentType.ReadOnly<PrefabRef>() },
                None = new[] { ComponentType.ReadOnly<Patient>(), ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() },
                Options = EntityQueryOptions.IgnoreComponentEnabledState,
            });
            m_Parked = GetEntityQuery(ComponentType.ReadOnly<Ambulance>(), ComponentType.ReadOnly<ParkedCar>(), ComponentType.ReadOnly<Owner>(), ComponentType.Exclude<Deleted>());
            m_Volunteer = GetEntityQuery(ComponentType.ReadOnly<VolunteerStation>(), ComponentType.ReadOnly<OwnedVehicle>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Budget = GetEntityQuery(ComponentType.ReadOnly<ServiceBudgetData>());
            m_Economy = GetEntityQuery(ComponentType.ReadOnly<EconomyParameterData>());
            m_City = World.GetOrCreateSystemManaged<CitySystem>();
            m_Random = new Random(0x5EED1u);
        }

        /// <summary>Vehicle slots of a station: fire engine capacity for fire stations, ambulance capacity for depots (incl. upgrades).</summary>
        public static int Slots(EntityManager em, Entity station)
        {
            var prefab = em.GetComponentData<PrefabRef>(station).m_Prefab;
            em.TryGetBuffer(station, true, out DynamicBuffer<InstalledUpgrade> upgrades);
            if (em.HasComponent<FireStation>(station))
            {
                em.TryGetComponent(prefab, out FireStationData f);
                if (upgrades.IsCreated) UpgradeUtils.CombineStats(em, ref f, upgrades);
                return f.m_FireEngineCapacity;
            }
            em.TryGetComponent(prefab, out HospitalData h);
            if (upgrades.IsCreated) UpgradeUtils.CombineStats(em, ref h, upgrades);
            return h.m_AmbulanceCapacity;
        }

        /// <summary>Ambulances the station may run: slider value, else the default (fire stations) or all slots (depots).</summary>
        public static int Ambulances(EntityManager em, Entity station, int slots) =>
            math.clamp(em.TryGetComponent(station, out StationFleet f) ? f.m_Ambulances
                : em.HasComponent<FireStation>(station) ? Mod.Setting.FireStationAmbulanceDefault : slots, 0, Mode(em, station) == 1 && em.HasComponent<FireStation>(station) ? math.min(slots, 1) : slots);

        /// <summary>StationNaw mode of a station (0 = off).</summary>
        public static int Mode(EntityManager em, Entity station) => em.TryGetComponent(station, out StationNaw n) ? n.m_Mode : 0;

        /// <summary>Ambulance of a station in NAW mode (German only).</summary>
        public static bool IsNaw(EntityManager em, Entity vehicle) =>
            em.TryGetComponent(vehicle, out Owner o) && Mode(em, o.m_Owner) == 1 && Mod.German;

        /// <summary>NAWs mainly serve D/Echo calls: Omega/Alpha/Bravo (and unclassified) go to other stations.</summary>
        private static bool LowAcuity(EntityManager em, Entity patient) =>
            Ampds.Classify(em, patient)?.Level is AmpdsLevel l && l <= AmpdsLevel.Bravo;

        public const int NefMax = 4; // ponytail: fixed slider range for doctor cars per hospital

        /// <summary>Bed slots of a hospital (prefab capacity incl. upgrades and the bed percentage).</summary>
        public static int BedSlots(EntityManager em, Entity hospital)
        {
            em.TryGetComponent(em.GetComponentData<PrefabRef>(hospital).m_Prefab, out HospitalData h);
            if (em.TryGetBuffer(hospital, true, out DynamicBuffer<InstalledUpgrade> up)) UpgradeUtils.CombineStats(em, ref h, up);
            return h.m_PatientCapacity;
        }

        /// <summary>Slider maximum: twice the balanced beds incl. upgrades, whatever Setting.HospitalBedPercent says.</summary>
        public static int BedMax(EntityManager em, Entity hospital) => SumBeds(em, hospital, v => 2 * BedCapacitySystem.Balanced(v));

        /// <summary>The game's own capacity incl. upgrades: how big the building is (storeys on the Wards page).</summary>
        public static int VanillaBeds(EntityManager em, Entity hospital) => SumBeds(em, hospital, v => v);

        private static int SumBeds(EntityManager em, Entity hospital, System.Func<int, int> beds)
        {
            int Orig(Entity prefab) => beds(BedCapacitySystem.Vanilla(em, prefab));
            int total = Orig(em.GetComponentData<PrefabRef>(hospital).m_Prefab);
            if (em.TryGetBuffer(hospital, true, out DynamicBuffer<InstalledUpgrade> up))
                foreach (var u in up) if (em.TryGetComponent(u.m_Upgrade, out PrefabRef r)) total += Orig(r.m_Prefab);
            return total;
        }

        /// <summary>Medical helicopters of a hospital incl. upgrades (e.g. a helipad). Read by HelicopterSystem.</summary>
        public static int HeliSlots(EntityManager em, Entity hospital)
        {
            em.TryGetComponent(em.GetComponentData<PrefabRef>(hospital).m_Prefab, out HospitalData h);
            if (em.TryGetBuffer(hospital, true, out DynamicBuffer<InstalledUpgrade> up)) UpgradeUtils.CombineStats(em, ref h, up);
            return h.m_MedicalHelicopterCapacity;
        }

        /// <summary>Patrol car slots of a police station (incl. upgrades).</summary>
        public static int CarSlots(EntityManager em, Entity station)
        {
            em.TryGetComponent(em.GetComponentData<PrefabRef>(station).m_Prefab, out PoliceStationData p);
            if (em.TryGetBuffer(station, true, out DynamicBuffer<InstalledUpgrade> up)) UpgradeUtils.CombineStats(em, ref p, up);
            return p.m_PatrolCarCapacity;
        }

        /// <summary>Doctor cars a hospital may run at once: slider value, else Setting.NefPerHospital.</summary>
        public static int NefLimit(EntityManager em, Entity hospital) =>
            em.TryGetComponent(hospital, out StationCaps c) && c.m_Nef >= 0 ? c.m_Nef : Mod.Setting.NefPerHospital;

        /// <summary>Taxi-depot-based ambulance stations: rescue colours instead of taxi yellow (once per building).</summary>
        private void PaintStations()
        {
            if (AmbulanceStationPrefabSystem.Colors is not ColorSet colors || m_Painted.IsEmptyIgnoreFilter) return;
            var prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
            if (!prefabs.TryGetEntity(AmbulanceStationPrefabSystem.Prefab, out var stationPrefab)) return;
            using var buildings = m_Painted.ToEntityArray(Allocator.Temp);
            foreach (var b in buildings)
            {
                if (EntityManager.GetComponentData<PrefabRef>(b).m_Prefab != stationPrefab || EntityManager.IsComponentEnabled<CustomMeshColor>(b)) continue;
                var buf = EntityManager.GetBuffer<CustomMeshColor>(b);
                buf.Clear();
                buf.Add(new CustomMeshColor { m_ColorSet = colors });
                EntityManager.SetComponentEnabled<CustomMeshColor>(b, true);
                if (!EntityManager.HasComponent<BatchesUpdated>(b)) EntityManager.AddComponent<BatchesUpdated>(b);
            }
        }

        protected override void OnGameLoaded(Colossal.Serialization.Entities.Context serializationContext)
        {
            base.OnGameLoaded(serializationContext);
            Paged.Clear(); m_WasParked.Clear(); ReadyAt.Clear(); m_BayRelease.Clear();
            StripStationBeds();
        }

        /// <summary>Saves where the garage upgrade gave a small station 10 beds: the leftover Patient buffer keeps it a hospital.</summary>
        private void StripStationBeds()
        {
            var prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
            if (AmbulanceStationPrefabSystem.Prefab == null || !prefabs.TryGetEntity(AmbulanceStationPrefabSystem.Prefab, out var stationPrefab)) return;
            using var query = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Hospital>(), ComponentType.ReadOnly<Patient>(), ComponentType.ReadOnly<PrefabRef>());
            using var buildings = query.ToEntityArray(Allocator.Temp);
            foreach (var b in buildings)
                // ponytail: a station with patients inside keeps them, and is cleaned on a later load
                if (EntityManager.GetComponentData<PrefabRef>(b).m_Prefab == stationPrefab && EntityManager.GetBuffer<Patient>(b, true).Length == 0)
                    EntityManager.RemoveComponent<Patient>(b);
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            Turnout(); // every step: a paged vehicle must not leave its bay first
            // Vanilla recomputes the station flags and takes the orders only then; every step cost ~0.2 ms for nothing.
            if (!HospitalSelectionSystem.AroundStationTick(m_Sim.frameIndex)) return;
            PaintStations();
            EnforceBeds();
            EnforcePolice();
            if (m_Sim.frameIndex % 64 == 0) PaintAmbulances();
            if (m_Sim.frameIndex % RefundFrames == 0) Refund();
            bool on = Mod.Setting.FireStationAmbulances;
            if (on) AddToFireStations();
            else if (!m_StationsToRemove.IsEmpty || !m_PrefabsToRemove.IsEmpty || m_Sim.frameIndex % 256 == 0) RemoveFromFireStations();

            using var stations = m_Stations.ToEntityArray(Allocator.Temp);
            foreach (var e in stations)
            {
                bool fire = EntityManager.HasComponent<FireStation>(e);
                if (!fire && !EntityManager.HasComponent<StationFleet>(e) && !IsNawStation(e)) continue; // depot without slider value: vanilla
                int slots = Slots(EntityManager, e), amb = Ambulances(EntityManager, e, slots);
                Enforce(e, amb, fire ? slots - amb : -1);
            }
        }

        private bool IsNawStation(Entity e) => Mode(EntityManager, e) == 1 && Mod.German;

        /// <summary>Slider beds override the prefab capacity (also above it): room for patients iff patients &lt; beds. Patients stay when lowered.</summary>
        private void EnforceBeds()
        {
            using var hospitals = m_Beds.ToEntityArray(Allocator.Temp);
            foreach (var e in hospitals)
            {
                int beds = EntityManager.GetComponentData<StationCaps>(e).m_Beds;
                int planned = WardSystem.PlannedBeds(EntityManager, e); // ward plan: only the drawn beds take patients
                if (planned >= 0) beds = beds < 0 ? planned : math.min(beds, planned);
                var h = EntityManager.GetComponentData<Hospital>(e);
                if (beds < 0) continue;
                bool room = EntityManager.GetBuffer<Patient>(e, true).Length < beds;
                if (((h.m_Flags & HospitalFlags.HasRoomForPatients) != 0) == room) continue;
                h.m_Flags ^= HospitalFlags.HasRoomForPatients;
                EntityManager.SetComponentData(e, h);
            }
        }

        /// <summary>
        /// Caps a police station at the slider's patrol cars, same mechanism as <see cref="Enforce"/> for ambulances.
        /// Cars with an injured crew (PoliceInjured) count against the cap and stay Disabled in their bay until the shift is over.
        /// </summary>
        private void EnforcePolice()
        {
            var em = EntityManager;
            using var stations = m_Police.ToEntityArray(Allocator.Temp);
            foreach (var station in stations)
            {
                int cars = em.TryGetComponent(station, out StationCaps caps) ? caps.m_Cars : -1;
                int out_ = 0, hurt = 0;
                m_ParkedAmb.Clear();
                foreach (var v in em.GetBuffer<OwnedVehicle>(station, true))
                {
                    var e = v.m_Vehicle;
                    if (!em.HasComponent<PoliceCar>(e) || em.HasComponent<Helicopter>(e)) continue; // ponytail: helicopters not capped
                    if (em.HasComponent<PoliceInjured>(e)) hurt++;
                    else if (em.HasComponent<ParkedCar>(e)) m_ParkedAmb.Add(e);
                    else out_++;
                }
                if (cars < 0 && hurt == 0) continue;
                if (cars < 0) cars = CarSlots(em, station);
                cars -= hurt; // injured parked cars are not in m_ParkedAmb: PoliceDispatchSystem keeps them Disabled
                int free = cars - out_;
                for (int i = 0; i < m_ParkedAmb.Count; i++)
                {
                    var p = em.GetComponentData<PoliceCar>(m_ParkedAmb[i]);
                    if (((p.m_State & PoliceCarFlags.Disabled) != 0) == (i >= free)) continue;
                    p.m_State ^= PoliceCarFlags.Disabled;
                    em.SetComponentData(m_ParkedAmb[i], p);
                }
                if (free <= 0)
                {
                    var s = em.GetComponentData<PoliceStation>(station);
                    if ((s.m_Flags & PoliceStationFlags.HasAvailablePatrolCars) != 0) { s.m_Flags &= ~PoliceStationFlags.HasAvailablePatrolCars; em.SetComponentData(station, s); }
                }
                if (em.GetBuffer<ServiceDispatch>(station, true).Length <= math.max(0, free)) continue; // nothing to drop: no write access
                var dispatches = em.GetBuffer<ServiceDispatch>(station);
                int req = 0;
                for (int i = 0; i < dispatches.Length; i++)
                    if ((em.HasComponent<PoliceEmergencyRequest>(dispatches[i].m_Request) || em.HasComponent<PolicePatrolRequest>(dispatches[i].m_Request)) && ++req > free)
                        dispatches.RemoveAt(i--);
            }
        }

        // ---- Volunteer fire stations ----

        /// <summary>Vehicles of volunteer stations still waiting for their crew (inside the station, TripSource timer running).</summary>
        public static readonly HashSet<Entity> Paged = new HashSet<Entity>();
        private readonly HashSet<Entity> m_WasParked = new HashSet<Entity>(), m_ParkedNow = new HashSet<Entity>();
        private static readonly Dictionary<Entity, uint> ReadyAt = new Dictionary<Entity, uint>(); // station -> frame its crew is ready
        private const int CrewPerAlarm = 6; // ponytail: fixed number of volunteers called in per alarm

        /// <summary>Status "alarmiert": a volunteer station's vehicle still waiting for its crew.</summary>
        public static bool Alerted(EntityManager em, Entity v) => Paged.Contains(v) && em.HasComponent<Game.Objects.TripSource>(v);

        /// <summary>
        /// Turnout delay of volunteer stations. Vanilla dispatches in two ways: a new vehicle is created inside the
        /// building (TripSource + Unspawned; VehicleSpawnSystem lets it out once m_Timer, in frames, is down to 0),
        /// or a parked one goes straight to Moving. The first gets a longer timer, the second is held in its bay
        /// (HoldVehicle, also a TripSource timer). Every vehicle of one alarm leaves when the crew is ready.
        /// Ambulances are staffed by professionals: never delayed, never trigger an alarm.
        /// A new alarm also sounds the station siren and calls volunteers in (see CallVolunteers).
        /// ponytail: Paged/ReadyAt are not saved; after a load, ResponderDispatchSystem releases held engines at once.
        /// </summary>
        private void Turnout()
        {
            var em = EntityManager;
            ReleaseBays(em);
            Paged.RemoveWhere(v => !em.Exists(v) || !em.HasComponent<Game.Objects.TripSource>(v));
            m_ParkedNow.Clear();
            if (!m_Volunteer.IsEmptyIgnoreFilter)
            {
                uint now = m_Sim.frameIndex;
                using var stations = m_Volunteer.ToEntityArray(Allocator.Temp);
                foreach (var station in stations)
                {
                    var vehicles = em.GetBuffer<OwnedVehicle>(station, true).ToNativeArray(Allocator.Temp);
                    foreach (var ov in vehicles)
                    {
                        var v = ov.m_Vehicle;
                        if (!em.Exists(v) || em.HasComponent<Deleted>(v) || em.HasComponent<Helicopter>(v)) continue;
                        if (em.HasComponent<Ambulance>(v)) continue; // ambulance crews are professional: leave at once, no siren
                        if (em.HasComponent<ParkedCar>(v)) { m_ParkedNow.Add(v); continue; }
                        if (Paged.Contains(v)) continue;
                        bool fresh = em.HasComponent<Game.Objects.Unspawned>(v) && em.HasComponent<Game.Objects.TripSource>(v);
                        if (!fresh && !m_WasParked.Contains(v)) continue; // out on the road already
                        if (!ReadyAt.TryGetValue(station, out uint ready) || ready <= now) // new alarm
                        {
                            float minutes = Mod.Setting.VolunteerTurnoutMinutes * m_Random.NextFloat(0.7f, 1.3f);
                            ready = now + (uint)(minutes * OnSceneCareSystem.FramesPerGameMinute);
                            ReadyAt[station] = ready;
                            int crew = CallVolunteers(station);
                            if (Mod.Setting.VolunteerSiren) StationSiren.Play(World, em.GetComponentData<Game.Objects.Transform>(station).m_Position);
                            Log.Info($"volunteer_alarm station={station.Index} minutes={minutes:F1} crew={crew}");
                        }
                        uint wait = ready - now;
                        if (fresh)
                        {
                            var ts = em.GetComponentData<Game.Objects.TripSource>(v);
                            ts.m_Timer = math.max(ts.m_Timer, (int)wait);
                            em.SetComponentData(v, ts);
                        }
                        else
                        {
                            // Held in its bay; released by ReleaseBays, not by the TripSource timer running out (that
                            // would leave the "parking space reached" lane flags and vanilla deletes the car).
                            ResponderDispatchSystem.HoldVehicle(em, v, wait + BayMargin);
                            m_BayRelease[v] = ready;
                        }
                        Paged.Add(v);
                        Log.Debug($"volunteer_turnout vehicle={v.Index} station={station.Index} frames={wait} from={(fresh ? "inside" : "bay")}");
                    }
                    vehicles.Dispose();
                }
            }
            m_WasParked.Clear();
            m_WasParked.UnionWith(m_ParkedNow);
        }

        private const uint BayMargin = 3600; // TripSource timer beyond the crew-ready frame: ReleaseBays always comes first
        private readonly Dictionary<Entity, uint> m_BayRelease = new Dictionary<Entity, uint>(); // bay-held vehicle -> crew-ready frame

        /// <summary>Crew ready: bay-held vehicles leave through ReleaseVehicle (clears the parking flags, new path to the call).</summary>
        private void ReleaseBays(EntityManager em)
        {
            if (m_BayRelease.Count == 0) return;
            uint now = m_Sim.frameIndex;
            foreach (var v in new List<Entity>(m_BayRelease.Keys))
            {
                if (!em.Exists(v) || em.HasComponent<Deleted>(v) || !em.HasComponent<Game.Objects.TripSource>(v)) { m_BayRelease.Remove(v); continue; }
                if (m_BayRelease[v] > now) continue;
                ResponderDispatchSystem.ReleaseVehicle(em, v);
                m_BayRelease.Remove(v);
                Log.Debug($"volunteer_turnout vehicle={v.Index} crew ready, leaving the bay");
            }
        }

        /// <summary>
        /// Up to CrewPerAlarm of the station's own workers who are in some building (not travelling, not busy) get a
        /// trip to work, exactly as vanilla WorkerSystem gives it, with a car reserved: they drive to the station.
        /// Purely visual: the vehicles leave on the timer whether they made it or not. Returns how many were called.
        /// ponytail: vanilla picks the travel mode, so some may walk or take transit.
        /// </summary>
        private int CallVolunteers(Entity station)
        {
            var em = EntityManager;
            if (!em.TryGetBuffer(station, true, out DynamicBuffer<Game.Companies.Employee> staff)) return 0;
            var picked = new List<Entity>();
            foreach (var emp in staff)
            {
                var c = emp.m_Worker;
                if (picked.Count >= CrewPerAlarm) break;
                if (!em.Exists(c) || !em.TryGetComponent(c, out Game.Citizens.CurrentBuilding cb) || cb.m_CurrentBuilding == station
                    || !em.HasBuffer<Game.Citizens.TripNeeded>(c) || em.HasComponent<Game.Citizens.TravelPurpose>(c)
                    || em.HasComponent<Game.Citizens.HealthProblem>(c) || em.HasComponent<Game.Companies.ResourceBuyer>(c)
                    || em.HasComponent<Game.Citizens.AttendingMeeting>(c) || em.HasComponent<Deleted>(c)) continue;
                picked.Add(c);
            }
            if (picked.Count == 0) return 0;
            var behavior = World.GetExistingSystemManaged<CitizenBehaviorSystem>();
            var cars = behavior.GetCarReserveQueue(out var deps);
            deps.Complete(); // the queue's reader is part of deps, so writing here on the main thread is safe
            foreach (var c in picked)
            {
                em.GetBuffer<Game.Citizens.TripNeeded>(c).Add(new Game.Citizens.TripNeeded
                    { m_TargetAgent = station, m_Purpose = Game.Citizens.Purpose.GoingToWork, m_Priority = 128 });
                if (!em.HasComponent<Game.Citizens.CarKeeper>(c) || !em.IsComponentEnabled<Game.Citizens.CarKeeper>(c)) cars.Enqueue(c);
            }
            return picked.Count;
        }

        private const int RefundFrames = 4096;
        private float m_RefundRest;

        /// <summary>
        /// Volunteer stations cost Setting.VolunteerUpkeepPercent of their upkeep, but only for their fire engine slots:
        /// each ambulance has a professional crew, so its share of the slots costs full price (VolunteerShare).
        /// Vanilla charges per building type
        /// (no per-building hook), so the rest is paid back: base money upkeep incl. upgrades plus wages, times the
        /// service budget, as CityServiceBudgetSystem counts it, spread over the day (262144 frames = 1 month).
        /// ponytail: city modifiers and inactive buildings ignored; the budget panel still lists the full upkeep.
        /// </summary>
        private void Refund()
        {
            if (m_Volunteer.IsEmptyIgnoreFilter || m_Budget.IsEmptyIgnoreFilter || m_Economy.IsEmptyIgnoreFilter) return;
            var em = EntityManager;
            var budget = m_Budget.GetSingletonEntity();
            var econ = m_Economy.GetSingleton<EconomyParameterData>();
            float monthly = 0f;
            using var stations = m_Volunteer.ToEntityArray(Allocator.Temp);
            foreach (var station in stations)
            {
                var prefab = em.GetComponentData<PrefabRef>(station).m_Prefab;
                int amount = MoneyUpkeep(prefab);
                if (em.TryGetBuffer(station, true, out DynamicBuffer<InstalledUpgrade> up))
                    foreach (var u in up) if (em.TryGetComponent(u.m_Upgrade, out PrefabRef r)) amount += MoneyUpkeep(r.m_Prefab);
                if (em.TryGetBuffer(station, true, out DynamicBuffer<Game.Companies.Employee> staff))
                    foreach (var s in staff) amount += econ.GetWage(s.m_Level, true);
                monthly += Game.Simulation.CityServiceUpkeepSystem.CalculateUpkeep(amount, prefab, budget, em) * VolunteerShare(em, station);
            }
            float back = monthly * (1f - Mod.Setting.VolunteerUpkeepPercent / 100f) * RefundFrames / TimeSystem.kTicksPerDay + m_RefundRest;
            int whole = (int)back;
            m_RefundRest = back - whole;
            if (whole <= 0) return;
            var money = em.GetComponentData<Game.City.PlayerMoney>(m_City.City);
            money.Add(whole);
            em.SetComponentData(m_City.City, money);
            Log.Trace($"volunteer_refund stations={stations.Length} monthly={monthly:F0} refund={whole}");
        }

        private int MoneyUpkeep(Entity prefab)
        {
            int sum = 0;
            if (EntityManager.TryGetBuffer(prefab, true, out DynamicBuffer<ServiceUpkeepData> upkeep))
                foreach (var u in upkeep) if (u.m_Upkeep.m_Resource == Game.Economy.Resource.Money) sum += u.m_Upkeep.m_Amount;
            return sum;
        }

        /// <summary>Fire engines a fire station may run: its slots (incl. upgrades) minus the slider's ambulances.</summary>
        public static int EngineSlots(EntityManager em, Entity station)
        {
            int slots = Slots(em, station);
            return em.HasComponent<Hospital>(station) ? slots - Ambulances(em, station, slots) : slots;
        }

        // ponytail: rough conversion of turnout frames to straight-line metres (60 sim frames/s, ~12 m/s city driving);
        // tune if volunteer stations are picked too often or too rarely.
        private const float TurnoutMetresPerFrame = 12f / 60f;

        /// <summary>
        /// Head start a station needs before its engines roll, as metres of extra distance for station picking:
        /// 0 for professional stations; for a volunteer station the rest of a running alarm, else a full turnout.
        /// </summary>
        public static float TurnoutMetres(EntityManager em, Entity station, uint now)
        {
            if (!em.HasComponent<VolunteerStation>(station)) return 0f;
            float frames = ReadyAt.TryGetValue(station, out uint ready) && ready > now ? ready - now
                : Mod.Setting.VolunteerTurnoutMinutes * OnSceneCareSystem.FramesPerGameMinute;
            return frames * TurnoutMetresPerFrame;
        }

        /// <summary>Share of a station's vehicle slots run by volunteers (fire engines); the ambulance slots cost full price.</summary>
        public static float VolunteerShare(EntityManager em, Entity station)
        {
            int slots = Slots(em, station);
            if (slots <= 0 || !em.HasComponent<Hospital>(station)) return 1f; // no fire station ambulances
            return (slots - Ambulances(em, station, slots)) / (float)slots;
        }

        /// <summary>How much cheaper this volunteer station is overall, in percent (building panel).</summary>
        public static int UpkeepCutPercent(EntityManager em, Entity station) =>
            (int)math.round((100 - Mod.Setting.VolunteerUpkeepPercent) * VolunteerShare(em, station));

        /// <summary>What each ambulance adds back, in percent of the station's normal upkeep (building panel, 0 = none).</summary>
        public static int AmbulanceCostPercent(EntityManager em, Entity station)
        {
            int slots = Slots(em, station);
            return slots > 0 && em.HasComponent<Hospital>(station) ? (int)math.round((100 - Mod.Setting.VolunteerUpkeepPercent) / (float)slots) : 0;
        }

        private void AddToFireStations()
        {
            if (!m_PrefabsToAdd.IsEmpty)
            {
                using var prefabs = m_PrefabsToAdd.ToEntityArray(Allocator.Temp);
                foreach (var p in prefabs)
                    EntityManager.AddComponentData(p, new HospitalData
                    {
                        m_AmbulanceCapacity = EntityManager.GetComponentData<FireStationData>(p).m_FireEngineCapacity,
                        m_HealthRange = new int2(0, 100),
                    });
                Log.Info($"Fire station ambulances: {prefabs.Length} fire station prefabs got ambulance slots");
            }
            if (m_StationsToAdd.IsEmpty) return;
            using var stations = m_StationsToAdd.ToEntityArray(Allocator.Temp);
            foreach (var e in stations)
                if (Slots(EntityManager, e) > 0) // helicopter-only depots stay fire-only
                    EntityManager.AddComponentData(e, default(Hospital));
        }

        private void RemoveFromFireStations()
        {
            EntityManager.RemoveComponent<Hospital>(m_StationsToRemove);
            EntityManager.RemoveComponent<HospitalData>(m_PrefabsToRemove);
            // Ambulances still out return and park at the fire station; this sweep (every 256 frames) deletes them.
            using var parked = m_Parked.ToEntityArray(Allocator.Temp);
            using var owners = m_Parked.ToComponentDataArray<Owner>(Allocator.Temp);
            for (int i = 0; i < parked.Length; i++)
                if (EntityManager.HasComponent<FireStation>(owners[i].m_Owner) && !EntityManager.HasComponent<Hospital>(owners[i].m_Owner))
                    EntityManager.AddComponent<Deleted>(parked[i]);
        }

        // ponytail: channel meaning depends on the ambulance mesh (like NefDispatchSystem.NefColors); tweak here if it looks off.
        internal static readonly ColorSet FireColors = new ColorSet { m_Channel0 = new Color(0.78f, 0.07f, 0.06f), m_Channel1 = new Color(0.95f, 0.95f, 0.95f), m_Channel2 = new Color(0.95f, 0.75f, 0.1f) };
        private readonly HashSet<Entity> m_NoTintLogged = new HashSet<Entity>();

        // ponytail: channel order guessed like FireColors (ch0 body); tweak if the stripes land wrong.
        private static ColorSet Set(uint body, uint stripe, uint trim) => new ColorSet { m_Channel0 = Rgb(body), m_Channel1 = Rgb(stripe), m_Channel2 = Rgb(trim) };
        private static Color Rgb(uint c) => new Color((c >> 16 & 255) / 255f, (c >> 8 & 255) / 255f, (c & 255) / 255f);

        /// <summary>FireLivery.m_On - 1. Saved by index: only append. Same order as SCHEMES in station-section.tsx.</summary>
        private static readonly ColorSet[] Schemes =
        {
            FireColors,
            new ColorSet { m_Channel0 = new Color(0.95f, 0.95f, 0.95f), m_Channel1 = new Color(0.9f, 0.1f, 0.08f), m_Channel2 = new Color(0.1f, 0.2f, 0.65f) }, // Vienna: white / red / blue
            Set(0xF2F2F2, 0xFF5A14, 0x1C2F6B), // white / orange
            Set(0xF2F2F2, 0xC8102E, 0x6E7276), // white / red / grey
            Set(0xF2F2F2, 0xC8E600, 0xA3141E), // white / lime / red
            Set(0xF5E600, 0xE32119, 0x007A3D), // yellow / red / green
            Set(0xD2EB1E, 0x00703C, 0xF2F2F2), // lime / green / white
            Set(0xF2F2F2, 0x0B5130, 0x0B5130), // white / dark green
        };
        internal static ColorSet? Scheme(int on) => on >= 1 && on <= Schemes.Length ? Schemes[on - 1] : (ColorSet?)null;
        private static bool Same(ColorSet a, ColorSet b) => a.m_Channel0.Equals(b.m_Channel0) && a.m_Channel1.Equals(b.m_Channel1) && a.m_Channel2.Equals(b.m_Channel2);

        /// <summary>Livery of the owning station (FireLivery), else the ambulance's own colours, else vanilla random variation.</summary>
        private void PaintAmbulances()
        {
            using var ambs = m_Ambulances.ToEntityArray(Allocator.Temp);
            foreach (var amb in ambs)
            {
                var owner = EntityManager.GetComponentData<Owner>(amb).m_Owner;
                var want = EntityManager.TryGetComponent(owner, out FireLivery l) ? Scheme(l.m_On) : null;
                // Own colours only where nothing else is set: a NEF or a hand-picked colour stays.
                if (want == null && OwnColors(amb) is ColorSet own && !Painted(amb)) want = own;
                Livery(amb, want);
            }
        }

        private bool Painted(Entity amb) => EntityManager.HasBuffer<CustomMeshColor>(amb) && EntityManager.IsComponentEnabled<CustomMeshColor>(amb)
            && EntityManager.GetBuffer<CustomMeshColor>(amb, true) is var c && c.Length == 1 && !System.Array.Exists(Schemes, s => Same(s, c[0].m_ColorSet));

        /// <summary>
        /// Colours of a mesh that would otherwise copy channels from its owner building (ColorSourceType.Parent):
        /// ambulances then take the hospital's colour theme when MeshColorSystem redraws them. Null = mesh does not.
        /// </summary>
        private ColorSet? OwnColors(Entity amb)
        {
            var em = EntityManager;
            if (!em.TryGetComponent(amb, out PrefabRef prefab) || !em.TryGetBuffer(prefab.m_Prefab, true, out DynamicBuffer<SubMesh> meshes)) return null;
            foreach (var mesh in meshes)
            {
                if (!em.TryGetBuffer(mesh.m_SubMesh, true, out DynamicBuffer<ColorVariation> colors)) continue;
                foreach (var c in colors)
                {
                    if (c.m_ColorSourceType != ColorSourceType.Parent || !c.hasExternalChannels) continue;
                    // ponytail: one colour set for all submeshes (CustomMeshColor has no more), picked by the vehicle's seed.
                    em.TryGetComponent(amb, out PseudoRandomSeed seed);
                    return colors[seed.m_Seed % colors.Length].m_ColorSet;
                }
            }
            return null;
        }

        /// <summary>Livery via the vanilla CustomMeshColor buffer (as NefDispatchSystem.ApplyColors); null = back to the random variation.</summary>
        private void Livery(Entity amb, ColorSet? want)
        {
            var em = EntityManager;
            if (!em.HasBuffer<CustomMeshColor>(amb))
            {
                if (want != null && m_NoTintLogged.Add(amb)) Log.Warn($"Ambulance {amb.Index}: body supports no custom colours, livery skipped");
                return;
            }
            bool enabled = em.IsComponentEnabled<CustomMeshColor>(amb);
            var custom = em.GetBuffer<CustomMeshColor>(amb, true);
            var now = enabled && custom.Length == 1 ? custom[0].m_ColorSet : (ColorSet?)null;
            if (want == null ? now == null || !System.Array.Exists(Schemes, s => Same(s, now.Value)) : now != null && Same(now.Value, want.Value)) return;
            if (want != null)
            {
                var buf = em.GetBuffer<CustomMeshColor>(amb);
                buf.Clear();
                buf.Add(new CustomMeshColor { m_ColorSet = want.Value });
            }
            em.SetComponentEnabled<CustomMeshColor>(amb, want != null);
            if (!em.HasComponent<BatchesUpdated>(amb)) em.AddComponent<BatchesUpdated>(amb);
        }

        /// <summary>Caps the station at <paramref name="ambulances"/> ambulances and <paramref name="engines"/> fire engines (-1 = not a fire station).</summary>
        private void Enforce(Entity station, int ambulances, int engines)
        {
            var em = EntityManager;
            int ambOut = 0, engOut = 0;
            m_ParkedAmb.Clear(); m_ParkedEng.Clear();
            // ponytail: helicopters are skipped and requests are not split by road type; vanilla fire stations have none.
            using var owned = em.GetBuffer<OwnedVehicle>(station, true).ToNativeArray(Allocator.Temp); // Livery changes components
            foreach (var v in owned)
            {
                var e = v.m_Vehicle;
                if (em.HasComponent<Helicopter>(e)) continue;
                bool parked = em.HasComponent<ParkedCar>(e);
                if (em.HasComponent<Ambulance>(e)) { if (parked) m_ParkedAmb.Add(e); else ambOut++; }
                else if (engines >= 0 && em.HasComponent<FireEngine>(e)) { if (parked) m_ParkedEng.Add(e); else engOut++; }
            }
            int ambFree = ambulances - ambOut, engFree = engines - engOut;

            for (int i = 0; i < m_ParkedAmb.Count; i++)
            {
                var a = em.GetComponentData<Ambulance>(m_ParkedAmb[i]);
                if (((a.m_State & AmbulanceFlags.Disabled) != 0) == (i >= ambFree)) continue;
                a.m_State ^= AmbulanceFlags.Disabled;
                em.SetComponentData(m_ParkedAmb[i], a);
            }
            for (int i = 0; i < m_ParkedEng.Count; i++)
            {
                var f = em.GetComponentData<FireEngine>(m_ParkedEng[i]);
                if (((f.m_State & FireEngineFlags.Disabled) != 0) == (i >= engFree)) continue;
                f.m_State ^= FireEngineFlags.Disabled;
                em.SetComponentData(m_ParkedEng[i], f);
            }

            var h = em.GetComponentData<Hospital>(station);
            if (ambFree <= 0 && (h.m_Flags & HospitalFlags.HasAvailableAmbulances) != 0)
            {
                h.m_Flags &= ~HospitalFlags.HasAvailableAmbulances;
                em.SetComponentData(station, h);
            }
            const FireStationFlags engineFlags = FireStationFlags.HasAvailableFireEngines | FireStationFlags.HasFreeFireEngines;
            if (engines >= 0 && engFree <= 0)
            {
                var fs = em.GetComponentData<FireStation>(station);
                if ((fs.m_Flags & engineFlags) != 0) { fs.m_Flags &= ~engineFlags; em.SetComponentData(station, fs); }
            }

            if (em.GetBuffer<ServiceDispatch>(station, true).Length == 0) return;
            var dispatches = em.GetBuffer<ServiceDispatch>(station);
            int ambReq = 0, engReq = 0;
            bool naw = IsNawStation(station);
            for (int i = 0; i < dispatches.Length; i++)
            {
                var r = dispatches[i].m_Request;
                bool drop = em.TryGetComponent(r, out HealthcareRequest hr)
                    ? hr.m_Type == HealthcareRequestType.Ambulance && (++ambReq > ambFree || (naw && LowAcuity(em, hr.m_Citizen)))
                    : engines >= 0 && em.HasComponent<FireRescueRequest>(r) && ++engReq > engFree;
                if (drop) dispatches.RemoveAt(i--);
            }
        }
    }
}
