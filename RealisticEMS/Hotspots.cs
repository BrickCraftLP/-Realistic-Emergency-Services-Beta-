using Colossal.Entities;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using Game.Zones;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Transform = Game.Objects.Transform;

namespace RealisticEMS
{
    /// <summary>
    /// Crime hotspots and buildings that need extra looking at, shown as a map overlay while planning patrol routes
    /// (PatrolOverlaySystem draws, PatrolToolUISystem lists the top ones). Read-only: it never changes an entity.
    /// Transit stations always rank high, prisons and hospitals get a smaller bonus, firms (commercial / industrial) and
    /// any other building count when their crime is high. Score 0-1.5, crime part = CrimeProducer.m_Crime / vanilla maximum.
    /// </summary>
    public partial class HotspotSystem : GameSystemBase
    {
        public enum Kind : byte { Crime, Station, Firm, Sensitive }
        public struct Spot { public Entity m_Building, m_Edge; public float3 m_Pos; public float m_Score, m_Crime, m_Curve, m_Day, m_Night; public int m_Trend; public Kind m_Kind; }

        public const int MaxSpots = 25;
        public const float StationBonus = 0.5f, SensitiveBonus = 0.3f, FirmMin = 0.4f, CrimeMin = 0.6f;
        /// <summary>Hotspots on the map (overlay + tool panel list). Toggled in the tool panel and the station panel.</summary>
        public static bool Show = true;
        public static readonly List<Spot> Spots = new List<Spot>();

