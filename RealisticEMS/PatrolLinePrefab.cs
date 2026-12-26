using Game;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace RealisticEMS
{
    /// <summary>Upgrade-menu item "Patrol Route" of every police station; selecting it opens PatrolRouteToolSystem for that station.
    /// Its own type, so no vanilla tool claims it (ToolSystem.ActivatePrefabTool asks every tool's TrySetPrefab).</summary>
    public class PatrolLinePrefab : PrefabBase { }

    /// <summary>Adds the PatrolLinePrefab to the upgrade list (BuildingUpgradeElement) of every police station prefab, like a
    /// transit line of a depot. No toolbar group, so it is not in the police services menu.</summary>
    public partial class PatrolLinePrefabSystem : GameSystemBase
    {
        public const string Name = "RealisticEMS_PatrolRoute";
        private PrefabSystem m_PrefabSystem;
        private EntityQuery m_Query;
        private bool m_Done;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_PrefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            m_Query = GetEntityQuery(ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<PoliceStationData>());
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (m_Done || m_Query.IsEmpty) return;
            m_Done = true;
            var prefab = ScriptableObject.CreateInstance<PatrolLinePrefab>();
            prefab.name = Name;
            var item = prefab.AddComponent<UIObject>();
            item.m_Priority = 1000; // after the vanilla upgrades
            item.m_Icon = ModIcons.Url("PoliceLine.svg") ?? "Media/Game/Icons/Police.svg";
            bool added = m_PrefabSystem.AddPrefab(prefab);
            PatrolRouteToolSystem.Prefab = prefab;
            var upgrade = m_PrefabSystem.GetEntity(prefab);
            int stations = 0;
            using var entities = m_Query.ToEntityArray(Allocator.Temp);
            foreach (var e in entities)
            {
                if (!m_PrefabSystem.TryGetPrefab(e, out PrefabBase p) || !(p is BuildingPrefab) || p.Has<ServiceUpgrade>()) continue;
                if (!EntityManager.HasBuffer<BuildingUpgradeElement>(e)) EntityManager.AddBuffer<BuildingUpgradeElement>(e);
                EntityManager.GetBuffer<BuildingUpgradeElement>(e).Add(new BuildingUpgradeElement(upgrade));
                stations++;
            }
            Log.Info($"AddPrefab({Name}) = {added}, upgrade of {stations} police stations, icon={item.m_Icon}");
        }
    }
}
