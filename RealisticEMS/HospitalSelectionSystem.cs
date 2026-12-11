using Game;
using Game.Buildings;
using Game.Citizens;
using Game.Prefabs;
using Unity.Mathematics;
using Game.Common;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Hospital = Game.Buildings.Hospital;

namespace RealisticEMS
{
    /// <summary>
    /// Vanilla picks the transport target by pathfinding (HealthcarePathfindSetup.SetupHospitalsJob): cheapest
    /// travel cost among hospitals whose CanCure* flag matches the patient. Full hospitals only get a +120 penalty.
    /// We hide hospitals that fail <see cref="CanAcceptPatients"/> by clearing their CanCure* flags after
    /// HospitalAISystem recomputes them, so pathfinding never targets them. No Burst job is patched.
    /// </summary>
    public partial class HospitalSelectionSystem : GameSystemBase
    {
        private const HospitalFlags CureFlags = HospitalFlags.CanCureDisease | HospitalFlags.CanCureInjury;
        private EntityQuery m_Query;
        private bool m_LastAnyRoom = true;
        private int m_SuspendFrames;
        private readonly System.Collections.Generic.Dictionary<Entity, HospitalFlags> m_Cleared = new System.Collections.Generic.Dictionary<Entity, HospitalFlags>();

        /// <summary>
        /// A hospital pathfind failed (no hospital both free and able to treat this patient). Restore the hidden
        /// hospitals and stop filtering for a while so the retried search falls back to vanilla ranking.
        /// </summary>
        // ponytail: global suspension, so other ambulances searching in this window may also pick a full hospital.
        public void Suspend(int frames)
        {
            m_SuspendFrames = frames;
            Reveal();
        }

        /// <summary>Gives the hidden hospitals their CanCure* flags back (until the next <see cref="Hide"/>).</summary>
        public void Reveal()
        {
            foreach (var kv in m_Cleared)
            {
                if (!EntityManager.Exists(kv.Key) || !EntityManager.HasComponent<Hospital>(kv.Key)) continue;
                var h = EntityManager.GetComponentData<Hospital>(kv.Key);
                h.m_Flags |= kv.Value;
                EntityManager.SetComponentData(kv.Key, h);
            }
            m_Cleared.Clear();
        }

        /// <summary>Map-edge outside connection (vanilla gives these a Hospital component too).</summary>
        public static bool IsOutside(EntityManager em, Entity e) => em.HasComponent<Game.Objects.OutsideConnection>(e);

        /// <summary>Single rule for "may this building receive a patient". Depots (0 beds) never get HasRoomForPatients.</summary>
        public static bool CanAcceptPatients(in Hospital hospital) => (hospital.m_Flags & HospitalFlags.HasRoomForPatients) != 0;

        /// <summary>
        /// Last-resort target when the vanilla hospital pathfind finds nothing (e.g. patient health outside every
        /// hospital's range): nearest building with beds that treats this kind of problem, free beds preferred.
        /// Ignores health range on purpose; HospitalAISystem only evicts on disease/injury mismatch.
        /// </summary>
        // ponytail: straight-line distance, O(hospitals). Fine for city-scale counts.
        public static Entity FindNearestHospital(EntityManager em, Entity patient, float3 from)
        {
            var flags = em.HasComponent<HealthProblem>(patient) ? em.GetComponentData<HealthProblem>(patient).m_Flags : HealthProblemFlags.Sick;
            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<Hospital>(), ComponentType.ReadOnly<Patient>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.ReadOnly<Game.Objects.Transform>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            using var hospitals = query.ToEntityArray(Allocator.Temp);
            Entity best = Entity.Null;
            float bestScore = float.MaxValue;
            foreach (var h in hospitals)
            {
                var prefab = em.GetComponentData<PrefabRef>(h).m_Prefab;
                if (!em.HasComponent<HospitalData>(prefab)) continue;
                var data = em.GetComponentData<HospitalData>(prefab);
                if (data.m_PatientCapacity <= 0) continue;
                if (!Mod.Setting.OutsideHospitals && IsOutside(em, h)) continue;
                if ((flags & HealthProblemFlags.Sick) != 0 && !data.m_TreatDiseases) continue;
                if ((flags & HealthProblemFlags.Injured) != 0 && !data.m_TreatInjuries) continue;
                float score = math.distance(from, em.GetComponentData<Game.Objects.Transform>(h).m_Position);
                if (!CanAcceptPatients(em.GetComponentData<Hospital>(h))) score += 100000f; // full: only if nothing else
                if (score < bestScore) { bestScore = score; best = h; }
            }
            return best;
        }

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Query = GetEntityQuery(ComponentType.ReadWrite<Hospital>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            RequireForUpdate(m_Query);
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            HideHelicopters();
            if (m_SuspendFrames-- > 0) return;
            Hide();
        }

