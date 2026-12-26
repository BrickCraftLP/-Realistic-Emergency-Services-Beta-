using Colossal.Entities;
using Colossal.Serialization.Entities;
using Game;
using Game.Areas;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Pathfind;
using Game.Simulation;
using Game.Tools;
using Game.Vehicles;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Ambulance = Game.Vehicles.Ambulance;
using Hospital = Game.Buildings.Hospital;
using Node = Game.Areas.Node;
using Transform = Game.Objects.Transform;

namespace RealisticEMS
{
    /// <summary>City this one shares ambulances and hospitals with. No entries: every city.</summary>
    [InternalBufferCapacity(0)]
    public struct CityPartner : IBufferElementData, ISerializable
    {
        public Entity m_City;
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter => writer.Write(m_City);
        public void Deserialize<TReader>(TReader reader) where TReader : IReader => reader.Read(out m_City);
    }

    /// <summary>
    /// Rules of the city tool, ambulances only. Ambulances stay in the city of their station unless it shares and the other
    /// city receives. Hospitals take other cities' ambulances only if their city shares them. Whatever is outside every city is
    /// not restricted.
    /// </summary>
    public static class Cities
    {
        private static readonly List<(Entity e, float2[] ring)> s_All = new List<(Entity, float2[])>();
        private static int s_Frame = -1;

        /// <summary>All cities with their outline, read once per rendered frame.</summary>
        private static List<(Entity e, float2[] ring)> All(EntityManager em)
        {
            if (s_Frame == UnityEngine.Time.frameCount) return s_All;
            s_Frame = UnityEngine.Time.frameCount;
            s_All.Clear();
            using var q = em.CreateEntityQuery(ComponentType.ReadOnly<CityArea>(), ComponentType.ReadOnly<Node>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            using var found = q.ToEntityArray(Allocator.Temp);
            foreach (var e in found) s_All.Add((e, EmsAreas.Ring(em, e)));
            s_All.Sort((a, b) => em.GetComponentData<CityArea>(a.e).m_Number.CompareTo(em.GetComponentData<CityArea>(b.e).m_Number));
            return s_All;
        }

        public static IEnumerable<Entity> List(EntityManager em) { foreach (var (e, _) in new List<(Entity e, float2[] ring)>(All(em))) yield return e; }

        /// <summary>City at this position, Null if none. Cities cannot overlap each other.</summary>
        public static Entity At(EntityManager em, float3 pos)
        {
            foreach (var (e, ring) in All(em)) if (EmsAreas.Inside(ring, pos.xz) && em.HasComponent<CityArea>(e)) return e;
            return Entity.Null;
        }

        public static Entity Of(EntityManager em, Entity building) => em.TryGetComponent(building, out Transform t) ? At(em, t.m_Position) : Entity.Null;

        /// <summary>The switches of both cities allow ambulances of <paramref name="from"/> to work for <paramref name="to"/>. The reserve is not checked.</summary>
        public static bool Shares(EntityManager em, Entity from, Entity to)
        {
            if (from == to || from == Entity.Null || to == Entity.Null) return true;
            var a = em.GetComponentData<CityArea>(from);
            var b = em.GetComponentData<CityArea>(to);
            return a.m_Share && b.m_Receive && IsPartner(em, from, to);
        }

        /// <summary>Partner by choice, or because none is chosen. Deleted cities do not count.</summary>
        private static bool IsPartner(EntityManager em, Entity from, Entity to)
        {
            if (!em.TryGetBuffer(from, true, out DynamicBuffer<CityPartner> partners)) return true;
            bool any = false;
            foreach (var p in partners)
            {
                if (p.m_City == to) return true;
                any |= em.Exists(p.m_City) && em.HasComponent<CityArea>(p.m_City) && !em.HasComponent<Deleted>(p.m_City);
            }
            return !any;
        }

        /// <summary>May an ambulance of this station bring patients to this hospital, special wards aside? In another city only if that
        /// city shares its hospitals with the station's. A hospital outside every city, the map edge included, is not in the station's city.</summary>
        public static bool MayDeliver(EntityManager em, Entity station, Entity hospital)
        {
            var home = Of(em, station);
            if (home == Entity.Null) return true;
            var city = Of(em, hospital);
            return city == home || city != Entity.Null && em.GetComponentData<CityArea>(city).m_ShareHospitals && IsPartner(em, city, home);
        }

        /// <summary>Order of hospitals for a patient: 0 in the city of the call, 1 where the ambulance's station may deliver, 2 any other.
        /// Without a station (helicopters, doctor cars) all are equal.</summary>
        public static int HospitalRank(EntityManager em, Entity callCity, Entity station, Entity hospital) =>
            station == Entity.Null || callCity != Entity.Null && Of(em, hospital) == callCity ? 0 : MayDeliver(em, station, hospital) ? 1 : 2;

        /// <summary>Ambulances parked at this station and ready to go, helicopters aside.</summary>
        public static int Free(EntityManager em, Entity station)
        {
            int n = 0;
            if (!em.TryGetBuffer(station, true, out DynamicBuffer<OwnedVehicle> owned)) return 0;
            foreach (var v in owned)
                if (em.HasComponent<ParkedCar>(v.m_Vehicle) && em.TryGetComponent(v.m_Vehicle, out Ambulance a) && (a.m_State & AmbulanceFlags.Disabled) == 0
                    && !em.HasComponent<Game.Vehicles.Helicopter>(v.m_Vehicle)) n++;
            return n;
        }

        public enum Rank { Own, Lent, Overdue, No }

        /// <summary>How good a station is for a call. Unrestricted: same city, or one of both is in no city.</summary>
        public static Rank Judge(bool unrestricted, bool shares, int free, int reserve, bool noStation, bool overdue) =>
            unrestricted ? Rank.Own : shares && free > reserve ? Rank.Lent : noStation || overdue ? Rank.Overdue : Rank.No;

        /// <summary>Response minutes a call waits for an ambulance of its own city.</summary>
        public static int WaitMinutes(AmpdsLevel level) =>
            level == AmpdsLevel.Echo ? Mod.Setting.CityWaitEcho : level == AmpdsLevel.Delta ? Mod.Setting.CityWaitDelta
            : level == AmpdsLevel.Charlie ? Mod.Setting.CityWaitCharlie : level == AmpdsLevel.Bravo ? Mod.Setting.CityWaitBravo : Mod.Setting.CityWaitAlpha;

        public static void SelfCheck()
        {
            if (Judge(true, false, 0, 5, false, false) != Rank.Own || Judge(false, true, 2, 1, false, false) != Rank.Lent
                || Judge(false, true, 1, 1, false, false) != Rank.No || Judge(false, true, 1, 1, false, true) != Rank.Overdue
                || Judge(false, false, 9, 0, false, false) != Rank.No || Judge(false, false, 9, 0, true, false) != Rank.Overdue)
                Log.Error("self-check failed: city lending rules");
        }
    }

