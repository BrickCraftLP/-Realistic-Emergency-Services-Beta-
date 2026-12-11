using Colossal.Mathematics;
using Game;
using Game.Common;
using Game.Creatures;
using Game.Net;
using Game.Pathfind;
using Game.Simulation;
using Game.Tools;
using Game.Vehicles;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using CarLaneFlags = Game.Vehicles.CarLaneFlags;
using Transform = Game.Objects.Transform;

namespace RealisticEMS
{
    /// <summary>
    /// Pedestrians give way to a vehicle with lights: crossings (with or without signal, pedestrian streets too) that
    /// overlap its next lanes are held (PedestrianHoldSystem). Anyone already in its path walks on, and the vehicle
    /// creeps through instead of stopping (PushBlockers: vanilla CheckPedestrian then keeps at least 3 m/s).
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        /// <summary>Crossing pedestrian lane -> the car lane of the vehicle it crosses. Rebuilt every frame.</summary>
        public static readonly Dictionary<Entity, Entity> HeldCrossings = new Dictionary<Entity, Entity>();

        // ponytail: current lane + 4 navigation lanes (~one junction ahead); more if pedestrians still step out late.
        private const int CrossingLookahead = 4;

        private void YieldPedestrians(Entity e, ref CarCurrentLane lane, Blocker blocker)
        {
            var em = EntityManager;
            if (blocker.m_Blocker != Entity.Null && em.HasComponent<Creature>(blocker.m_Blocker)) lane.m_LaneFlags |= CarLaneFlags.PushBlockers;
            AddCrossings(lane.m_Lane);
            if (!em.HasBuffer<CarNavigationLane>(e)) return;
            var nav = em.GetBuffer<CarNavigationLane>(e, true);
            for (int k = 0; k < nav.Length && k < CrossingLookahead; k++) AddCrossings(nav[k].m_Lane);
        }

        private void AddCrossings(Entity carLane)
        {
            var em = EntityManager;
            if (carLane == Entity.Null || !em.HasBuffer<LaneOverlap>(carLane) || !em.HasComponent<Curve>(carLane)) return;
            foreach (var o in em.GetBuffer<LaneOverlap>(carLane, true))
                if (em.HasComponent<PedestrianLane>(o.m_Other)) HeldCrossings[o.m_Other] = carLane;
        }
    }

    /// <summary>
    /// Runs after vanilla HumanNavigationSystem: pedestrians on, or about to step onto, a crossing in
    /// EmergencyLaneSystem.HeldCrossings stand still unless they are already in the vehicle's path.
    /// </summary>
    public partial class PedestrianHoldSystem : GameSystemBase
    {
        private const float InPath = 3.5f; // metres from the car lane centre: walks on to clear the way
        private const float Near = 4f;     // metres from the crossing: about to step onto it

        private EntityQuery m_Humans;
        private SimulationSystem m_Simulation;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Simulation = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_Humans = GetEntityQuery(ComponentType.ReadOnly<Human>(), ComponentType.ReadOnly<HumanCurrentLane>(), ComponentType.ReadWrite<HumanNavigation>(),
                ComponentType.ReadOnly<Transform>(), ComponentType.ReadOnly<UpdateFrame>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();

        // Only the 1/16 of all humans vanilla navigates and moves in this step: a speed written to any other is
        // recomputed by HumanNavigationSystem before HumanMoveSystem reads it.
        private void Tick()
        {
            var held = EmergencyLaneSystem.HeldCrossings;
            if (held.Count == 0) return;
            var em = EntityManager;
            m_Humans.ResetFilter();
            m_Humans.SetSharedComponentFilter(new UpdateFrame(m_Simulation.frameIndex % 16));
            using var humans = m_Humans.ToEntityArray(Allocator.Temp);
            using var lanes = m_Humans.ToComponentDataArray<HumanCurrentLane>(Allocator.Temp);
            using var transforms = m_Humans.ToComponentDataArray<Transform>(Allocator.Temp);
            for (int i = 0; i < humans.Length; i++)
            {
                var h = humans[i];
                var crossing = lanes[i].m_Lane;
                if (!held.TryGetValue(crossing, out var carLane))
                {
                    crossing = NextLane(h);
                    if (!held.TryGetValue(crossing, out carLane) || !em.HasComponent<Curve>(crossing)) continue;
                    if (MathUtils.Distance(em.GetComponentData<Curve>(crossing).m_Bezier.xz, transforms[i].m_Position.xz, out _) > Near) continue;
                }
                if (!em.HasComponent<Curve>(carLane)) continue;
                if (MathUtils.Distance(em.GetComponentData<Curve>(carLane).m_Bezier.xz, transforms[i].m_Position.xz, out _) < InPath) continue;
                var nav = em.GetComponentData<HumanNavigation>(h);
                if (nav.m_MaxSpeed == 0f) continue;
                nav.m_MaxSpeed = 0f;
                em.SetComponentData(h, nav);
            }
            held.Clear(); // EmergencyLaneSystem refills it next frame
        }

        private Entity NextLane(Entity h)
        {
            var em = EntityManager;
            if (!em.HasComponent<PathOwner>(h) || !em.HasBuffer<PathElement>(h)) return Entity.Null;
            int i = em.GetComponentData<PathOwner>(h).m_ElementIndex;
            var path = em.GetBuffer<PathElement>(h, true);
            return i < path.Length ? path[i].m_Target : Entity.Null;
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            EmergencyLaneSystem.HeldCrossings.Clear();
        }
    }
}
