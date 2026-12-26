using Game;
using Game.Buildings;
using Game.Common;
using Game.Objects;
using Game.Tools;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;

namespace RealisticEMS
{
    /// <summary>
    /// Setting.OutsideEms off: map-edge outside connections stop sending ambulances. Same mechanism as DepotOnlyDispatchSystem:
    /// after HospitalAISystem recomputes the flags, clear HasAvailableAmbulances on them and disable their parked ambulances,
    /// so the ambulance pathfind (HealthcarePathfindSetup) finds no source there. Vehicles already on the road finish their call.
    /// </summary>
    public partial class OutsideEmsSystem : GameSystemBase
    {
        private EntityQuery m_Outside, m_Parked;

        private Game.Simulation.SimulationSystem m_Simulation;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Simulation = World.GetOrCreateSystemManaged<Game.Simulation.SimulationSystem>();
            m_Outside = GetEntityQuery(ComponentType.ReadWrite<Hospital>(), ComponentType.ReadOnly<OutsideConnection>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Parked = GetEntityQuery(ComponentType.ReadWrite<Ambulance>(), ComponentType.ReadOnly<ParkedCar>(), ComponentType.ReadOnly<Owner>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            RequireForUpdate(m_Outside);
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (!HospitalSelectionSystem.AroundStationTick(m_Simulation.frameIndex)) return;
            if (Mod.Setting.OutsideEms) return;
            var hospitals = m_Outside.ToComponentDataArray<Hospital>(Allocator.Temp);
            {
                bool changed = false;
                for (int i = 0; i < hospitals.Length; i++)
                {
                    var h = hospitals[i];
                    if ((h.m_Flags & (HospitalFlags.HasAvailableAmbulances | HospitalFlags.HasAvailableMedicalHelicopters)) == 0) continue;
                    h.m_Flags &= ~(HospitalFlags.HasAvailableAmbulances | HospitalFlags.HasAvailableMedicalHelicopters);
                    hospitals[i] = h;
                    changed = true;
                }
                if (changed) m_Outside.CopyFromComponentDataArray(hospitals);
            }
            hospitals.Dispose();
            using var owners = m_Parked.ToComponentDataArray<Owner>(Allocator.Temp);
            var parked = m_Parked.ToComponentDataArray<Ambulance>(Allocator.Temp);
            bool any = false;
            for (int i = 0; i < parked.Length; i++)
            {
                var a = parked[i];
                if ((a.m_State & AmbulanceFlags.Disabled) != 0 || !HospitalSelectionSystem.IsOutside(EntityManager, owners[i].m_Owner)) continue;
                a.m_State |= AmbulanceFlags.Disabled;
                parked[i] = a;
                any = true;
            }
            if (any) m_Parked.CopyFromComponentDataArray(parked);
            parked.Dispose();
        }
    }
}
