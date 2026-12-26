using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Pathfind;
using Game.Prefabs;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Car = Game.Vehicles.Car;
using CarFlags = Game.Vehicles.CarFlags;
using Transform = Game.Objects.Transform;

namespace RealisticEMS
{
    /// <summary>Entity steps shared by the dispatch, parking and driving systems. Main thread only.</summary>
    internal static class VehicleOps
    {
        /// <summary>CreateEntity(archetype) does not compile against the game's mscorlib (ReadOnlySpan overload); this uses the array overload.</summary>
        public static Entity Create(EntityManager em, EntityArchetype archetype)
        {
            using var created = new NativeArray<Entity>(1, Allocator.Temp);
            em.CreateEntity(archetype, created);
            return created[0];
        }

        /// <summary>
        /// New vehicle leaving <paramref name="from"/> (its owner) for <paramref name="target"/>, same steps as vanilla's CreateVehicle +
        /// SpawnVehicle. The caller sets the service component (Ambulance, PoliceCar, ...).
        /// </summary>
        public static Entity Spawn(EntityManager em, Entity prefab, Entity from, Entity target, ref Random random)
        {
            var e = Create(em, em.GetComponentData<ObjectData>(prefab).m_Archetype);
            em.SetComponentData(e, em.GetComponentData<Transform>(from));
            em.SetComponentData(e, new PrefabRef(prefab));
            em.SetComponentData(e, new PseudoRandomSeed(ref random));
            em.AddComponentData(e, new TripSource(from));
            em.AddComponentData(e, default(Unspawned));
            em.AddComponentData(e, new Owner(from));
            em.SetComponentData(e, new Target(target));
            return e;
        }

        /// <summary>New target, vanilla then finds a path from where the vehicle is.</summary>
        /// <summary>Police car back to its station: Returning, lights off, new target. EndOfPath must go: vanilla deletes a
        /// returning car at its path end. Station gone or car parked: left to vanilla. Never Deleted on the road (native crash).</summary>
        public static void SendPoliceHome(EntityManager em, Entity car)
        {
            if (!em.Exists(car) || em.HasComponent<Game.Common.Deleted>(car) || em.HasComponent<Game.Vehicles.ParkedCar>(car)) return;
            if (!em.HasComponent<Game.Vehicles.PoliceCar>(car) || !em.HasComponent<Game.Vehicles.Car>(car) || !em.HasComponent<Game.Common.Owner>(car)) return;
            var owner = em.GetComponentData<Game.Common.Owner>(car).m_Owner;
            if (!em.Exists(owner) || em.HasComponent<Game.Common.Deleted>(owner)) return;
            var p = em.GetComponentData<Game.Vehicles.PoliceCar>(car);
            p.m_State |= Game.Vehicles.PoliceCarFlags.Returning;
            em.SetComponentData(car, p);
            var c = em.GetComponentData<Game.Vehicles.Car>(car);
            c.m_Flags &= ~Game.Vehicles.CarFlags.Emergency;
            em.SetComponentData(car, c);
            if (em.HasComponent<Game.Vehicles.CarCurrentLane>(car))
            {
                var lane = em.GetComponentData<Game.Vehicles.CarCurrentLane>(car);
                lane.m_LaneFlags &= ~Game.Vehicles.CarLaneFlags.EndOfPath;
                em.SetComponentData(car, lane);
            }
            Retarget(em, car, owner);
        }

        public static void Retarget(EntityManager em, Entity e, Entity target)
        {
            var po = em.GetComponentData<PathOwner>(e);
            var t = em.GetComponentData<Target>(e);
            VehicleUtils.SetTarget(ref po, ref t, target);
            em.SetComponentData(e, po);
            em.SetComponentData(e, t);
        }

        /// <summary>Blue lights on or off. No-op if they already are, or if it is no car.</summary>
        public static void Lights(EntityManager em, Entity car, bool on)
        {
            if (!em.HasComponent<Car>(car)) return;
            var flags = em.GetComponentData<Car>(car).m_Flags;
            if ((flags & CarFlags.Emergency) != 0 == on) return;
            SetFlags(em, car, on ? flags | CarFlags.Emergency | CarFlags.StayOnRoad : flags & ~CarFlags.Emergency);
        }

        /// <summary>Car flags that show as effects (lights, siren, arrow board); EffectsUpdated makes vanilla re-check them. Structural change.</summary>
        public static void SetFlags(EntityManager em, Entity car, CarFlags flags)
        {
            var c = em.GetComponentData<Car>(car);
            if (c.m_Flags == flags) return;
            c.m_Flags = flags;
            em.SetComponentData(car, c);
            if (!em.HasComponent<EffectsUpdated>(car)) em.AddComponent<EffectsUpdated>(car);
        }

        public static float Width(EntityManager em, Entity v)
        {
            var prefab = em.GetComponentData<PrefabRef>(v).m_Prefab;
            if (!em.HasComponent<ObjectGeometryData>(prefab)) return 2f;
            var b = em.GetComponentData<ObjectGeometryData>(prefab).m_Bounds;
            return b.max.x - b.min.x;
        }

        /// <summary>Body length without trailer; <paramref name="unknown"/> if the prefab has no geometry.</summary>
        public static float Length(EntityManager em, Entity v, float unknown)
        {
            var prefab = em.GetComponentData<PrefabRef>(v).m_Prefab;
            return em.HasComponent<ObjectGeometryData>(prefab) ? em.GetComponentData<ObjectGeometryData>(prefab).m_Size.z : unknown;
        }

        /// <summary>Takes the vehicle off the lane's object list: other cars no longer see it there. No-op for Null or a lane without a list.</summary>
        public static void Unlist(EntityManager em, Entity lane, Entity v)
        {
            if (em.HasBuffer<LaneObject>(lane)) NetUtils.RemoveLaneObject(em.GetBuffer<LaneObject>(lane), v);
        }

        /// <summary>Puts the vehicle on the lane's object list, once (vanilla may have listed it again already).</summary>
        public static void Relist(EntityManager em, Entity lane, Entity v, float2 pos)
        {
            if (!em.HasBuffer<LaneObject>(lane)) return;
            var buffer = em.GetBuffer<LaneObject>(lane);
            NetUtils.RemoveLaneObject(buffer, v);
            NetUtils.AddLaneObject(buffer, v, pos);
        }

        /// <summary>Makes a citizen sick or injured, like vanilla: AddHealthProblemSystem applies it. <paramref name="cause"/>: the accident, if any.</summary>
        public static void RaiseHealthProblem(EntityManager em, Entity citizen, Game.Citizens.HealthProblemFlags flags, Entity cause = default)
        {
            var e = em.CreateEntity(ComponentType.ReadWrite<Event>(), ComponentType.ReadWrite<Game.Events.AddHealthProblem>());
            em.SetComponentData(e, new Game.Events.AddHealthProblem { m_Event = cause, m_Target = citizen, m_Flags = flags });
        }

        /// <summary>Vanilla event (fire, crime, accident) of this event prefab on the target.</summary>
        public static Entity RaiseEvent(EntityManager em, Entity prefab, Entity target)
        {
            var e = Create(em, em.GetComponentData<EventData>(prefab).m_Archetype);
            em.SetComponentData(e, new PrefabRef(prefab));
            em.GetBuffer<Game.Events.TargetElement>(e).Add(new Game.Events.TargetElement(target));
            return e;
        }
    }
}