        /// <summary>
        /// Vanilla must not send medical helicopters to ordinary calls: the hospital
        /// pathfind only uses a hospital as a helicopter source while it has HasAvailableMedicalHelicopters, which
        /// HospitalAISystem sets every 256 frames; cleared right after. HelicopterSystem picks its bases from
        /// HospitalData, not this flag, so it still launches doctor missions, patient flights and transfers.
        /// </summary>
        private void HideHelicopters()
        {
            // Always, also with the rescue helicopter off: medical helicopters never answer ordinary calls.
            var hospitals = m_Query.ToComponentDataArray<Hospital>(Allocator.Temp);
            bool changed = false;
            for (int i = 0; i < hospitals.Length; i++)
            {
                var h = hospitals[i];
                if ((h.m_Flags & HospitalFlags.HasAvailableMedicalHelicopters) == 0) continue;
                h.m_Flags &= ~HospitalFlags.HasAvailableMedicalHelicopters;
                hospitals[i] = h;
                changed = true;
            }
            if (changed) m_Query.CopyFromComponentDataArray(hospitals);
            hospitals.Dispose();
        }

        /// <summary>Clears CanCure* on full hospitals so the hospital pathfind skips them.</summary>
        public void Hide()
        {
            if (m_SuspendFrames > 0) return;
            bool outsideOff = !Mod.Setting.OutsideHospitals;
            if (!Mod.Setting.RejectFullHospitals && !outsideOff) return;
            // ponytail: HasRoomForPatients is refreshed by HospitalAISystem every 256 frames, so a hospital that fills
            // between ticks still accepts until then. Count Patient buffers against combined HospitalData if that matters.
            var hospitals = m_Query.ToComponentDataArray<Hospital>(Allocator.Temp);
            using var entities = m_Query.ToEntityArray(Allocator.Temp);
            // If no hospital has a free bed, rejecting all would make the hospital pathfind fail, and vanilla then
            // brings the patient to the ambulance's own building (= the depot). Fall back to vanilla ranking instead.
            // Outside hospitals do not count while switched off; if only they exist, nothing is hidden.
            bool anyRoom = false, anyLocal = !outsideOff;
            for (int i = 0; i < hospitals.Length; i++)
            {
                if (outsideOff && IsOutside(EntityManager, entities[i])) continue;
                anyLocal = true;
                anyRoom |= CanAcceptPatients(hospitals[i]);
            }
            if (anyRoom != m_LastAnyRoom) { Log.Debug(anyRoom ? "Free beds available: rejecting full hospitals" : "All hospitals full: vanilla ranking"); m_LastAnyRoom = anyRoom; }
            if (!anyLocal) return;
            bool hideFull = Mod.Setting.RejectFullHospitals && anyRoom;
            bool changed = false;
            for (int i = 0; i < hospitals.Length; i++)
            {
                var h = hospitals[i];
                bool hide = hideFull && !CanAcceptPatients(h) || outsideOff && IsOutside(EntityManager, entities[i]);
                if (!hide || (h.m_Flags & CureFlags) == 0) continue;
                m_Cleared[entities[i]] = h.m_Flags & CureFlags;
                h.m_Flags &= ~CureFlags;
                hospitals[i] = h;
                changed = true;
            }
            if (changed) m_Query.CopyFromComponentDataArray(hospitals);
        }
    }

    /// <summary>
    /// HealthProblemSystem reads the same CanCure* flags for patients already lying in a hospital: hidden, it thinks
    /// the hospital cannot treat them and calls an ambulance to take them away, cancelled again once the flags are back
    /// (seen in logs: ambulances sent to patients inside a full hospital, losing the call within seconds, over and over).
    /// So the real flags are shown to HealthProblemSystem only: revealed right before it, hidden again right after.
    /// </summary>
    public partial class HospitalRevealSystem : GameSystemBase
    {
        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick() => World.GetExistingSystemManaged<HospitalSelectionSystem>().Reveal();
    }

