using Colossal.Entities;
using Colossal.UI.Binding;
using Game.Areas;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Game.UI.InGame;
using Game.Vehicles;
using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Ambulance = Game.Vehicles.Ambulance;
using Hospital = Game.Buildings.Hospital;

namespace RealisticEMS
{
    /// <summary>Panel of a city drawn by the player: its ambulances and hospitals, who it shares with, its color. Rendered by UI/src/mods/city-section.tsx.</summary>
    public partial class CityAreaSection : InfoSectionBase
    {
        public const int MaxReserve = 20;
        protected override string group => nameof(CityAreaSection);
        private EntityQuery m_Hospitals, m_Requests;
        private string m_Data = "";

        public static void Install(World world, List<ISectionSource> sections) => sections.Insert(0, world.GetOrCreateSystemManaged<CityAreaSection>());

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Hospitals = GetEntityQuery(ComponentType.ReadOnly<Hospital>(), ComponentType.ReadOnly<Game.Objects.Transform>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Requests = GetEntityQuery(ComponentType.ReadOnly<HealthcareRequest>(), ComponentType.ReadOnly<ServiceRequest>(), ComponentType.Exclude<Deleted>());
            AddBinding(new TriggerBinding<bool>(group, "setShare", v => Change((ref CityArea c) => c.m_Share = v)));
            AddBinding(new TriggerBinding<bool>(group, "setReceive", v => Change((ref CityArea c) => c.m_Receive = v)));
            AddBinding(new TriggerBinding<bool>(group, "setShareHospitals", v => Change((ref CityArea c) => c.m_ShareHospitals = v)));
            AddBinding(new TriggerBinding<int>(group, "setReserve", v => Change((ref CityArea c) => c.m_Reserve = math.clamp(v, 0, MaxReserve))));
            AddBinding(new TriggerBinding<int>(group, "setColor", SetColor));
            AddBinding(new TriggerBinding<int, int>(group, "togglePartner", (index, version) => TogglePartner(new Entity { Index = index, Version = version })));
        }

        private bool IsCity(Entity e) => EntityManager.Exists(e) && EntityManager.HasComponent<CityArea>(e) && !EntityManager.HasComponent<Deleted>(e) && !EntityManager.HasComponent<Temp>(e);

        private delegate void Edit(ref CityArea c);
        private void Change(Edit edit)
        {
            if (!IsCity(selectedEntity)) return;
            var c = EntityManager.GetComponentData<CityArea>(selectedEntity);
            edit(ref c);
            EntityManager.SetComponentData(selectedEntity, c);
            RequestUpdate();
        }

        private void SetColor(int rgb)
        {
            if (!IsCity(selectedEntity)) return;
            rgb &= 0xffffff;
            var others = new List<(int, int)>();
            foreach (var other in Cities.List(EntityManager))
                if (other != selectedEntity && IsCity(other)) others.Add((CityColors.Slot(EntityManager, m_PrefabSystem, other), CityColors.Of(EntityManager, m_PrefabSystem, other)));
            int slot = CityColors.Pick(others, rgb);
            if (slot < 0 || slot >= ServiceAreaPrefabSystem.CityPrefabs.Count || !m_PrefabSystem.TryGetEntity(ServiceAreaPrefabSystem.CityPrefabs[slot], out var prefab)) return;
            Change((ref CityArea c) => c.m_Color = rgb | CityColors.Chosen);
            EntityManager.SetComponentData(selectedEntity, new PrefabRef(prefab));
            CityColors.Paint(EntityManager, m_PrefabSystem, selectedEntity);
            EntityManager.AddComponent<BatchesUpdated>(selectedEntity);
        }

        private void TogglePartner(Entity other)
        {
            if (!IsCity(selectedEntity) || !IsCity(other) || other == selectedEntity) return;
            var partners = EntityManager.HasBuffer<CityPartner>(selectedEntity) ? EntityManager.GetBuffer<CityPartner>(selectedEntity) : EntityManager.AddBuffer<CityPartner>(selectedEntity);
            bool had = false;
            for (int i = partners.Length - 1; i >= 0; i--)
            {
                if (partners[i].m_City == other) { had = true; partners.RemoveAt(i); }
                else if (!IsCity(partners[i].m_City)) partners.RemoveAt(i); // deleted city
            }
            if (!had) partners.Add(new CityPartner { m_City = other });
            RequestUpdate();
        }

        protected override void Reset() => m_Data = "";

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            var em = EntityManager;
            var city = selectedEntity;
            visible = IsCity(city);
            if (!visible) return;
            int stations = 0, free = 0, total = 0, hospitals = 0, beds = 0, bedsFree = 0, calls = 0;
            using (var all = m_Hospitals.ToEntityArray(Allocator.Temp))
                foreach (var h in all)
                {
                    if (HospitalSelectionSystem.IsOutside(em, h) || Cities.Of(em, h) != city) continue;
                    int own = 0;
                    if (em.TryGetBuffer(h, true, out DynamicBuffer<OwnedVehicle> owned))
                        foreach (var v in owned)
                            if (em.TryGetComponent(v.m_Vehicle, out Ambulance a) && !em.HasComponent<Game.Vehicles.Helicopter>(v.m_Vehicle) && !NefDispatchSystem.IsNef(em, v.m_Vehicle)
                                && !(em.HasComponent<ParkedCar>(v.m_Vehicle) && (a.m_State & AmbulanceFlags.Disabled) != 0)) own++;
                    if (own > 0) { stations++; total += own; free += Cities.Free(em, h); }
                    int limit = em.HasBuffer<Patient>(h) ? WardSystem.BedLimit(em, h) : 0;
                    if (limit <= 0) continue;
                    hospitals++; beds += limit;
                    bedsFree += math.max(0, limit - em.GetBuffer<Patient>(h, true).Length);
                }
            using (var requests = m_Requests.ToEntityArray(Allocator.Temp))
                foreach (var r in requests)
                {
                    var hr = em.GetComponentData<HealthcareRequest>(r);
                    if (hr.m_Type != HealthcareRequestType.Ambulance || (em.GetComponentData<ServiceRequest>(r).m_Flags & ServiceRequestFlags.Reversed) != 0) continue;
                    var at = em.TryGetComponent(hr.m_Citizen, out CurrentBuilding b) ? b.m_CurrentBuilding : em.TryGetComponent(hr.m_Citizen, out CurrentTransport t) ? t.m_CurrentTransport : Entity.Null;
                    if (at != Entity.Null && Cities.Of(em, at) == city) calls++;
                }
            var c = em.GetComponentData<CityArea>(city);
            var chosen = new HashSet<Entity>();
            if (em.TryGetBuffer(city, true, out DynamicBuffer<CityPartner> partners)) foreach (var p in partners) chosen.Add(p.m_City);
            m_Data = Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                stations, free, total, hospitals, beds, bedsFree, calls,
                id = city.Index, shareHospitals = c.m_ShareHospitals, share = c.m_Share, receive = c.m_Receive, reserve = c.m_Reserve, maxReserve = MaxReserve,
                color = CityColors.Of(em, m_PrefabSystem, city),
                others = Cities.List(em).Where(e => e != city && IsCity(e)).Select(e => new
                {
                    index = e.Index, version = e.Version, name = m_NameSystem.GetRenderedLabelName(e), on = chosen.Contains(e), receives = em.GetComponentData<CityArea>(e).m_Receive,
                }),
            });
        }

        protected override void OnProcess() { }

        public override void OnWriteProperties(IJsonWriter w) { w.PropertyName("data"); w.Write(m_Data); }
    }
}
