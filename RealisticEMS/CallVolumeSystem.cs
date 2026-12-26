using Colossal.Entities;
using Game;
using Game.Citizens;
using Game.Common;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace RealisticEMS
{
    public enum CallVolume { Few, Balanced, Many }

    /// <summary>
    /// Shapes vanilla sick/injured calls. Runs before AddHealthProblemSystem applies the events.
    /// Each call gets the multiplier CallVolume (Few 1/4, Balanced 1/2, Many 1) x CallCurves (its AMPDS protocol, weekday or
    /// weekend, hour) when Setting.TimeOfDayCalls is on. Below 1 the call is dropped by chance; above 1 it is kept and extra
    /// calls of the same protocol go to random healthy citizens, the way DispatchUISystem.DebugCall raises them; extra traffic
    /// calls (29) start a real vanilla accident instead (DispatchUISystem.StartAccident).
    /// Deaths, crime victims and debug calls (Ampds.Forced, which the extras use too) are never touched.
    /// Nobody on a hospital's, ambulance station's or fire station's grounds (inside or on the lot) calls: the crews there look after them.
    /// </summary>
    public partial class CallVolumeSystem : GameSystemBase
    {
        private EntityQuery m_Events, m_Healthy, m_Roads, m_Stations;
        // Traffic accident event -> keep its patients. Decided once per crash, so every person in it gets an ambulance or none
        // (AccidentVictimSystem); crashes this system started are always kept, else an extra crash would be thinned or multiplied again.
        private static readonly System.Collections.Generic.Dictionary<Entity, bool> s_Crashes = new System.Collections.Generic.Dictionary<Entity, bool>();
        private TimeSystem m_Time;
        private Unity.Mathematics.Random m_Random;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Events = GetEntityQuery(ComponentType.ReadOnly<Event>(), ComponentType.ReadOnly<Game.Events.AddHealthProblem>());
            m_Healthy = GetEntityQuery(ComponentType.ReadOnly<Citizen>(), ComponentType.ReadOnly<CurrentBuilding>(), ComponentType.Exclude<HealthProblem>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Roads = GetEntityQuery(ComponentType.ReadOnly<Game.Net.Edge>(), ComponentType.ReadOnly<Game.Net.Road>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Stations = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Game.Objects.Transform>(), ComponentType.ReadOnly<Game.Prefabs.PrefabRef>() },
                Any = new[] { ComponentType.ReadOnly<Game.Buildings.Hospital>(), ComponentType.ReadOnly<Game.Buildings.FireStation>() }, // ambulance stations are Hospital
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() },
            });
            m_Time = World.GetOrCreateSystemManaged<TimeSystem>();
            m_Random = new Unity.Mathematics.Random((uint)System.Environment.TickCount | 1u);
            RequireForUpdate(m_Events);
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            s_Crashes.Clear();
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            float volume = Mod.Setting.CallVolume switch { CallVolume.Few => 0.25f, CallVolume.Balanced => 0.5f, _ => 1f };
            bool clock = Mod.Setting.TimeOfDayCalls;
            var em = EntityManager;
            var now = m_Time.GetCurrentDateTime();
            bool weekend = now.DayOfWeek == System.DayOfWeek.Saturday || now.DayOfWeek == System.DayOfWeek.Sunday;
            using var events = m_Events.ToEntityArray(Allocator.Temp);
            NativeArray<ArchetypeChunk> healthy = default;
            foreach (var e in events)
            {
                var ev = em.GetComponentData<Game.Events.AddHealthProblem>(e);
                if (Ampds.Forced.ContainsKey(ev.m_Target)) continue; // crime victim / debug call / our own extra: always comes through
                bool call = (ev.m_Flags & (HealthProblemFlags.Sick | HealthProblemFlags.Injured)) != 0 && (ev.m_Flags & HealthProblemFlags.Dead) == 0;
                if (!call) continue;
                if (OnStationGrounds(ev.m_Target)) { em.DestroyEntity(e); continue; }
                bool crash = ev.m_Event != Entity.Null && em.HasComponent<Game.Events.TrafficAccident>(ev.m_Event);
                if (crash && s_Crashes.TryGetValue(ev.m_Event, out bool keep)) { if (!keep) em.DestroyEntity(e); continue; } // second person of a decided crash
                float m = volume;
                int protocol = 0;
                if (clock && Ampds.Situation(em, ev.m_Target, ev.m_Flags, ev.m_Event) is AmpdsCode code)
                {
                    protocol = code.Protocol;
                    m *= CallCurves.Get(protocol, weekend, now.Hour);
                }
                if (m < 1f)
                {
                    bool drop = m_Random.NextFloat() >= m;
                    if (drop) em.DestroyEntity(e);
                    if (crash) s_Crashes[ev.m_Event] = !drop;
                    continue;
                }
                if (crash) s_Crashes[ev.m_Event] = true;
                float more = m - 1f;
                int extra = (int)more + (m_Random.NextFloat() < more - (int)more ? 1 : 0);
                if (extra == 0) continue;
                if (protocol == 29) { for (int i = 0; i < extra; i++) Crash(); continue; } // real wreck: vanilla picks cars and injured
                if (!healthy.IsCreated) healthy = m_Healthy.ToArchetypeChunkArray(Allocator.Temp); // not every citizen: a big city has hundreds of thousands
                for (int i = 0; i < extra; i++) Extra(protocol, healthy);
            }
            if (healthy.IsCreated) healthy.Dispose();
            if (s_Crashes.Count > 0) foreach (var c in new System.Collections.Generic.List<Entity>(s_Crashes.Keys)) if (!em.Exists(c)) s_Crashes.Remove(c);
        }

        /// <summary>In a hospital, ambulance station or fire station, or walking or driving on its lot.</summary>
        private bool OnStationGrounds(Entity citizen)
        {
            var em = EntityManager;
            if (em.TryGetComponent(citizen, out CurrentBuilding cb))
                return em.HasComponent<Game.Buildings.Hospital>(cb.m_CurrentBuilding) || em.HasComponent<Game.Buildings.FireStation>(cb.m_CurrentBuilding);
            if (!em.TryGetComponent(citizen, out CurrentTransport ct)) return false;
            var body = em.TryGetComponent(ct.m_CurrentTransport, out Game.Creatures.CurrentVehicle v) ? v.m_Vehicle : ct.m_CurrentTransport;
            if (!em.TryGetComponent(body, out Game.Objects.Transform at)) return false;
            using var stations = m_Stations.ToEntityArray(Allocator.Temp);
            foreach (var h in stations)
            {
                if (!em.TryGetComponent(em.GetComponentData<Game.Prefabs.PrefabRef>(h).m_Prefab, out Game.Prefabs.BuildingData data)) continue;
                var t = em.GetComponentData<Game.Objects.Transform>(h);
                var local = math.mul(math.inverse(t.m_Rotation), at.m_Position - t.m_Position);
                if (math.all(math.abs(local.xz) <= (float2)data.m_LotSize * 4f)) return true; // lot cells are 8 m
            }
            return false;
        }

        /// <summary>Extra traffic call: a vanilla accident on a random road segment that has cars on it and no accident yet.</summary>
        private void Crash()
        {
            var em = EntityManager;
            using var roads = m_Roads.ToEntityArray(Allocator.Temp);
            for (int tries = 0; tries < 50 && roads.Length > 0; tries++)
            {
                var edge = roads[m_Random.NextInt(roads.Length)];
                if (em.HasComponent<Game.Events.AccidentSite>(edge) || !DispatchUISystem.HasCars(em, edge)) continue;
                var ev = DispatchUISystem.StartAccident(em, edge);
                if (ev == Entity.Null) return;
                s_Crashes[ev] = true;
                Log.Debug($"call_volume extra crash edge={edge.Index} event={ev.Index}");
                return;
            }
        }

        /// <summary>One extra call of this protocol on a random healthy citizen; the code is fixed via Ampds.Forced.</summary>
        // ponytail: random chunk, then random citizen in it; citizens in half-empty chunks are picked a little more often.
        private void Extra(int protocol, NativeArray<ArchetypeChunk> healthy)
        {
            var em = EntityManager;
            for (int tries = 0; tries < 8 && healthy.Length > 0; tries++)
            {
                var chunk = healthy[m_Random.NextInt(healthy.Length)];
                if (chunk.Count == 0) continue;
                var t = chunk.GetNativeArray(em.GetEntityTypeHandle())[m_Random.NextInt(chunk.Count)];
                if (Ampds.Forced.ContainsKey(t) || em.HasComponent<HealthProblem>(t) || !em.TryGetComponent(t, out Citizen c) || OnStationGrounds(t)) continue;
                if (protocol == 24 && ((c.m_State & CitizenFlags.Male) != 0 || c.GetAge() != CitizenAge.Adult)) continue; // pregnancy
                var code = Ampds.PickIn(protocol, c.m_Health, t.Index * 31 + t.Version);
                if (code == null) return;
                Ampds.Forced[t] = code;
                var flags = (CallCurves.IsInjury(protocol) ? HealthProblemFlags.Injured : HealthProblemFlags.Sick) | HealthProblemFlags.RequireTransport;
                VehicleOps.RaiseHealthProblem(em, t, flags);
                Log.Debug($"call_volume extra call {code} citizen={t.Index}");
                return;
            }
        }
    }
}
