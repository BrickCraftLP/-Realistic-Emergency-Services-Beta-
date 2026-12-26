using Game;
using Game.Prefabs;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace RealisticEMS
{
    /// <summary>
    /// Balanced patient capacity for every hospital prefab (buildings and extensions), times Setting.HospitalBedPercent,
    /// so hospitals fill up during a rush. Buildings read HospitalData from their prefab, so this applies live.
    /// Over-full hospitals keep their patients and stop admitting (HospitalAISystem clears HasRoomForPatients).
    /// Depots (0 beds) are untouched.
    /// </summary>
    public partial class BedCapacitySystem : GameSystemBase
    {
        private EntityQuery m_Query;
        public static readonly Dictionary<Entity, int> Original = new Dictionary<Entity, int>(); // unscaled capacity per prefab
        private Dictionary<Entity, int> m_Original => Original;
        private int m_Applied = -1;

        public override int GetUpdateInterval(SystemUpdatePhase phase) => 64;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Query = GetEntityQuery(ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadWrite<HospitalData>());
            RequireForUpdate(m_Query);
        }

        /// <summary>Beds of a building at 100%: big ones shrink more than small ones (vanilla 500 -> 60, 100 -> 20).</summary>
        public static int Balanced(int vanilla) => vanilla <= 0 ? 0 : math.max(1, (int)math.round(0.8636f * math.pow(vanilla, 0.6826f)));

        /// <summary>The game's own capacity of a prefab: to compare hospital sizes, which the balanced beds level out.</summary>
        public static int Vanilla(EntityManager em, Entity prefab) =>
            Original.TryGetValue(prefab, out int o) ? o : em.HasComponent<HospitalData>(prefab) ? em.GetComponentData<HospitalData>(prefab).m_PatientCapacity : 0;

        public static void SelfCheck()
        {
            if (Balanced(500) != 60 || Balanced(100) != 20 || Balanced(0) != 0 || Balanced(1) != 1) throw new System.Exception($"bed balance: {Balanced(500)} / {Balanced(100)}");
            if (HospitalSelectionSystem.RoadLimit(4) != 2 || HospitalSelectionSystem.RoadLimit(12) != 6 || HospitalSelectionSystem.RoadLimit(1) != 2) throw new System.Exception("ambulance road limit");
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            int percent = Mod.Setting.HospitalBedPercent;
            using var prefabs = m_Query.ToEntityArray(Allocator.Temp);
            bool newPrefabs = false;
            foreach (var p in prefabs) if (!m_Original.ContainsKey(p)) { newPrefabs = true; break; }
            if (percent == m_Applied && !newPrefabs) return;

            foreach (var p in prefabs)
            {
                var data = EntityManager.GetComponentData<HospitalData>(p);
                if (!m_Original.TryGetValue(p, out int original)) m_Original[p] = original = data.m_PatientCapacity;
                if (original <= 0) continue;
                data.m_PatientCapacity = math.max(1, (int)math.round(Balanced(original) * percent / 100f));
                EntityManager.SetComponentData(p, data);
            }
            if (percent != m_Applied) Log.Info($"bed capacity set percent={percent} hospital_types={m_Original.Count}");
            m_Applied = percent;
        }
    }
}
