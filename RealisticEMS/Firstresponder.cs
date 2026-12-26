using Colossal.Entities;
using Game;
using Game.Prefabs;
using System;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace RealisticEMS
{
    /// <summary>District policy "Firstresponder App": at a call, adults (CS2's stand-in for 17-65) who live in a district with
    /// the policy and are at home within 300 m straight line may come and do CPR (OnSceneCareSystem).</summary>
    public partial class FirstresponderSystem : GameSystemBase
    {
        public const string Name = "RealisticEMS_FirstresponderApp";
        public const float Radius = 300f;
        public const float ArrivalMinutes = 4f;
        private const float AnswerChance = 0.01f; // ponytail: per adult at home; tune if volunteers are too rare or too common

        private PrefabSystem m_PrefabSystem;
        private Game.Objects.SearchSystem m_Search;
        private PolicyTogglePrefab m_Prefab;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_PrefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            m_Search = World.GetOrCreateSystemManaged<Game.Objects.SearchSystem>();
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (m_Prefab != null) return;
            var prefab = ScriptableObject.CreateInstance<PolicyTogglePrefab>();
            prefab.name = Name;
            prefab.m_Category = PolicyCategory.Services;
            prefab.AddComponent<DistrictOptions>().m_Options = new Game.Areas.DistrictOption[0]; // makes it a district policy
            prefab.AddComponent<UIObject>().m_Icon = "Media/Game/Icons/Healthcare.svg";
            bool added = m_PrefabSystem.AddPrefab(prefab);
            m_Prefab = prefab;
            Log.Info($"AddPrefab({Name}) = {added}");
        }

        /// <summary>The volunteer answering the call at this building; Null if nobody does or the call is not at a building.</summary>
        public Entity Alert(Entity patient, Entity building, uint frame)
        {
            if (!EntityManager.TryGetComponent<Game.Objects.Transform>(building, out var t)) return Entity.Null;
            using var found = new NativeList<Entity>(Allocator.Temp);
            Candidates(patient, t.m_Position.xz, found);
            int n = found.Length;
            var rnd = new Unity.Mathematics.Random((uint)(patient.Index * 6271) ^ frame | 1u);
            rnd.NextFloat();
            bool answers = rnd.NextFloat() < Chance(n);
            if (n > 0) Log.Debug($"firstresponder app patient={patient.Index} candidates={n} answered={answers}");
            return answers ? found[rnd.NextInt(n)] : Entity.Null;
        }

        private static float Chance(int candidates) => 1f - math.pow(1f - AnswerChance, candidates);

        private void Candidates(Entity patient, float2 pos, NativeList<Entity> adults)
        {
            var em = EntityManager;
            if (m_Prefab == null) return;
            var policy = m_PrefabSystem.GetEntity(m_Prefab);
            using var found = new NativeList<Entity>(Allocator.Temp);
            var it = new Near { Box = new Colossal.Mathematics.Bounds2(pos - Radius, pos + Radius), Found = found };
            var tree = m_Search.GetStaticSearchTree(readOnly: true, out var deps);
            deps.Complete();
            tree.Iterate(ref it);

            foreach (var b in found)
            {
                if (!em.HasComponent<Game.Buildings.Building>(b) || !em.HasBuffer<Game.Buildings.Renter>(b)
                    || math.distance(em.GetComponentData<Game.Objects.Transform>(b).m_Position.xz, pos) > Radius || !Active(b, policy)) continue;
                foreach (var renter in em.GetBuffer<Game.Buildings.Renter>(b, true))
                {
                    if (!em.HasBuffer<Game.Citizens.HouseholdCitizen>(renter.m_Renter)) continue;
                    foreach (var member in em.GetBuffer<Game.Citizens.HouseholdCitizen>(renter.m_Renter, true))
                    {
                        var c = member.m_Citizen;
                        if (c != patient && !em.HasComponent<Game.Citizens.HealthProblem>(c)
                            && em.TryGetComponent<Game.Citizens.Citizen>(c, out var citizen) && citizen.GetAge() == Game.Citizens.CitizenAge.Adult
                            && em.TryGetComponent<Game.Citizens.CurrentBuilding>(c, out var at) && at.m_CurrentBuilding == b) adults.Add(c);
                    }
                }
            }
        }

        private bool Active(Entity building, Entity policy)
        {
            if (!EntityManager.TryGetComponent<Game.Areas.CurrentDistrict>(building, out var d) || !EntityManager.HasBuffer<Game.Policies.Policy>(d.m_District)) return false;
            foreach (var p in EntityManager.GetBuffer<Game.Policies.Policy>(d.m_District, true))
                if (p.m_Policy == policy) return (p.m_Flags & Game.Policies.PolicyFlags.Active) != 0;
            return false;
        }

        private struct Near : Colossal.Collections.INativeQuadTreeIterator<Entity, Game.Common.QuadTreeBoundsXZ>
        {
            public Colossal.Mathematics.Bounds2 Box; public NativeList<Entity> Found;
            public bool Intersect(Game.Common.QuadTreeBoundsXZ b) => Colossal.Mathematics.MathUtils.Intersect(b.m_Bounds.xz, Box);
            public void Iterate(Game.Common.QuadTreeBoundsXZ b, Entity e) { if (Intersect(b)) Found.Add(e); }
        }

        public static void SelfCheck()
        {
            if (Chance(0) != 0f || Math.Abs(Chance(20) - 0.182f) > 0.001f || Math.Abs(Chance(100) - 0.634f) > 0.001f)
                Log.Error("self-check failed: firstresponder chance");
        }
    }
}
