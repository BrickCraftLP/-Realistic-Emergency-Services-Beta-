using Colossal.Entities;
using Colossal.UI.Binding;
using Game.Buildings;
using Game.Common;
using Game.Tools;
using Game.UI.InGame;
using Game.Vehicles;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Ambulance = Game.Vehicles.Ambulance;
using Hospital = Game.Buildings.Hospital;

namespace RealisticEMS
{
    /// <summary>Hospital stats in the selected-building panel: beds, ambulances, incoming patients and wards. Rendered by UI/src/mods/detail-sections.tsx.</summary>
    public partial class HospitalSection : InfoSectionBase
    {
        protected override string group => nameof(HospitalSection);

        private UnitNamingSystem m_Units;
        private EntityQuery m_Ambulances;
        private int m_Beds, m_Used, m_ByAmbulance, m_Ambs, m_Home, m_OnRoad;
        private bool m_Accepts;
        private readonly List<(Entity e, string callsign, string status, float progress, string eta)> m_Incoming = new List<(Entity, string, string, float, string)>();
        private readonly List<(string name, int beds, int patients, int used, int limit)> m_Wards = new List<(string, int, int, int, int)>();

        public static void Install(World world, List<ISectionSource> sections) =>
            sections.Insert(0, world.GetOrCreateSystemManaged<HospitalSection>());

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Units = World.GetOrCreateSystemManaged<UnitNamingSystem>();
            m_Ambulances = GetEntityQuery(ComponentType.ReadOnly<Ambulance>(), ComponentType.ReadOnly<Target>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        }

        protected override void Reset() { m_Incoming.Clear(); m_Wards.Clear(); m_Beds = m_Used = m_ByAmbulance = m_Ambs = m_Home = m_OnRoad = 0; }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            var em = EntityManager;
            var h = selectedEntity;
            visible = em.HasComponent<Hospital>(h) && em.HasBuffer<Patient>(h) && !HospitalSelectionSystem.IsOutside(em, h);
            if (!visible) return;
            Reset();
            var patients = em.GetBuffer<Patient>(h, true);
            m_Used = patients.Length;
            for (int i = 0; i < patients.Length; i++)
                if (em.TryGetComponent(patients[i].m_Patient, out ByAmbulance b) && b.m_Hospital == h) m_ByAmbulance++;
            m_Beds = WardSystem.BedLimit(em, h);
            m_Accepts = HospitalSelectionSystem.CanAcceptPatients(em.GetComponentData<Hospital>(h)) && !WardSystem.AutoClosed(em, h) && m_Used < m_Beds;
            if (em.TryGetBuffer<OwnedVehicle>(h, true, out var owned))
                for (int i = 0; i < owned.Length; i++)
                {
                    var v = owned[i].m_Vehicle;
                    if (!em.HasComponent<Ambulance>(v)) continue;
                    m_Ambs++;
                    if (em.HasComponent<ParkedCar>(v)) m_Home++;
                }
            using var all = m_Ambulances.ToEntityArray(Allocator.Temp);
            foreach (var v in all)
            {
                if ((em.GetComponentData<Ambulance>(v).m_State & AmbulanceFlags.Transporting) == 0 || em.GetComponentData<Target>(v).m_Target != h) continue;
                if (!em.HasComponent<Game.Vehicles.Helicopter>(v)) m_OnRoad++;
                var (progress, _, minutes) = Travel.Of(em, v);
                var reason = m_Units.TryGetCode(v, out var code) && code != null ? code.Reason : "";
                m_Incoming.Add((v, m_Units.CallsignOf(v), reason, progress, minutes < 0 ? "" : $"~{minutes} min"));
            }
            WardSystem.WardStats(em, h, m_Wards);
        }

        protected override void OnProcess() { }

        public override void OnWriteProperties(IJsonWriter w)
        {
            w.PropertyName("id"); w.Write(selectedEntity.Index);
            w.PropertyName("beds"); w.Write(m_Beds);
            w.PropertyName("used"); w.Write(m_Used);
            w.PropertyName("byAmbulance"); w.Write(m_ByAmbulance);
            w.PropertyName("ambulances"); w.Write(m_Ambs);
            w.PropertyName("ambulancesHome"); w.Write(m_Home);
            w.PropertyName("accepts"); w.Write(m_Accepts);
            w.PropertyName("onRoad"); w.Write(m_OnRoad);
            w.PropertyName("roadLimit"); w.Write(HospitalSelectionSystem.RoadLimit(EntityManager, selectedEntity));
            w.PropertyName("incoming"); w.ArrayBegin(m_Incoming.Count);
            foreach (var u in m_Incoming)
            {
                w.TypeBegin("ems.Incoming");
                w.PropertyName("entity"); w.Write(u.e);
                w.PropertyName("callsign"); w.Write(u.callsign);
                w.PropertyName("status"); w.Write(u.status);
                w.PropertyName("progress"); w.Write(u.progress);
                w.PropertyName("eta"); w.Write(u.eta);
                w.TypeEnd();
            }
            w.ArrayEnd();
            w.PropertyName("wards"); w.ArrayBegin(m_Wards.Count);
            foreach (var ward in m_Wards)
            {
                w.TypeBegin("ems.WardBeds");
                w.PropertyName("name"); w.Write(ward.name);
                w.PropertyName("beds"); w.Write(ward.beds);
                w.PropertyName("patients"); w.Write(ward.patients);
                w.PropertyName("used"); w.Write(ward.used);
                w.PropertyName("limit"); w.Write(ward.limit);
                w.TypeEnd();
            }
            w.ArrayEnd();
        }
    }
}
