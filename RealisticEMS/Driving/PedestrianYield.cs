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
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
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
        /// <summary>Crossing pedestrian lane -> the car lane of the vehicle it crosses, and the simulation frame it was last needed.</summary>
        public static readonly Dictionary<Entity, (Entity carLane, uint frame)> HeldCrossings = new Dictionary<Entity, (Entity, uint)>();
        internal const uint CrossingFrames = 8; // each vehicle refreshes its crossings on its turn (SetTurn)

        // ponytail: current lane + 4 navigation lanes (~one junction ahead); more if pedestrians still step out late.
        private const int CrossingLookahead = 4;

        private void YieldPedestrians(Entity e, ref CarCurrentLane lane, Blocker blocker)
        {
            var em = EntityManager;
            if (blocker.m_Blocker != Entity.Null && em.HasComponent<Creature>(blocker.m_Blocker)) lane.m_LaneFlags |= CarLaneFlags.PushBlockers;
            if (!m_Turn) return;
            // Standing behind a vehicle: nobody is in danger, and a boarding bus ahead waits for the passengers held here.
            if (blocker.m_Blocker != Entity.Null && !em.HasComponent<Creature>(blocker.m_Blocker) && Speed(e) < 0.5f && m_LkCar.HasComponent(Tractor(blocker.m_Blocker))) return;
            AddCrossings(lane.m_Lane);
            if (!m_LkNav.TryGetBuffer(e, out var nav)) return;
            for (int k = 0; k < nav.Length && k < CrossingLookahead; k++) AddCrossings(nav[k].m_Lane);
        }

        private void AddCrossings(Entity carLane)
        {
            if (carLane == Entity.Null || !m_LkOverlap.TryGetBuffer(carLane, out var overlaps) || !m_LkCurve.HasComponent(carLane)) return;
            for (int i = 0; i < overlaps.Length; i++)
                if (m_LkPedestrian.HasComponent(overlaps[i].m_Other)) HeldCrossings[overlaps[i].m_Other] = (carLane, m_Simulation.frameIndex);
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
            // Not in the query: registered here, so the job also waits for whoever writes them the first time it runs.
            GetComponentTypeHandle<PathOwner>(true); GetBufferTypeHandle<PathElement>(true);
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();

        private struct Crossing { public Bezier4x2 Car, Walk; public bool HasWalk; }

        /// <summary>
        /// A job behind vanilla's navigation job: on the main thread this waited for that job and then copied and visited
        /// thousands of pedestrians every step (11 ms per frame in a big city).
        /// </summary>
        [BurstCompile]
        private struct HoldJob : IJobChunk
        {
            [ReadOnly] public NativeParallelHashMap<Entity, Crossing> Held;
            [ReadOnly] public ComponentTypeHandle<HumanCurrentLane> Lanes;
            [ReadOnly] public ComponentTypeHandle<Transform> Transforms;
            [ReadOnly] public ComponentTypeHandle<PathOwner> Owners;
            [ReadOnly] public BufferTypeHandle<PathElement> Paths;
            public ComponentTypeHandle<HumanNavigation> Navigation;

            public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
            {
                var lanes = chunk.GetNativeArray(ref Lanes);
                var transforms = chunk.GetNativeArray(ref Transforms);
                var navigation = chunk.GetNativeArray(ref Navigation);
                var owners = chunk.GetNativeArray(ref Owners); // empty when the chunk has none
                var paths = chunk.GetBufferAccessor(ref Paths);
                for (int i = 0; i < lanes.Length; i++)
                {
                    float2 at = transforms[i].m_Position.xz;
                    if (!Held.TryGetValue(lanes[i].m_Lane, out var c))
                    {
                        if (owners.Length == 0 || paths.Length == 0) continue;
                        var path = paths[i];
                        int next = owners[i].m_ElementIndex;
                        if (next >= path.Length || !Held.TryGetValue(path[next].m_Target, out c) || !c.HasWalk) continue;
                        if (MathUtils.Distance(c.Walk, at, out _) > Near) continue;
                    }
                    if (MathUtils.Distance(c.Car, at, out _) < InPath) continue;
                    var nav = navigation[i];
                    if (nav.m_MaxSpeed == 0f) continue;
                    nav.m_MaxSpeed = 0f;
                    navigation[i] = nav;
                }
            }
        }

        private readonly List<Entity> m_Old = new List<Entity>();

        // Only the 1/16 of all humans vanilla navigates and moves in this step: a speed written to any other is
        // recomputed by HumanNavigationSystem before HumanMoveSystem reads it.
        private void Tick()
        {
            var held = EmergencyLaneSystem.HeldCrossings;
            if (held.Count == 0) return;
            var em = EntityManager;
            uint now = m_Simulation.frameIndex;
            var map = new NativeParallelHashMap<Entity, Crossing>(held.Count, Allocator.TempJob);
            m_Old.Clear();
            foreach (var kv in held)
            {
                if (now - kv.Value.frame > EmergencyLaneSystem.CrossingFrames) { m_Old.Add(kv.Key); continue; }
                if (!em.HasComponent<Curve>(kv.Value.carLane)) continue;
                var c = new Crossing { Car = em.GetComponentData<Curve>(kv.Value.carLane).m_Bezier.xz, HasWalk = em.HasComponent<Curve>(kv.Key) };
                if (c.HasWalk) c.Walk = em.GetComponentData<Curve>(kv.Key).m_Bezier.xz;
                map.TryAdd(kv.Key, c);
            }
            foreach (var k in m_Old) held.Remove(k);
            if (map.IsEmpty) { map.Dispose(); return; }
            m_Humans.ResetFilter();
            m_Humans.SetSharedComponentFilter(new UpdateFrame(now % 16));
            Dependency = new HoldJob
            {
                Held = map, Lanes = GetComponentTypeHandle<HumanCurrentLane>(true), Transforms = GetComponentTypeHandle<Transform>(true),
                Owners = GetComponentTypeHandle<PathOwner>(true), Paths = GetBufferTypeHandle<PathElement>(true), Navigation = GetComponentTypeHandle<HumanNavigation>(false),
            }.ScheduleParallel(m_Humans, Dependency);
            map.Dispose(Dependency);
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            EmergencyLaneSystem.HeldCrossings.Clear();
        }
    }
}