    /// <summary>
    /// Corrects the station vanilla found for an ambulance call before HealthcareDispatchSystem sends it: the search knows
    /// districts, but no cities, and finds nothing when every ambulance assigned to the call's district is out.
    /// A changed station starts a new vehicle that finds its own route (m_Origin = the building, path cleared).
    /// </summary>
    public partial class CityDispatchSystem : GameSystemBase
    {
        private SimulationSystem m_Sim;
        private RoadReachSystem m_Reach;
        private EntityQuery m_Requests, m_Stations;
        private readonly Dictionary<Entity, uint> m_Since = new Dictionary<Entity, uint>(); // open request -> first seen. ponytail: not saved, waits start again after loading
        private readonly HashSet<Entity> m_Held = new HashSet<Entity>(); // requests we turned down: retried without vanilla's growing pause

        private readonly Dictionary<Entity, (int free, bool any)> m_Fleet = new Dictionary<Entity, (int, bool)>(); // city -> free ambulances, has any at all. Counted once per tick, when needed

        public override int GetUpdateInterval(SystemUpdatePhase phase) => 16; // same as HealthcareDispatchSystem, whose offset it inherits

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Sim = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_Reach = World.GetOrCreateSystemManaged<RoadReachSystem>();
            m_Requests = GetEntityQuery(ComponentType.ReadOnly<HealthcareRequest>(), ComponentType.ReadWrite<ServiceRequest>(), ComponentType.Exclude<Dispatched>(), ComponentType.Exclude<Deleted>());
            m_Stations = GetEntityQuery(ComponentType.ReadOnly<Hospital>(), ComponentType.ReadOnly<Transform>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            RequireForUpdate(m_Requests);
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode) { base.OnGamePreload(purpose, mode); m_Since.Clear(); m_Held.Clear(); }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            var em = EntityManager;
            uint now = m_Sim.frameIndex;
            m_Fleet.Clear();
            if (m_Since.Count > 0 && (now >> 4 & 63) == 0)
                foreach (var gone in new List<Entity>(m_Since.Keys)) if (!em.Exists(gone)) { m_Since.Remove(gone); m_Held.Remove(gone); }

