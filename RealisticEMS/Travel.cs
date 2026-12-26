using Colossal.Entities;
using Game.Net;
using Game.Pathfind;
using Game.Vehicles;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;

namespace RealisticEMS
{
    /// <summary>Arrival progress of a driving unit for the selected-info windows.</summary>
    internal static class Travel
    {
        // longest remaining route seen per vehicle and target: the start of the progress bar
        private static readonly Dictionary<Entity, (Entity target, float max)> s_Start = new Dictionary<Entity, (Entity, float)>();

        /// <summary>progress 0..1 (1 = there), remaining metres and driving minutes; metres / minutes -1 when not driving.</summary>
        // ponytail: free-flow time (speed limits, no jams or lights); "start" = first time a window asked, so a bar opened late starts at 0.
        public static (float progress, float metres, int minutes) Of(EntityManager em, Entity v)
        {
            if (ResponderDispatchSystem.HeldAt.ContainsKey(v) || OnSceneCareSystem.OnScene(em, v)) return (1f, -1f, -1);
            if (em.HasComponent<ParkedCar>(v) || !em.TryGetComponent<CarCurrentLane>(v, out var cur) || !em.TryGetComponent<PathOwner>(v, out var po)
                || !em.TryGetComponent<Game.Common.Target>(v, out var target)) return (-1f, -1f, -1);
            float secs = 0f, metres = 0f;
            void Add(Entity lane, float fromCurve)
            {
                if (!em.TryGetComponent<Curve>(lane, out var c)) return;
                float limit = em.TryGetComponent<Game.Net.CarLane>(lane, out var cl) ? math.max(1f, cl.m_SpeedLimit) : 14f;
                float length = c.m_Length * (1f - math.saturate(fromCurve));
                metres += length; secs += length / limit;
            }
            Add(cur.m_Lane, cur.m_CurvePosition.x);
            if (em.TryGetBuffer<CarNavigationLane>(v, true, out var nav)) foreach (var n in nav) Add(n.m_Lane, 0f);
            if (em.TryGetBuffer<PathElement>(v, true, out var path)) for (int i = po.m_ElementIndex; i < path.Length; i++) Add(path[i].m_Target, 0f);
            if (secs < 1f) return (-1f, -1f, -1);
            float max = s_Start.TryGetValue(v, out var s) && s.target == target.m_Target ? math.max(s.max, metres) : metres;
            s_Start[v] = (target.m_Target, max);
            int minutes = (int)math.max(1f, math.round(secs / 60f)); // real driving time, see FramesPerResponseMinute
            return (math.saturate(1f - metres / max), metres, minutes);
        }
    }
}
