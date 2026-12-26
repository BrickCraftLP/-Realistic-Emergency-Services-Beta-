using Colossal.Entities;
using Colossal.Serialization.Entities;
using Game.Areas;
using Game.Common;
using Game.Tools;
using Game.UI;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace RealisticEMS
{
    public enum EmsService { Ambulance, Fire, Police }

    /// <summary>Service area picked by hand in the station panel, one per service: a fire station can run its ambulances for one
    /// area and its engines for another. Null = automatic, the area the station stands in.</summary>
    public struct StationArea : IComponentData, ISerializable
    {
        private const int Format = 1;
        public Entity m_Ambulance, m_Fire, m_Police;

        public Entity this[EmsService s]
        {
            get => s == EmsService.Ambulance ? m_Ambulance : s == EmsService.Fire ? m_Fire : m_Police;
            set { if (s == EmsService.Ambulance) m_Ambulance = value; else if (s == EmsService.Fire) m_Fire = value; else m_Police = value; }
        }

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter { writer.Write(Format); writer.Write(m_Ambulance); writer.Write(m_Fire); writer.Write(m_Police); }
        public void Deserialize<TReader>(TReader reader) where TReader : IReader { reader.Read(out int _); reader.Read(out m_Ambulance); reader.Read(out m_Fire); reader.Read(out m_Police); }
    }

    /// <summary>Which emergency service area a station belongs to.</summary>
    public static class EmsAreas
    {
        public static bool IsArea(EntityManager em, Entity e) => em.Exists(e) && em.HasComponent<EmsArea>(e) && !em.HasComponent<Deleted>(e);

        /// <summary>Does this station have vehicles of the service? Fire stations have Hospital only while they may run ambulances.</summary>
        public static bool Has(EntityManager em, Entity station, EmsService s) =>
            s == EmsService.Ambulance ? em.HasComponent<Game.Buildings.Hospital>(station)
            : s == EmsService.Fire ? em.HasComponent<Game.Buildings.FireStation>(station) : em.HasComponent<Game.Buildings.PoliceStation>(station);

        /// <summary>Area picked by hand; Null = automatic, also when the picked area has been deleted.</summary>
        public static Entity Picked(EntityManager em, Entity station, EmsService s) =>
            em.TryGetComponent(station, out StationArea a) && IsArea(em, a[s]) ? a[s] : Entity.Null;

        /// <summary>Back to automatic with Null. Ignored if the station has no such vehicles or the area is gone.</summary>
        public static void Pick(EntityManager em, Entity station, EmsService s, Entity area)
        {
            if (!em.Exists(station) || !Has(em, station, s) || area != Entity.Null && !IsArea(em, area)) return;
            em.TryGetComponent(station, out StationArea a);
            a[s] = area;
            em.AddComponentData(station, a);
        }

        /// <summary>All placed areas in the order of their numbers. New ones get the next free number here.</summary>
        public static List<(Entity e, int number)> All(EntityManager em)
        {
            using var q = em.CreateEntityQuery(ComponentType.ReadWrite<EmsArea>(), ComponentType.ReadOnly<Node>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            using var found = q.ToEntityArray(Allocator.Temp);
            var list = new List<(Entity e, int number)>();
            int last = 0;
            foreach (var e in found) last = math.max(last, em.GetComponentData<EmsArea>(e).m_Number);
            foreach (var e in found)
            {
                var a = em.GetComponentData<EmsArea>(e);
                if (a.m_Number == 0) { a.m_Number = ++last; em.SetComponentData(e, a); }
                list.Add((e, a.m_Number));
            }
            list.Sort((x, y) => x.number.CompareTo(y.number));
            return list;
        }

        /// <summary>The player's name for the area, else "Area 1".</summary>
        public static string Name(NameSystem names, Entity area, int number) =>
            names.TryGetCustomName(area, out var custom) ? custom : Mod.T("Gebiet", "Area") + " " + number;

        /// <summary>Area at this position, Null if none. Service areas cannot overlap each other.</summary>
        public static Entity At(EntityManager em, List<(Entity e, int number)> areas, float2 pos)
        {
            foreach (var (e, _) in areas)
            {
                if (Inside(Ring(em, e), pos)) return e;
            }
            return Entity.Null;
        }

        /// <summary>Corners of an area, seen from above.</summary>
        internal static float2[] Ring(EntityManager em, Entity area)
        {
            var nodes = em.GetBuffer<Node>(area, true);
            var ring = new float2[nodes.Length];
            for (int i = 0; i < ring.Length; i++) ring[i] = nodes[i].m_Position.xz;
            return ring;
        }

        /// <summary>Even-odd rule: works for concave shapes and either winding.</summary>
        internal static bool Inside(float2[] ring, float2 p)
        {
            bool inside = false;
            for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
            {
                var a = ring[i]; var b = ring[j];
                if (a.y > p.y != b.y > p.y && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
            }
            return inside;
        }

        internal static void SelfCheck()
        {
            // L shape: the notch at the top right is outside
            var l = new[] { new float2(0, 0), new float2(10, 0), new float2(10, 4), new float2(4, 4), new float2(4, 10), new float2(0, 10) };
            var back = (float2[])l.Clone(); System.Array.Reverse(back);
            foreach (var ring in new[] { l, back })
                if (!Inside(ring, new float2(2, 8)) || !Inside(ring, new float2(8, 2)) || Inside(ring, new float2(8, 8)) || Inside(ring, new float2(-1, 2)))
                    Log.Error("self-check failed: point in service area");
            var s = new StationArea();
            s[EmsService.Fire] = new Entity { Index = 7 };
            if (s[EmsService.Ambulance] != Entity.Null || s[EmsService.Police] != Entity.Null || s[EmsService.Fire].Index != 7) Log.Error("self-check failed: station area per service");
        }
    }
}
