using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Vehicles;
using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using SubLane = Game.Net.SubLane;

namespace RealisticEMS
{
    /// <summary>
    /// Live jam re-routing: an emergency vehicle measures how fast traffic really moves on its route ahead. When that is
    /// much slower than free flow it turns off at the next junction with a real choice, onto the exit with the freest
    /// road behind it, and vanilla repaths from there (UpdateRerouted). Vehicles rerouted onto the same road count
    /// against it, so a fleet spreads over several detours.
    /// </summary>
    public partial class EmergencyLaneSystem
    {
        private const int JamCheckFrames = 60;       // ~1 s between route checks per vehicle
        private const int JamCooldownFrames = 3600;  // ~60 s between two reroutes of one vehicle
        private const int LaneSpeedFresh = 120;      // ~2 s: a measured lane speed is reused this long
        private const float JamLookAhead = 1500f;    // metres of route ahead to measure
        private const float JamMinLoss = 20f;        // seconds lost before a detour is worth it
        private const float DetourBetter = 1.5f;     // the exit must be this much freer than our route
        private const float SpreadPenalty = 0.3f;    // per vehicle already sent onto that road in the last minute

        private readonly Dictionary<Entity, (float speed, int frame)> m_LaneSpeed = new Dictionary<Entity, (float, int)>();
        private readonly Dictionary<Entity, (int count, int frame)> m_DetourLoad = new Dictionary<Entity, (int, int)>();
        private readonly Dictionary<Entity, int> m_NextJamCheck = new Dictionary<Entity, int>();
        private static bool? s_LtrLoaded;

        /// <summary>Live Traffic Routing already re-routes emergency vehicles: two systems on one path would fight.</summary>
        private static bool LtrLoaded()
        {
            if (s_LtrLoaded == null)
            {
                s_LtrLoaded = false;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                    if (a.GetName().Name.IndexOf("LiveTrafficRouting", StringComparison.OrdinalIgnoreCase) >= 0) { s_LtrLoaded = true; break; }
                if (s_LtrLoaded == true) Log.Info("Live Traffic Routing found: it re-routes emergency vehicles, our jam re-routing stays off");
            }
            return s_LtrLoaded.Value;
        }

        private void JamReroute(Entity e, CarCurrentLane lane)
        {
            return; // disabled: not working yet, remove this line to re-enable
            var s = Mod.Setting;
            if (!s.JamReroute || LtrLoaded() || lane.m_ChangeLane != Entity.Null || m_Rerouted.ContainsKey(e)) return;
            if (m_NextJamCheck.TryGetValue(e, out var next) && m_Frame < next) return;
            m_NextJamCheck[e] = m_Frame + JamCheckFrames;
            var em = EntityManager;
            if (!em.HasComponent<PathOwner>(e) || !em.HasBuffer<CarNavigationLane>(e) || !em.HasBuffer<PathElement>(e)) return;
            var po = em.GetComponentData<PathOwner>(e);
            if ((po.m_State & (PathFlags.Pending | PathFlags.Obsolete | PathFlags.Updated)) != 0) return;

            // Live vs free-flow time on the route ahead.
            var nav = em.GetBuffer<CarNavigationLane>(e, true);
            var path = em.GetBuffer<PathElement>(e, true);
            float live = 0f, free = 0f, metres = 0f;
            void Add(Entity l)
            {
                if (metres >= JamLookAhead || !em.HasComponent<CarLane>(l) || !em.HasComponent<Curve>(l)) return;
                float len = em.GetComponentData<Curve>(l).m_Length;
                float limit = math.max(1f, em.GetComponentData<CarLane>(l).m_SpeedLimit);
                live += len / LiveSpeed(l, limit);
                free += len / limit;
                metres += len;
            }
            Add(lane.m_Lane);
            for (int i = 0; i < nav.Length; i++) Add(nav[i].m_Lane);
            for (int i = po.m_ElementIndex; i < path.Length; i++) Add(path[i].m_Target);
            float factor = s.JamRerouteFactor / 100f;
            if (free <= 0f || live < factor * free || live - free < JamMinLoss) return;

            // Next junction in the navigation list: an exit to another road whose road is clearly freer.
            int k = -1;
            for (int j = 0; j < nav.Length; j++) if (IsNodeLane(nav[j].m_Lane)) { k = j; break; }
            if (k < 0) return; // not in view yet: next check
            var ours = nav[k].m_Lane;
            var ourRoad = Downstream(ours, out _);
            float ourSlow = live / free, best = ourSlow / DetourBetter;
            Entity alt = Entity.Null, altRoad = Entity.Null;
            foreach (var c in ExitsFrom(ours))
            {
                var road = Downstream(c, out var down);
                if (road == Entity.Null || road == ourRoad) continue;
                float limit = math.max(1f, em.GetComponentData<CarLane>(down).m_SpeedLimit);
                float slow = limit / LiveSpeed(down, limit);
                if (m_DetourLoad.TryGetValue(road, out var load) && m_Frame - load.frame < JamCooldownFrames) slow *= 1f + SpreadPenalty * load.count;
                if (slow < best) { best = slow; alt = c; altRoad = road; }
            }
            m_NextJamCheck[e] = m_Frame + (alt == Entity.Null ? JamCheckFrames : JamCooldownFrames);
            if (alt == Entity.Null) return;

            // Same swap as RerouteQueue: the new connection, path cut after it, repath once on it.
            var navRw = em.GetBuffer<CarNavigationLane>(e);
            var n = navRw[k]; n.m_Lane = alt; navRw[k] = n;
            navRw.RemoveRange(k + 1, navRw.Length - k - 1);
            var pathRw = em.GetBuffer<PathElement>(e);
            int from = math.min(po.m_ElementIndex, pathRw.Length);
            pathRw.RemoveRange(from, pathRw.Length - from);
            m_Rerouted[e] = (alt, 0);
            m_DetourLoad[altRoad] = (m_DetourLoad.TryGetValue(altRoad, out var l0) && m_Frame - l0.frame < JamCooldownFrames ? l0.count + 1 : 1, m_Frame);
            Log.Debug($"vehicle={e.Index} route ahead jammed live={live:0}s free={free:0}s, rerouted at junction lane={alt.Index}");
        }