    public partial class HospitalRehideSystem : GameSystemBase
    {
        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick() => World.GetExistingSystemManaged<HospitalSelectionSystem>().Hide();
    }

    /// <summary>
    /// Vanilla SetupHospitalsJob adds (255 - TreatmentBonus) * 200 / (20 + health) to each hospital's path cost, so a
    /// badly hurt patient (health ~10) is driven minutes past a fitting clinic to one with a better bonus. Setting every
    /// bonus to 255 for the pathfind setup only leaves drive time (+10 for a foreign hospital, +120 when full) as the
    /// ranking, except small facilities keep a small deficit so critical patients still prefer big hospitals; the health-range and CanCure* filters still pick only fitting hospitals.
    /// Runs in MainLoop right before PathfindSetupSystem; <see cref="HospitalBonusRestoreSystem"/> puts the real values
    /// back in PreSimulation (before HospitalAISystem/DeathCheckSystem read them) and before saving.
    /// </summary>
    public partial class HospitalBonusEqualizeSystem : GameSystemBase
    {
        internal static readonly System.Collections.Generic.Dictionary<Entity, byte> Real = new System.Collections.Generic.Dictionary<Entity, byte>();
        private EntityQuery m_Query;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Query = GetEntityQuery(ComponentType.ReadWrite<Hospital>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            RequireForUpdate(m_Query);
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            var hospitals = m_Query.ToComponentDataArray<Hospital>(Allocator.Temp);
            using var entities = m_Query.ToEntityArray(Allocator.Temp);
            // Capacity per hospital; "big" = at least half the largest. Small ones keep a deficit of SmallDeficit,
            // which vanilla turns into SmallDeficit*200/(20+health): ~13 for a stable patient (health 90), ~80 for a
            // critical one (health 10). So short rides win normally, critical patients detour to a big hospital.
            // ponytail: capacity threshold heuristic; use prefab type (clinic vs hospital) if that misjudges mods.
            var caps = new NativeArray<int>(hospitals.Length, Allocator.Temp);
            int maxCap = 0;
            for (int i = 0; i < hospitals.Length; i++)
            {
                if (HospitalSelectionSystem.IsOutside(EntityManager, entities[i]) || !EntityManager.HasComponent<PrefabRef>(entities[i])) continue;
                var prefab = EntityManager.GetComponentData<PrefabRef>(entities[i]).m_Prefab;
                if (!EntityManager.HasComponent<HospitalData>(prefab)) continue;
                caps[i] = EntityManager.GetComponentData<HospitalData>(prefab).m_PatientCapacity;
                maxCap = math.max(maxCap, caps[i]);
            }
            bool changed = false;
            for (int i = 0; i < hospitals.Length; i++)
            {
                var h = hospitals[i];
                if (Real.ContainsKey(entities[i])) continue; // already equalized (e.g. paused)
                byte target = caps[i] > 0 && caps[i] * 2 < maxCap ? (byte)(255 - SmallDeficit) : (byte)255;
                if (h.m_TreatmentBonus == target) continue;
                Real[entities[i]] = h.m_TreatmentBonus;
                h.m_TreatmentBonus = target;
                hospitals[i] = h;
                changed = true;
            }
            if (changed) m_Query.CopyFromComponentDataArray(hospitals);
            hospitals.Dispose();
            caps.Dispose();
        }

        private const int SmallDeficit = 12;

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            Real.Clear(); // bonuses of the old city
        }

        /// <summary>Writes the real bonuses back. EntityManager writes complete the pathfind setup jobs still reading them.</summary>
        internal static void Restore(EntityManager em)
        {
            foreach (var kv in Real)
            {
                if (!em.Exists(kv.Key) || !em.HasComponent<Hospital>(kv.Key)) continue;
                var h = em.GetComponentData<Hospital>(kv.Key);
                h.m_TreatmentBonus = kv.Value;
                em.SetComponentData(kv.Key, h);
            }
            Real.Clear();
        }
    }

    public partial class HospitalBonusRestoreSystem : GameSystemBase
    {
        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick() => HospitalBonusEqualizeSystem.Restore(EntityManager);
    }
}