        private EntityQuery m_Watched, m_Others, m_Config;
        private Game.Simulation.SimulationSystem m_Sim;
        private uint m_Last, m_LastHour;
        /// <summary>Crime of a watched building at the last hourly samples (max 24), for its trend.</summary>
        private readonly Dictionary<Entity, List<float>> m_History = new Dictionary<Entity, List<float>>();
        private bool m_WasShown;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Sim = World.GetOrCreateSystemManaged<Game.Simulation.SimulationSystem>();
            // Two queries instead of a look at every building of the city: always watched by type, and the rest only by crime.
            var types = new[] { ComponentType.ReadOnly<Game.Buildings.TransportStation>(), ComponentType.ReadOnly<Game.Buildings.Prison>(), ComponentType.ReadOnly<Game.Buildings.Hospital>() };
            var all = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<Transform>(), ComponentType.ReadOnly<PrefabRef>() };
            var none = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() };
            m_Watched = GetEntityQuery(new EntityQueryDesc { All = all, Any = types, None = none });
            m_Others = GetEntityQuery(new EntityQueryDesc { All = all.Concat(new[] { ComponentType.ReadOnly<CrimeProducer>() }).ToArray(), None = none.Concat(types).ToArray() });
            m_Config = GetEntityQuery(ComponentType.ReadOnly<PoliceConfigurationData>());
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            Spots.Clear(); m_History.Clear(); m_Last = 0; m_LastHour = 0;
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            bool shown = Mod.Setting.PatrolRoutes; // always scanned: the route report and alerts need it, Show only controls overlay and list
            uint now = m_Sim.frameIndex;
            // Every 10 game minutes.
            if (!shown) { if (m_WasShown) Spots.Clear(); m_WasShown = false; return; }
            if (m_WasShown && now - m_Last < (uint)(10 * OnSceneCareSystem.FramesPerGameMinute)) return;
            m_WasShown = true; m_Last = now;
            Scan();
        }

        public void Scan()
        {
            var em = EntityManager;
            float max = m_Config.IsEmptyIgnoreFilter ? 100000f : m_Config.GetSingleton<PoliceConfigurationData>().m_MaxCrimeAccumulation;
            var found = new List<Spot>();
            var all = new List<Entity>();
            using (var watched = m_Watched.ToEntityArray(Allocator.Temp)) all.AddRange(watched);
            using (var others = m_Others.ToEntityArray(Allocator.Temp))
            using (var crimes = m_Others.ToComponentDataArray<CrimeProducer>(Allocator.Temp))
                for (int i = 0; i < others.Length; i++) if (crimes[i].m_Crime >= max * math.min(FirmMin, CrimeMin)) all.Add(others[i]);
            foreach (var b in all)
            {
                float crime = em.TryGetComponent(b, out CrimeProducer cp) ? math.saturate(cp.m_Crime / max) : 0f;
                var kind = Classify(em, b, crime);
                if (kind == null) continue;
                float score = Score(kind.Value, crime);
                found.Add(new Spot
                {
                    m_Building = b, m_Pos = em.GetComponentData<Transform>(b).m_Position, m_Crime = crime, m_Kind = kind.Value, m_Score = score,
                    m_Day = TimeFactor(em, b, false), m_Night = TimeFactor(em, b, true),
                    m_Edge = em.GetComponentData<Building>(b).m_RoadEdge, m_Curve = em.GetComponentData<Building>(b).m_CurvePosition,
                });
            }
            found.Sort((a, c) => c.m_Score.CompareTo(a.m_Score));
            if (found.Count > MaxSpots) found.RemoveRange(MaxSpots, found.Count - MaxSpots);
            uint now = m_Sim.frameIndex;
            bool hour = now - m_LastHour >= (uint)PatrolRoutes.FramesPerHour;
            if (hour)
            {
                m_LastHour = now;
                foreach (var gone in m_History.Keys.Where(b => !em.Exists(b)).ToList()) m_History.Remove(gone);
            }
            for (int i = 0; i < found.Count; i++)
            {
                var s = found[i];
                if (!m_History.TryGetValue(s.m_Building, out var h)) m_History[s.m_Building] = h = new List<float>();
                if (h.Count > 0) s.m_Trend = (int)math.round(100f * (s.m_Crime - h[0]));
                if (hour || h.Count == 0) { h.Add(s.m_Crime); if (h.Count > 24) h.RemoveAt(0); }
                found[i] = s;
            }
            Spots.Clear(); Spots.AddRange(found);
            PatrolRouteToolSystem.Version++; // tool panel list is rewritten
            Log.Debug($"hotspots: {Spots.Count} of {all.Count} candidates, top score {(Spots.Count > 0 ? Spots[0].m_Score : 0f):0.00}");
        }

        /// <summary>Why a building is watched, or null when it is not.</summary>
        private Kind? Classify(EntityManager em, Entity b, float crime)
        {
            if (em.HasComponent<Game.Buildings.TransportStation>(b)) return Kind.Station;
            if (em.HasComponent<Game.Buildings.Prison>(b) || em.HasComponent<Game.Buildings.Hospital>(b)) return Kind.Sensitive;
            if (crime >= FirmMin && IsFirm(em, b)) return Kind.Firm;
            return crime >= CrimeMin ? Kind.Crime : (Kind?)null;
        }

        private static bool IsFirm(EntityManager em, Entity b)
        {
            var prefab = em.GetComponentData<PrefabRef>(b).m_Prefab;
            return em.TryGetComponent(prefab, out SpawnableBuildingData s) && em.TryGetComponent(s.m_ZonePrefab, out ZoneData z)
                && (z.m_AreaType == AreaType.Commercial || z.m_AreaType == AreaType.Industrial);
        }

        /// <summary>
        /// Fills a new route of the station from the hotspots: preset 0 = transit stations only, 1 = firms and prisons / hospitals,
        /// 2 = the worst crime. At most 8 check stops, nearest first, so the loop stays short. Returns the route id, -1 = nothing to
        /// patrol or no free route. The route is an ordinary one afterwards: edit it on the map like any other.
        /// </summary>
        public static int AutoRoute(World world, Entity station, int preset)
        {
            var em = world.EntityManager;
            world.GetOrCreateSystemManaged<HotspotSystem>().Scan(); // fresh data, also while the overlay is off
            bool night = preset >= 10; preset %= 10;
            var pick = Spots.FindAll(s => s.m_Edge != Entity.Null && em.Exists(s.m_Edge) && em.HasComponent<Game.Net.Curve>(s.m_Edge) && preset switch
            {
                0 or 3 => s.m_Kind == Kind.Station,
                1 => s.m_Kind == Kind.Firm || s.m_Kind == Kind.Sensitive,
                _ => s.m_Crime >= 0.3f,
            });
            if (pick.Count == 0 || !em.TryGetComponent(station, out Transform home)) return -1;
            if (preset == 3) { pick.Sort((a, b) => b.m_Score.CompareTo(a.m_Score)); pick.RemoveRange(1, pick.Count - 1); } // post: one spot, long stop
            else if (pick.Count > 8) { pick.Sort((a, b) => b.m_Score.CompareTo(a.m_Score)); pick.RemoveRange(8, pick.Count - 8); }
            var wps = new List<PatrolWaypoint>();
            int id = PatrolRoutes.Add(em, station);
            if (id < 0) return -1;
            float3 at = home.m_Position;
            while (pick.Count > 0)
            {
                int best = 0;
                for (int i = 1; i < pick.Count; i++) if (math.distancesq(pick[i].m_Pos, at) < math.distancesq(pick[best].m_Pos, at)) best = i;
                var s = pick[best]; pick.RemoveAt(best); at = s.m_Pos;
                wps.Add(new PatrolWaypoint { m_Route = id, m_Edge = s.m_Edge, m_Curve = s.m_Curve, m_Stop = (byte)(preset == 3 ? 60 : 5) });
            }
            PatrolRoutes.SetWaypoints(em, station, id, wps);
            if (PatrolRoutes.TryGet(em, station, id, out var r, null))
            {
                r.m_Name = Mod.T(new[] { "Bahnhofsstreife", "Firmenstreife", "Brennpunktstreife", "Bahnhofsposten" }[preset] + (night ? " (Nacht)" : ""), new[] { "Station patrol", "Firm patrol", "Hotspot patrol", "Station post" }[preset] + (night ? " (night)" : ""),
                    new[] { "Patrouille gares", "Patrouille entreprises", "Patrouille points chauds", "Poste gare" }[preset] + (night ? " (nuit)" : ""), new[] { "Patrulla estaciones", "Patrulla empresas", "Patrulla puntos calientes", "Puesto estación" }[preset] + (night ? " (noche)" : ""));
                if (night) { r.m_From = 22; r.m_To = 6; }
                PatrolRoutes.Set(em, station, r);
            }
            Log.Info($"hotspots: auto route {id} preset {preset} with {wps.Count} stops for station={station.Index}");
            return id;
        }

        /// <summary>Camera follows the building and it is selected, like the dispatch panel's jump.</summary>
        public static void Jump(World world, int index)
        {
            if (index < 0 || index >= Spots.Count) return;
            var e = Spots[index].m_Building;
            if (!world.EntityManager.Exists(e)) return;
            world.GetExistingSystemManaged<Game.UI.InGame.SelectedInfoUISystem>()?.SetSelection(e);
            var cam = world.GetExistingSystemManaged<Game.Rendering.CameraUpdateSystem>();
            if (cam?.orbitCameraController == null) return;
            cam.orbitCameraController.followedEntity = e;
            cam.orbitCameraController.TryMatchPosition(cam.activeCameraController);
            cam.activeCameraController = cam.orbitCameraController;
        }

        /// <summary>
        /// Extra crime by time of day, times the building type: firms and offices are broken into at night and quiet by day,
        /// shops get theft by day, homes are quiet by day, stations are busy all day and worst at night. Scales Factors().night.
        /// </summary>
        public static float TimeFactor(EntityManager em, Entity b, bool night)
        {
            if (em.HasComponent<Game.Buildings.TransportStation>(b)) return night ? 1.5f : 0.8f;
            var prefab = em.GetComponentData<PrefabRef>(b).m_Prefab;
            if (!em.TryGetComponent(prefab, out SpawnableBuildingData s) || !em.TryGetComponent(s.m_ZonePrefab, out ZoneData z)) return night ? 1f : 0f;
            if (z.IsOffice() || z.m_AreaType == AreaType.Industrial) return night ? 1.5f : 0.3f;
            if (z.m_AreaType == AreaType.Commercial) return night ? 1f : 0.6f;
            return night ? 1f : 0.2f;
        }

        /// <summary>Spots worth covering (score >= WatchMin) a route misses, worst first, and how many it covers. Spots are sorted by score already.</summary>
        public const float WatchMin = 0.4f;
        public static (int covered, List<int> gaps) Report(List<Entity> pathEdges)
        {
            var edges = new HashSet<Entity>(pathEdges);
            int covered = 0; var gaps = new List<int>();
            for (int i = 0; i < Spots.Count; i++)
            {
                if (Spots[i].m_Score < WatchMin) continue;
                if (edges.Contains(Spots[i].m_Edge)) covered++; else if (gaps.Count < 3) gaps.Add(i);
            }
            return (covered, gaps);
        }

        /// <summary>Adds the spot as a check stop to the end of the route (the loop closes back to the first waypoint).</summary>
        public static void AddStop(World world, Entity station, int routeId, int spot)
        {
            if (spot < 0 || spot >= Spots.Count) return;
            var em = world.EntityManager; var s = Spots[spot];
            var wps = new List<PatrolWaypoint>();
            if (!PatrolRoutes.TryGet(em, station, routeId, out _, wps) || s.m_Edge == Entity.Null || !em.HasComponent<Game.Net.Curve>(s.m_Edge)) return;
            wps.Add(new PatrolWaypoint { m_Route = routeId, m_Edge = s.m_Edge, m_Curve = s.m_Curve, m_Stop = 5 });
            PatrolRoutes.SetWaypoints(em, station, routeId, wps);
            PatrolRouteSystem.Touch(station, routeId, true);
        }

        public static float Score(Kind kind, float crime) => kind switch
        {
            Kind.Station => StationBonus + crime,
            Kind.Sensitive => SensitiveBonus + crime,
            _ => crime,
        };

        internal static void SelfCheck()
        {
            if (!(Score(Kind.Station, 0f) > Score(Kind.Firm, 0.4f) && Score(Kind.Station, 0.3f) > Score(Kind.Sensitive, 0.3f) && Score(Kind.Sensitive, 0f) > 0f))
                Log.Error("HotspotSystem self-check failed: station must outrank firm and sensitive buildings");
        }
    }
}