        /// <summary>Mean speed of the cars on a lane now (empty lane: its limit), measured at most every ~2 s.</summary>
        private float LiveSpeed(Entity lane, float limit)
        {
            if (m_LaneSpeed.TryGetValue(lane, out var c) && m_Frame - c.frame <= LaneSpeedFresh) return c.speed;
            var em = EntityManager;
            float sum = 0f; int count = 0;
            if (em.HasBuffer<LaneObject>(lane))
                foreach (var o in em.GetBuffer<LaneObject>(lane, true))
                    if (em.HasComponent<Car>(o.m_LaneObject)) { sum += Speed(o.m_LaneObject); count++; }
            float speed = count == 0 ? limit : math.clamp(sum / count, 0.5f, limit);
            m_LaneSpeed[lane] = (speed, m_Frame);
            return speed;
        }

        /// <summary>Real junction connections starting where <paramref name="nodeLane"/> starts (no U-turns).</summary>
        private IEnumerable<Entity> ExitsFrom(Entity nodeLane)
        {
            var em = EntityManager;
            if (!em.HasComponent<Lane>(nodeLane) || !em.HasComponent<Owner>(nodeLane)) yield break;
            var node = em.GetComponentData<Owner>(nodeLane).m_Owner;
            if (!em.HasBuffer<SubLane>(node)) yield break;
            var start = em.GetComponentData<Lane>(nodeLane).m_StartNode;
            var subs = em.GetBuffer<SubLane>(node, true).ToNativeArray(Unity.Collections.Allocator.Temp);
            try
            {
                foreach (var sl in subs)
                {
                    var c = sl.m_SubLane;
                    if (c == nodeLane || !em.HasComponent<Lane>(c) || !em.HasComponent<CarLane>(c)) continue;
                    if (!em.GetComponentData<Lane>(c).m_StartNode.EqualsIgnoreCurvePos(start)) continue;
                    if ((em.GetComponentData<CarLane>(c).m_Flags & (Game.Net.CarLaneFlags.UTurnLeft | Game.Net.CarLaneFlags.UTurnRight | Game.Net.CarLaneFlags.Forbidden)) != 0) continue;
                    yield return c;
                }
            }
            finally { subs.Dispose(); }
        }

        /// <summary>The road (edge) a junction connection leads onto, and its first lane there.</summary>
        private Entity Downstream(Entity connection, out Entity lane)
        {
            lane = Entity.Null;
            var em = EntityManager;
            if (!em.HasComponent<Lane>(connection) || !em.HasComponent<Owner>(connection)) return Entity.Null;
            var node = em.GetComponentData<Owner>(connection).m_Owner;
            if (!em.HasBuffer<ConnectedEdge>(node)) return Entity.Null;
            var end = em.GetComponentData<Lane>(connection).m_EndNode;
            foreach (var ce in em.GetBuffer<ConnectedEdge>(node, true))
            {
                if (!em.HasBuffer<SubLane>(ce.m_Edge)) continue;
                foreach (var sl in em.GetBuffer<SubLane>(ce.m_Edge, true))
                    if (em.HasComponent<Lane>(sl.m_SubLane) && em.HasComponent<CarLane>(sl.m_SubLane)
                        && em.GetComponentData<Lane>(sl.m_SubLane).m_StartNode.EqualsIgnoreCurvePos(end))
                    { lane = sl.m_SubLane; return ce.m_Edge; }
            }
            return Entity.Null;
        }

        /// <summary>Forget lanes and vehicles not looked at for a while (called every 256 frames).</summary>
        private void CleanupJamReroute()
        {
            m_Keys.Clear();
            foreach (var kv in m_LaneSpeed) if (m_Frame - kv.Value.frame > LaneSpeedFresh) m_Keys.Add(kv.Key);
            foreach (var key in m_Keys) m_LaneSpeed.Remove(key);
            m_Keys.Clear();
            foreach (var kv in m_DetourLoad) if (m_Frame - kv.Value.frame > JamCooldownFrames) m_Keys.Add(kv.Key);
            foreach (var key in m_Keys) m_DetourLoad.Remove(key);
            m_Keys.Clear();
            foreach (var kv in m_NextJamCheck) if (!m_State.ContainsKey(kv.Key)) m_Keys.Add(kv.Key);
            foreach (var key in m_Keys) m_NextJamCheck.Remove(key);
            m_Keys.Clear();
        }
    }
}