            using var requests = m_Requests.ToEntityArray(Allocator.Temp);
            foreach (var r in requests)
            {
                var hr = em.GetComponentData<HealthcareRequest>(r);
                if (hr.m_Type != HealthcareRequestType.Ambulance) continue;
                var sr = em.GetComponentData<ServiceRequest>(r);
                bool reversed = (sr.m_Flags & ServiceRequestFlags.Reversed) != 0;
                if (!reversed && !m_Since.ContainsKey(r)) m_Since[r] = now;
                if (!em.TryGetComponent(r, out PathInformation path))
                {
                    if (m_Held.Contains(r) && sr.m_Cooldown > 1) { sr.m_Cooldown = 1; em.SetComponentData(r, sr); }
                    continue;
                }
                if ((path.m_State & PathFlags.Pending) != 0) continue;
                if (reversed) CheckReversed(r, hr, path); else Check(r, hr.m_Citizen, path, now);
            }
        }

        /// <summary>A free ambulance (or station) found this call by itself.</summary>
        private void CheckReversed(Entity r, HealthcareRequest hr, PathInformation path)
        {
            var em = EntityManager;
            var call = path.m_Destination;
            if (call == Entity.Null || !em.TryGetComponent(call, out HealthcareRequest target) || !Place(target.m_Citizen, out _, out var pos, out _)) return;
            uint now = m_Sim.frameIndex;
            if (RankOf(StationOf(hr.m_Citizen), Cities.At(em, pos), Overdue(call, target.m_Citizen, now)) != Cities.Rank.No) return;
            path.m_Destination = Entity.Null;
            em.SetComponentData(r, path);
        }

        private void Check(Entity r, Entity patient, PathInformation path, uint now)
        {
            var em = EntityManager;
            if (!Place(patient, out var at, out var pos, out var district)) return;
            var city = Cities.At(em, pos);
            bool overdue = Overdue(r, patient, now);
            var found = StationOf(path.m_Origin);
            var foundRank = found == Entity.Null ? Cities.Rank.No : RankOf(found, city, overdue);
            if (foundRank <= Cities.Rank.Lent) { m_Held.Remove(r); return; }

            var districts = GetBufferLookup<ServiceDistrict>(true);
            using var stations = m_Stations.ToEntityArray(Allocator.Temp);
            var best = Entity.Null; float bestScore = float.MaxValue; var bestRank = Cities.Rank.No;
            foreach (var s in stations)
            {
                if (s == found || (em.GetComponentData<Hospital>(s).m_Flags & HospitalFlags.HasAvailableAmbulances) == 0) continue;
                if (!Mod.Setting.OutsideEms && HospitalSelectionSystem.IsOutside(em, s)) continue;
                bool assigned = AreaUtils.CheckServiceDistrict(district, s, districts);
                // Nothing found: vanilla already searched the assigned stations and none can get there.
                if (found == Entity.Null && assigned) continue;
                var rank = RankOf(s, city, overdue);
                if (rank == Cities.Rank.No || rank >= foundRank || !m_Reach.Connected(s, at)) continue;
                // ponytail: straight-line distance, like the other station pickers
                float score = math.distance(pos, em.GetComponentData<Transform>(s).m_Position) + (int)rank * 1000000f + (assigned ? 0f : 100000f);
                if (score < bestScore) { bestScore = score; best = s; bestRank = rank; }
            }
            if (best == Entity.Null && foundRank == Cities.Rank.Overdue) { m_Held.Remove(r); return; } // time is up and no one closer to home: the one vanilla found
            if (best == Entity.Null && found == Entity.Null) return; // vanilla retries as usual
            path.m_Origin = best;
            em.SetComponentData(r, path);
            if (em.HasBuffer<PathElement>(r)) em.GetBuffer<PathElement>(r).Clear(); // route of the other station
            if (best != Entity.Null)
            {
                m_Held.Remove(r);
                Log.Info($"cities: call patient={patient.Index} station={best.Index} instead of {(found == Entity.Null ? "none" : found.Index.ToString())} ({bestRank})");
            }
            else if (m_Held.Add(r)) Log.Info($"cities: call patient={patient.Index} waits for an ambulance of its own city={city.Index}, station={found.Index} is not allowed");
        }

