using System.Collections.Generic;
using Colossal.Entities;
using Game;
using Game.Citizens;
using Game.Common;
using Game.Events;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;

namespace RealisticEMS
{
    /// <summary>
    /// Traffic accidents: everyone in a crashed car is a patient and gets an ambulance (vanilla only hurts some of them).
    /// Each person gets the same AddHealthProblem vanilla gives its own accident injured (m_Event = the accident), so
    /// Ampds codes them 29 and every patient makes its own vanilla healthcare request. CallVolumeSystem decides per crash.
    /// </summary>
    public partial class AccidentVictimSystem : GameSystemBase
    {
        private EntityQuery m_Cars;
        private readonly Dictionary<Entity, Entity> m_Done = new Dictionary<Entity, Entity>(); // citizen -> accident it was hurt in

        public override int GetUpdateInterval(SystemUpdatePhase phase) => 16;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Cars = GetEntityQuery(ComponentType.ReadOnly<InvolvedInAccident>(), ComponentType.ReadOnly<Game.Vehicles.Passenger>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            RequireForUpdate(m_Cars);
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            m_Done.Clear();
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            var em = EntityManager;
            using var cars = m_Cars.ToEntityArray(Allocator.Temp);
            foreach (var car in cars)
            {
                var ev = em.GetComponentData<InvolvedInAccident>(car).m_Event;
                if (!em.Exists(ev) || !em.HasComponent<TrafficAccident>(ev)) continue;
                using var passengers = em.GetBuffer<Game.Vehicles.Passenger>(car, true).ToNativeArray(Allocator.Temp); // events are created below
                for (int i = 0; i < passengers.Length; i++)
                {
                    if (!em.TryGetComponent(passengers[i].m_Passenger, out Game.Creatures.Resident r)) continue;
                    var citizen = r.m_Citizen;
                    if (citizen == Entity.Null || m_Done.ContainsKey(citizen) || em.HasComponent<HealthProblem>(citizen)) continue;
                    m_Done[citizen] = ev;
                    var e = em.CreateEntity(ComponentType.ReadWrite<Game.Common.Event>(), ComponentType.ReadWrite<AddHealthProblem>());
                    em.SetComponentData(e, new AddHealthProblem { m_Event = ev, m_Target = citizen, m_Flags = HealthProblemFlags.Injured | HealthProblemFlags.RequireTransport });
                    Log.Debug($"accident event={ev.Index} car={car.Index} occupant={citizen.Index} injured");
                }
            }
            foreach (var c in new List<Entity>(m_Done.Keys)) if (!em.Exists(m_Done[c])) m_Done.Remove(c); // accident over
        }
    }
}
