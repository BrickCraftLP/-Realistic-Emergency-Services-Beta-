using Colossal.Entities;
using Game;
using Game.Common;
using Game.Prefabs;
using Game.Rendering;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace RealisticEMS
{
    /// <summary>Route style "slow": route cars not on a call drive at most SlowSpeed. Runs after the car navigation set its speed.</summary>
    public partial class PatrolSlowSystem : GameSystemBase
    {
        private const float SlowSpeed = 7f; // m/s, about 25 km/h
        private EntityQuery m_Cars;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Cars = GetEntityQuery(ComponentType.ReadOnly<PatrolCar>(), ComponentType.ReadWrite<CarNavigation>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<ParkedCar>());
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (m_Cars.IsEmpty || !Mod.Setting.PatrolRoutes) return;
            var em = EntityManager;
            using var cars = m_Cars.ToEntityArray(Allocator.Temp);
            foreach (var car in cars)
            {
                if (!PatrolRoutes.RouteOf(em, car, out var route, out var pc) || route.m_Style != PatrolRoutes.SlowStyle || (pc.m_Flags & PatrolCar.Away) != 0) continue;
                var nav = em.GetComponentData<CarNavigation>(car);
                if (nav.m_MaxSpeed <= SlowSpeed) continue;
                nav.m_MaxSpeed = SlowSpeed;
                em.SetComponentData(car, nav);
            }
        }
    }

    /// <summary>
    /// Route style "steady blue lights": every emergency light of a route car not on a call is on, not flashing and without siren.
    /// Vanilla only flashes them (CarFlags.Emergency / Warning), so the light values are written directly, after
    /// ObjectInterpolateSystem animated them and before they are uploaded. Off again: vanilla fades them out by itself.
    /// </summary>
    public partial class PatrolLightsSystem : GameSystemBase
    {
        private EntityQuery m_Cars;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Cars = GetEntityQuery(ComponentType.ReadOnly<PatrolCar>(), ComponentType.ReadWrite<Emissive>(), ComponentType.ReadWrite<LightState>(), ComponentType.Exclude<Deleted>());
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (m_Cars.IsEmpty || !Mod.Setting.PatrolRoutes) return;
            var em = EntityManager;
            using var cars = m_Cars.ToEntityArray(Allocator.Temp);
            foreach (var car in cars)
            {
                if (!PatrolRoutes.RouteOf(em, car, out var route, out var pc) || route.m_Style != PatrolRoutes.LightsStyle || (pc.m_Flags & PatrolCar.Away) != 0) continue;
                if (!em.TryGetComponent(car, out PrefabRef prefab) || !em.TryGetBuffer(prefab.m_Prefab, true, out DynamicBuffer<SubMesh> meshes)) continue;
                var emissives = em.GetBuffer<Emissive>(car);
                var lights = em.GetBuffer<LightState>(car);
                for (int m = 0; m < math.min(emissives.Length, meshes.Length); m++)
                {
                    var emissive = emissives[m];
                    if (emissive.m_BufferAllocation.Empty || !em.TryGetBuffer(meshes[m].m_SubMesh, true, out DynamicBuffer<ProceduralLight> procedural)) continue;
                    for (int i = 0; i < procedural.Length && emissive.m_LightOffset + i < lights.Length; i++)
                    {
                        if (!Blue(procedural[i].m_Purpose)) continue;
                        var light = lights[emissive.m_LightOffset + i];
                        light.m_Intensity = 1f;
                        lights[emissive.m_LightOffset + i] = light;
                        emissive.m_Updated = true;
                    }
                    emissives[m] = emissive;
                }
            }
        }

        /// <summary>The purposes vanilla flashes on an emergency vehicle.</summary>
        private static bool Blue(EmissiveProperties.Purpose p) =>
            p >= EmissiveProperties.Purpose.Emergency1 && p <= EmissiveProperties.Purpose.Emergency6
            || p >= EmissiveProperties.Purpose.Emergency7 && p <= EmissiveProperties.Purpose.Emergency10
            || p == EmissiveProperties.Purpose.RearAlarmLights || p == EmissiveProperties.Purpose.FrontAlarmLightsLeft
            || p == EmissiveProperties.Purpose.FrontAlarmLightsRight || p == EmissiveProperties.Purpose.Warning1 || p == EmissiveProperties.Purpose.Warning2;
    }
}