        private Cities.Rank RankOf(Entity station, Entity city, bool overdue)
        {
            var em = EntityManager;
            if (city == Entity.Null) return Cities.Rank.Own;
            var home = Cities.Of(em, station);
            if (home == city || home == Entity.Null) return Cities.Rank.Own;
            if (m_Fleet.Count == 0)
            {
                using var stations = m_Stations.ToEntityArray(Allocator.Temp);
                foreach (var s in stations)
                {
                    if (HospitalSelectionSystem.IsOutside(em, s)) continue;
                    var c = Cities.Of(em, s);
                    m_Fleet.TryGetValue(c, out var f);
                    m_Fleet[c] = (f.free + Cities.Free(em, s), f.any || HasAmbulances(em, s));
                }
            }
            m_Fleet.TryGetValue(home, out var lender); m_Fleet.TryGetValue(city, out var own);
            return Cities.Judge(false, Cities.Shares(em, home, city), lender.free, em.GetComponentData<CityArea>(home).m_Reserve, !own.any, overdue);
        }

        /// <summary>Station that owns a road ambulance, out or parked.</summary>
        private static bool HasAmbulances(EntityManager em, Entity station)
        {
            if ((em.GetComponentData<Hospital>(station).m_Flags & HospitalFlags.HasAvailableAmbulances) != 0) return true;
            if (!em.TryGetBuffer(station, true, out DynamicBuffer<OwnedVehicle> owned)) return false;
            foreach (var v in owned)
                if (em.TryGetComponent(v.m_Vehicle, out Ambulance a) && !em.HasComponent<Game.Vehicles.Helicopter>(v.m_Vehicle) && !NefDispatchSystem.IsNef(em, v.m_Vehicle)
                    && !(em.HasComponent<ParkedCar>(v.m_Vehicle) && (a.m_State & AmbulanceFlags.Disabled) != 0)) return true; // hospitals that leave calls to depots do not count
            return false;
        }

        private bool Overdue(Entity request, Entity patient, uint now)
        {
            uint waited = m_Since.TryGetValue(request, out var since) ? now - since : 0;
            // Not Ampds.Classify: that would use up a code forced in the debug tab.
            if (!Ampds.Forced.TryGetValue(patient, out var code) && EntityManager.TryGetComponent(patient, out HealthProblem hp))
                code = Ampds.Situation(EntityManager, patient, hp.m_Flags, hp.m_Event);
            return waited >= Cities.WaitMinutes(code?.Level ?? AmpdsLevel.Alpha) * OnSceneCareSystem.FramesPerResponseMinute;
        }

        /// <summary>The building itself, or the owner of the vehicle.</summary>
        private Entity StationOf(Entity e) =>
            e != Entity.Null && EntityManager.HasComponent<Ambulance>(e) && EntityManager.TryGetComponent(e, out Owner o) ? o.m_Owner : e;

        /// <summary>Where the patient is; district only when in a building.</summary>
        private bool Place(Entity patient, out Entity at, out float3 pos, out Entity district)
        {
            var em = EntityManager;
            district = Entity.Null; pos = default;
            at = em.TryGetComponent(patient, out CurrentBuilding b) ? b.m_CurrentBuilding : em.TryGetComponent(patient, out CurrentTransport t) ? t.m_CurrentTransport : Entity.Null;
            if (!em.TryGetComponent(at, out Transform tr)) return false;
            pos = tr.m_Position;
            if (em.TryGetComponent(at, out CurrentDistrict d)) district = d.m_District;
            return true;
        }
    }
}
