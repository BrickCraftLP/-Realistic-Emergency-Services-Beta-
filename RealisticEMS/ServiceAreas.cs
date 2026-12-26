using Colossal.Entities;
using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using Game;
using Game.Areas;
using Game.Common;
using Game.Prefabs;
using Game.Rendering;
using Game.Tools;
using Game.UI.InGame;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace RealisticEMS
{
    /// <summary>
    /// City drawn by the player, over any number of districts. Never give it District or OverlayDistrict: vanilla takes the
    /// last such area it finds at a point, so the city would randomly replace the real district or park there.
    /// </summary>
    public struct CityArea : IComponentData, ISerializable
    {
        private const int Format = 3; // written first, so later versions can add fields. 2: everything below
        public int m_Number;       // for "City 1", 0 = just drawn (CityAreaSystem)
        public bool m_Share;       // lends ambulances to cities that receive
        public bool m_Receive;     // takes ambulances and patients of cities that share
        public int m_Reserve;      // free ambulances that stay at home when lending
        public bool m_ShareHospitals; // ambulances of other cities may bring patients here
        public int m_Color;        // chosen color, rgb | CityColors.Chosen, 0 = the color its prefab came with
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter { writer.Write(Format); writer.Write(m_Number); writer.Write(m_Share); writer.Write(m_Receive); writer.Write(m_Reserve); writer.Write(m_ShareHospitals); writer.Write(m_Color); }
        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            this = default;
            reader.Read(out int format);
            if (format < 2) return;
            reader.Read(out m_Number); reader.Read(out m_Share); reader.Read(out m_Receive); reader.Read(out m_Reserve);
            if (format < 3) return;
            reader.Read(out m_ShareHospitals); reader.Read(out m_Color);
        }
    }

    /// <summary>
    /// Any color per city: a city with a color of its own gets one of the city prefabs to itself (or shares it with cities of the
    /// same color), and that prefab is repainted. The prefabs forget the paint between sessions, the city keeps it.
    /// ponytail: 31 different chosen colors at once; more prefabs if a map ever needs that.
    /// </summary>
    public static class CityColors
    {
        public const int Prefabs = 32, Chosen = 1 << 24;

        /// <summary>Prefab for a city that wants <paramref name="rgb"/>: one that has it already, else an unused one, else -1. 0 is the tool's.</summary>
        public static int Pick(IReadOnlyList<(int slot, int rgb)> others, int rgb)
        {
            foreach (var (slot, color) in others)
            {
                if (slot == 0 || color != rgb) continue;
                bool all = true;
                foreach (var o in others) all &= o.slot != slot || o.rgb == rgb;
                if (all) return slot;
            }
            for (int i = 1; i < Prefabs; i++)
            {
                bool used = false;
                foreach (var o in others) used |= o.slot == i;
                if (!used) return i;
            }
            return -1;
        }

        public static int Slot(EntityManager em, PrefabSystem prefabs, Entity city)
        {
            var prefab = em.GetComponentData<PrefabRef>(city).m_Prefab;
            for (int i = 0; i < ServiceAreaPrefabSystem.CityPrefabs.Count; i++)
                if (prefabs.TryGetEntity(ServiceAreaPrefabSystem.CityPrefabs[i], out var e) && e == prefab) return i;
            return -1;
        }

        /// <summary>Color of this city as rgb.</summary>
        public static int Of(EntityManager em, PrefabSystem prefabs, Entity city)
        {
            int c = em.GetComponentData<CityArea>(city).m_Color;
            if (c != 0) return c & 0xffffff;
            var defaults = ServiceAreaPrefabSystem.Colors;
            return int.Parse(defaults[math.max(0, Slot(em, prefabs, city)) % defaults.Length].Substring(1), System.Globalization.NumberStyles.HexNumber);
        }

        /// <summary>Gives the city's prefab the city's color, if it has another one.</summary>
        public static void Paint(EntityManager em, PrefabSystem prefabs, Entity city)
        {
            var prefab = em.GetComponentData<PrefabRef>(city).m_Prefab;
            if (!em.TryGetComponent(prefab, out Game.Prefabs.AreaColorData data)) return;
            int rgb = Of(em, prefabs, city);
            var fill = data.m_FillColor;
            if ((fill.r << 16 | fill.g << 8 | fill.b) == rgb) return;
            Color32 With(Color32 old) => new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, old.a);
            data.m_FillColor = With(data.m_FillColor);
            data.m_EdgeColor = With(data.m_EdgeColor);
            data.m_SelectionFillColor = With(data.m_SelectionFillColor);
            data.m_SelectionEdgeColor = With(data.m_SelectionEdgeColor);
            em.SetComponentData(prefab, data);
            em.AddComponent<BatchesUpdated>(city); // the game rebuilds the picture
        }

        public static void SelfCheck()
        {
            if (Pick(new (int, int)[0], 5) != 1 || Pick(new[] { (1, 7) }, 5) != 2 || Pick(new[] { (3, 5) }, 5) != 3
                || Pick(new[] { (0, 5) }, 5) != 1 || Pick(new[] { (1, 5), (1, 7) }, 5) != 2)
                Log.Error("self-check failed: city colors");
        }
    }

    /// <summary>Emergency service area drawn by the player. No District / OverlayDistrict either, see <see cref="CityArea"/>.</summary>
    public struct EmsArea : IComponentData, ISerializable
    {
        private const int Format = 2; // 2: m_Number
        public int m_Number; // for "Area 1", 0 = none yet (EmsAreas.All)
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter { writer.Write(Format); writer.Write(m_Number); }
        public void Deserialize<TReader>(TReader reader) where TReader : IReader { reader.Read(out int format); m_Number = 0; if (format >= 2) reader.Read(out m_Number); }
    }

    /// <summary>Area drawn with the vanilla area tool, on the layer parks use (OverlayDistrict), above the districts.</summary>
    public abstract class ServiceAreaPrefab : AreaPrefab
    {
        /// <summary>Type during validation only (<see cref="AreaOverlapSystem"/>). Not a vanilla type, and different for each kind.</summary>
        public abstract AreaType OverlapType { get; }
        protected abstract ComponentType Marker { get; }

        public override void GetPrefabComponents(HashSet<ComponentType> components)
        {
            base.GetPrefabComponents(components);
            components.Add(ComponentType.ReadWrite<DistrictData>()); // may cross water, like a district
            components.Add(ComponentType.ReadWrite<AreaGeometryData>());
        }

        public override void GetArchetypeComponents(HashSet<ComponentType> components)
        {
            base.GetArchetypeComponents(components);
            components.Add(ComponentType.ReadWrite<Geometry>());
            components.Add(Marker);
        }

        public override void Initialize(EntityManager entityManager, Entity entity)
        {
            base.Initialize(entityManager, entity);
            var g = entityManager.GetComponentData<AreaGeometryData>(entity);
            g.m_Type = AreaType.OverlayDistrict;
            entityManager.SetComponentData(entity, g);
        }
    }

    public class CityAreaPrefab : ServiceAreaPrefab
    {
        public override AreaType OverlapType => AreaType.Count;
        protected override ComponentType Marker => ComponentType.ReadWrite<CityArea>();
        public Color m_NameColor = Color.white, m_SelectedNameColor = new Color(0.5f, 0.75f, 1f, 1f);

        public override void GetPrefabComponents(HashSet<ComponentType> components)
        {
            base.GetPrefabComponents(components);
            components.Add(ComponentType.ReadWrite<AreaNameData>());
        }

        public override void GetArchetypeComponents(HashSet<ComponentType> components)
        {
            base.GetArchetypeComponents(components);
            components.Add(ComponentType.ReadWrite<LabelExtents>()); // name on the map, clickable
            components.Add(ComponentType.ReadWrite<LabelVertex>());
        }

        public override void Initialize(EntityManager entityManager, Entity entity)
        {
            base.Initialize(entityManager, entity);
            entityManager.SetComponentData(entity, new AreaNameData { m_Color = m_NameColor, m_SelectedColor = m_SelectedNameColor });
        }
    }

    public class EmsAreaPrefab : ServiceAreaPrefab
    {
        public override AreaType OverlapType => AreaType.Count + 1;
        protected override ComponentType Marker => ComponentType.ReadWrite<EmsArea>();
    }

    /// <summary>Adds both prefabs, next to the district tool. Always registered: a save with such areas needs them.</summary>
    public partial class ServiceAreaPrefabSystem : GameSystemBase
    {
        public const string CityName = "RealisticEMS_City", EmsName = "RealisticEMS_EmergencyServiceArea";
        public static readonly List<ServiceAreaPrefab> Prefabs = new List<ServiceAreaPrefab>();
        /// <summary>The game stores the color in the prefab, so there are several city prefabs, repainted as needed (<see cref="CityColors"/>).
        /// These are their colors before that. The first is the tool and is never repainted. Saves refer to them by name
        /// (CityName, CityName + "_1", ...): never remove one.</summary>
        public static readonly string[] Colors = { "#8c59e6", "#3b82f6", "#14b8a6", "#22c55e", "#eab308", "#f97316", "#ef4444", "#ec4899" };
        public static readonly List<CityAreaPrefab> CityPrefabs = new List<CityAreaPrefab>();
        private PrefabSystem m_PrefabSystem;
        private EntityQuery m_Config;
        private bool m_Done;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_PrefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            m_Config = GetEntityQuery(ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<AreasConfigurationData>());
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (m_Done || m_Config.IsEmptyIgnoreFilter) return;
            m_Done = true;
            using var configs = m_Config.ToEntityArray(Allocator.Temp);
            UIObject like = null;
            if (m_PrefabSystem.TryGetPrefab(configs[0], out AreasConfigurationPrefab config) && config.m_DefaultDistrictPrefab != null)
                config.m_DefaultDistrictPrefab.TryGet(out like);
            if (like == null || like.m_Group == null) Log.Error("service areas: the district tool has no toolbar group, the new tools will not show up");
            Prefabs.Clear(); CityPrefabs.Clear();
            var district = like?.prefab as DistrictPrefab;
            for (int i = 0; i < CityColors.Prefabs; i++)
            {
                ColorUtility.TryParseHtmlString(Colors[i % Colors.Length], out var color);
                CityPrefabs.Add(Add<CityAreaPrefab>(i == 0 ? CityName : CityName + "_" + i, "CityArea.svg", color, like, i == 0 ? 1 : 0, district));
            }
            Add<EmsAreaPrefab>(EmsName, "EmsArea.svg", new Color(0.9f, 0.25f, 0.2f), like, Mod.EmsAreaTool ? 2 : 0, district);
        }

        /// <summary><paramref name="after"/>: place in the toolbar behind the district tool, 0 = no button.</summary>
        private T Add<T>(string name, string icon, Color color, UIObject like, int after, DistrictPrefab district) where T : ServiceAreaPrefab
        {
            var prefab = ScriptableObject.CreateInstance<T>();
            prefab.name = name;
            // As see-through as a district: vanilla draws finished areas weaker than their prefab says.
            Color Alpha(float a) => new Color(color.r, color.g, color.b, a);
            prefab.m_Color = Alpha(district != null ? district.m_Color.a : 0.5f);
            prefab.m_EdgeColor = Alpha(district != null ? district.m_EdgeColor.a : 1f);
            prefab.m_SelectionColor = Alpha(district != null ? district.m_SelectionColor.a : 0.7f);
            prefab.m_SelectionEdgeColor = Alpha(district != null ? district.m_SelectionEdgeColor.a : 1f);
            if (prefab is CityAreaPrefab city && district != null) { city.m_NameColor = district.m_NameColor; city.m_SelectedNameColor = district.m_SelectedNameColor; }
            if (after > 0)
            {
                var item = prefab.AddComponent<UIObject>();
                item.m_Group = like?.m_Group;
                item.m_Priority = (like?.m_Priority ?? 0) + after;
                item.m_Icon = ModIcons.Url(icon) ?? like?.m_Icon;
            }
            Log.Info($"AddPrefab({name}) = {m_PrefabSystem.AddPrefab(prefab)}, button={after > 0}, fill alpha={prefab.m_Color.a:0.00}");
            Prefabs.Add(prefab);
            return prefab;
        }
    }

    /// <summary>
    /// Areas of one type must not overlap (ValidationHelpers), and parks share our type. So for the validation only, while an
    /// area is drawn, each of our prefabs has a type of its own: cities cross parks and service areas, but not other cities.
    /// Setting component data waits for the validation jobs that read it.
    /// </summary>
    public partial class AreaOverlapSystem : GameSystemBase
    {
        internal static bool Swapped;
        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (!(World.GetOrCreateSystemManaged<ToolSystem>().activeTool is AreaToolSystem)) return;
            Swapped = true;
            SetTypes(World, true);
        }

        internal static void SetTypes(World world, bool own)
        {
            var prefabs = world.GetOrCreateSystemManaged<PrefabSystem>();
            foreach (var p in ServiceAreaPrefabSystem.Prefabs)
            {
                if (!prefabs.TryGetEntity(p, out var e) || !world.EntityManager.TryGetComponent(e, out AreaGeometryData g)) continue;
                g.m_Type = own ? p.OverlapType : AreaType.OverlayDistrict;
                world.EntityManager.SetComponentData(e, g);
            }
        }
    }

    /// <summary>Right after the validation, the same frame: nothing else (area tool, raycast, saving) sees the other type.</summary>
    public partial class AreaOverlapRestoreSystem : GameSystemBase
    {
        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (!AreaOverlapSystem.Swapped) return;
            AreaOverlapSystem.SetTypes(World, false);
            AreaOverlapSystem.Swapped = false;
        }
    }

    /// <summary>
    /// The area tool grabs corners of every area with the type it draws: with the city tool that would move a park's corner.
    /// HiddenIngame keeps the other prefabs of this layer out of its reach. They are drawn again once the tool is put away.
    /// </summary>
    public partial class AreaPickSystem : GameSystemBase
    {
        private ToolSystem m_Tools;
        private AreaToolSystem m_AreaTool;
        private PrefabSystem m_PrefabSystem;
        private EntityQuery m_Prefabs, m_Placed;
        private Entity m_Drawn;
        private bool m_Known; // false: flags unknown, e.g. a city was loaded

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Tools = World.GetOrCreateSystemManaged<ToolSystem>();
            m_AreaTool = World.GetOrCreateSystemManaged<AreaToolSystem>();
            m_PrefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            m_Prefabs = GetEntityQuery(ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadWrite<AreaGeometryData>());
            m_Placed = GetEntityQuery(ComponentType.ReadOnly<Area>(), ComponentType.ReadOnly<OverlayDistrict>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        }

        protected override void OnGamePreload(Purpose purpose, GameMode mode) { base.OnGamePreload(purpose, mode); m_Known = false; }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            var drawn = Entity.Null; // prefab being drawn on the overlay layer
            if (m_Tools.activeTool == m_AreaTool && m_AreaTool.prefab != null && m_PrefabSystem.TryGetEntity(m_AreaTool.prefab, out var e)
                && EntityManager.TryGetComponent(e, out AreaGeometryData d) && d.m_Type == AreaType.OverlayDistrict) drawn = e;
            if (m_Known && drawn == m_Drawn) return;
            m_Known = true;
            m_Drawn = drawn;
            bool shown = false;
            bool city = m_AreaTool.prefab is CityAreaPrefab; // cities of every color belong to the one city tool
            var cities = new HashSet<Entity>();
            foreach (var c in ServiceAreaPrefabSystem.CityPrefabs) if (m_PrefabSystem.TryGetEntity(c, out var ce)) cities.Add(ce);
            using var prefabs = m_Prefabs.ToEntityArray(Allocator.Temp);
            foreach (var p in prefabs)
            {
                var g = EntityManager.GetComponentData<AreaGeometryData>(p);
                if (g.m_Type != AreaType.OverlayDistrict) continue;
                bool hide = drawn != Entity.Null && p != drawn && !(city && cities.Contains(p));
                if ((g.m_Flags & GeometryFlags.HiddenIngame) != 0 == hide) continue;
                g.m_Flags ^= GeometryFlags.HiddenIngame;
                EntityManager.SetComponentData(p, g);
                shown |= !hide;
            }
            if (shown && !m_Placed.IsEmptyIgnoreFilter) EntityManager.AddComponent<BatchesUpdated>(m_Placed); // parks: rebuild the picture without the flag
        }
    }

    /// <summary>
    /// Makes cities work like districts. Vanilla fills, labels and raycasts only District and OverlayDistrict areas, which a city must
    /// not be (<see cref="CityArea"/>), so its queries are replaced by ones that also find cities. They ask for the label buffers:
    /// vanilla reads them without checking. Also sets up new cities and those of older saves.
    /// ponytail: private fields of AreaBufferSystem and RaycastSystem; if a game update renames them, ServiceAreaOverlaySystem draws outlines instead.
    /// </summary>
    public partial class CityAreaSystem : GameSystemBase
    {
        /// <summary>Vanilla draws the cities.</summary>
        public static bool Drawn { get; private set; }
        private bool m_Tried;
        private EntityQuery m_NoLabel, m_Cities;
        private SelectedInfoUISystem m_Selected;
        private Game.UI.NameSystem m_Names;
        private PrefabSystem m_PrefabSystem;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Selected = World.GetOrCreateSystemManaged<SelectedInfoUISystem>();
            m_Names = World.GetOrCreateSystemManaged<Game.UI.NameSystem>();
            m_PrefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            m_NoLabel = GetEntityQuery(ComponentType.ReadOnly<CityArea>(), ComponentType.Exclude<LabelVertex>(), ComponentType.Exclude<Deleted>());
            m_Cities = GetEntityQuery(ComponentType.ReadWrite<CityArea>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (!m_Tried)
            {
                m_Tried = true;
                try { Install(); Drawn = true; }
                catch (System.Exception ex) { Log.Error(ex, "cities: the game cannot draw them like districts, outlines only"); }
            }
            if (!m_NoLabel.IsEmptyIgnoreFilter)
            {
                using var old = m_NoLabel.ToEntityArray(Allocator.Temp);
                foreach (var e in old) { EntityManager.AddBuffer<LabelVertex>(e); if (!EntityManager.HasBuffer<LabelExtents>(e)) EntityManager.AddBuffer<LabelExtents>(e); EntityManager.AddComponent<BatchesUpdated>(e); }
            }
            if (!m_Cities.IsEmptyIgnoreFilter)
            {
                using var cities = m_Cities.ToEntityArray(Allocator.Temp);
                int last = 0;
                foreach (var e in cities) last = Mathf.Max(last, EntityManager.GetComponentData<CityArea>(e).m_Number);
                foreach (var e in cities)
                {
                    var c = EntityManager.GetComponentData<CityArea>(e);
                    CityColors.Paint(EntityManager, m_PrefabSystem, e);
                    if (c.m_Number != 0 && EntityManager.HasComponent<Game.UI.CustomName>(e)) continue; // the component arrives a frame after the name
                    int number = c.m_Number != 0 ? c.m_Number : ++last;
                    m_Names.SetCustomName(e, m_Names.TryGetCustomName(e, out var name) ? name : Mod.T("Stadt", "City") + " " + number);
                    c.m_Number = number;
                    EntityManager.SetComponentData(e, c);
                }
            }
            // The district picker takes any area under the cursor for a district. With a city in its list a station would serve nobody.
            var s = m_Selected.selectedEntity;
            if (s != Entity.Null && EntityManager.HasBuffer<ServiceDistrict>(s))
            {
                var districts = EntityManager.GetBuffer<ServiceDistrict>(s);
                for (int i = districts.Length - 1; i >= 0; i--)
                    if (EntityManager.HasComponent<CityArea>(districts[i].m_District) || EntityManager.HasComponent<EmsArea>(districts[i].m_District)) districts.RemoveAt(i);
            }
        }

        private void Install()
        {
            const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
            var create = typeof(ComponentSystemBase).GetMethod("GetEntityQuery", Private, null, new[] { typeof(EntityQueryDesc[]) }, null);
            EntityQuery Query(GameSystemBase owner, params EntityQueryDesc[] desc) => (EntityQuery)create.Invoke(owner, new object[] { desc });
            ComponentType[] Types(params ComponentType[] t) => t;
            ComponentType area = ComponentType.ReadOnly<Area>(), node = ComponentType.ReadOnly<Game.Areas.Node>(), triangle = ComponentType.ReadOnly<Triangle>(),
                vertex = ComponentType.ReadOnly<LabelVertex>(), extents = ComponentType.ReadOnly<LabelExtents>(), park = ComponentType.ReadOnly<OverlayDistrict>(),
                city = ComponentType.ReadOnly<CityArea>(), deleted = ComponentType.ReadOnly<Deleted>();
            var changed = Types(ComponentType.ReadOnly<Updated>(), ComponentType.ReadOnly<BatchesUpdated>(), deleted);

            var buffer = World.GetOrCreateSystemManaged<AreaBufferSystem>();
            var raycast = World.GetOrCreateSystemManaged<RaycastSystem>();
            var layer = ((System.Array)typeof(AreaBufferSystem).GetField("m_AreaTypeData", Private).GetValue(buffer)).GetValue((int)AreaType.OverlayDistrict);
            var updated = layer.GetType().GetField("m_UpdatedQuery");
            var all = layer.GetType().GetField("m_AreaQuery");
            var label = typeof(RaycastSystem).GetField("m_LabelQuery", Private);
            if (updated == null || all == null || label == null) throw new System.MissingFieldException("area queries");

            var updatedQuery = Query(buffer, new EntityQueryDesc { All = Types(area, park, node, triangle), Any = changed },
                new EntityQueryDesc { All = Types(area, city, node, triangle, vertex, extents), Any = changed });
            var allQuery = Query(buffer, new EntityQueryDesc { All = Types(area, park, node, triangle), None = Types(deleted) },
                new EntityQueryDesc { All = Types(area, city, node, triangle, vertex, extents), None = Types(deleted) });
            var labelQuery = Query(raycast,
                new EntityQueryDesc { Any = Types(ComponentType.ReadOnly<District>(), park), None = Types(deleted, ComponentType.ReadOnly<Temp>()) },
                new EntityQueryDesc { All = Types(city, ComponentType.ReadOnly<Geometry>(), extents), None = Types(deleted, ComponentType.ReadOnly<Temp>()) });
            updated.SetValue(layer, updatedQuery);
            all.SetValue(layer, allQuery);
            label.SetValue(raycast, labelQuery);
            if (!m_Cities.IsEmptyIgnoreFilter) EntityManager.AddComponent<BatchesUpdated>(m_Cities);
            Log.Info("cities: drawn by the game like districts");
        }
    }

    /// <summary>Outlines of cities and service areas: all of them while one is drawn, else only the selected one. Only while the game does
    /// not draw them itself (<see cref="CityAreaSystem"/>); always for service areas.</summary>
    public partial class ServiceAreaOverlaySystem : GameSystemBase
    {
        private const float Width = 10f;
        private OverlayRenderSystem m_Overlay;
        private SelectedInfoUISystem m_Selected;
        private ToolSystem m_Tools;
        private AreaToolSystem m_AreaTool;
        private EntityQuery m_Areas, m_Placed;
        private int m_Count = -1;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Overlay = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            m_Selected = World.GetOrCreateSystemManaged<SelectedInfoUISystem>();
            m_Tools = World.GetOrCreateSystemManaged<ToolSystem>();
            m_AreaTool = World.GetOrCreateSystemManaged<AreaToolSystem>();
            // Hidden = original of an area being edited; its Temp copy is drawn instead.
            m_Areas = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Area>(), ComponentType.ReadOnly<Game.Areas.Node>(), ComponentType.ReadOnly<PrefabRef>() },
                Any = new[] { ComponentType.ReadOnly<CityArea>(), ComponentType.ReadOnly<EmsArea>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Hidden>() },
            });
            m_Placed = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Area>() },
                Any = new[] { ComponentType.ReadOnly<CityArea>(), ComponentType.ReadOnly<EmsArea>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() },
            });
        }

        protected override void OnGamePreload(Purpose purpose, GameMode mode) { base.OnGamePreload(purpose, mode); m_Count = -1; }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            int count = m_Placed.CalculateEntityCount();
            if (count != m_Count) { if (count > 0 || m_Count > 0) Log.Info($"service areas in this city: {count}"); m_Count = count; }

            if (CityAreaSystem.Drawn && !Mod.EmsAreaTool) return;
            var em = EntityManager;
            bool all = m_Tools.activeTool == m_AreaTool && m_AreaTool.prefab is ServiceAreaPrefab;
            var selected = m_Selected.selectedEntity;
            if (!all && (selected == Entity.Null || !em.HasComponent<CityArea>(selected) && !em.HasComponent<EmsArea>(selected)) || m_Areas.IsEmptyIgnoreFilter) return;

            var buffer = m_Overlay.GetBuffer(out var deps);
            deps.Complete();
            using var areas = m_Areas.ToEntityArray(Allocator.Temp);
            foreach (var e in areas)
            {
                if (em.HasComponent<CityArea>(e) ? CityAreaSystem.Drawn : !Mod.EmsAreaTool) continue;
                if (!all && e != selected || em.TryGetComponent(e, out Temp t) && (t.m_Flags & TempFlags.Delete) != 0) continue;
                if (!em.TryGetComponent(em.GetComponentData<PrefabRef>(e).m_Prefab, out Game.Prefabs.AreaColorData c)) continue;
                Color edge = c.m_EdgeColor, soft = new Color(edge.r, edge.g, edge.b, 0.35f);
                var nodes = em.GetBuffer<Game.Areas.Node>(e, true);
                bool closed = (em.GetComponentData<Area>(e).m_Flags & AreaFlags.Complete) != 0;
                for (int i = 0; i < (closed ? nodes.Length : nodes.Length - 1); i++)
                    buffer.DrawLine(edge, soft, Width * 0.25f, OverlayRenderSystem.StyleFlags.Projected,
                        new Line3.Segment(nodes[i].m_Position, nodes[(i + 1) % nodes.Length].m_Position), Width, new float2(1f, 1f));
                if (all)
                    for (int i = 0; i < nodes.Length; i++)
                        buffer.DrawCircle(edge, Color.white, Width * 0.25f, OverlayRenderSystem.StyleFlags.Projected, new float2(0f, 1f), nodes[i].m_Position, Width * 1.6f);
            }
            m_Overlay.AddBufferWriter(default);
        }
    }

    /// <summary>Icons that ship inside the DLL (Icons\*.svg), served to the UI as coui://ems-icons/name.</summary>
    internal static class ModIcons
    {
        private const string Host = "ems-icons";
        private static bool s_Served;

        /// <summary>Address of the icon, null if it could not be written.</summary>
        public static string Url(string name)
        {
            try
            {
                var dir = Path.Combine(Application.persistentDataPath, "ModsData", "RealisticEMS", "icons");
                Directory.CreateDirectory(dir);
                using (var stream = typeof(ModIcons).Assembly.GetManifestResourceStream("RealisticEMS.Icons." + name))
                {
                    if (stream == null) { Log.Error($"icon {name} is missing in the DLL"); return null; }
                    using var file = File.Create(Path.Combine(dir, name));
                    stream.CopyTo(file);
                }
                if (!s_Served) { Colossal.UI.UIManager.defaultUISystem.AddHostLocation(Host, dir, false, 0); s_Served = true; }
                return "coui://" + Host + "/" + name;
            }
            catch (System.Exception ex) { Log.Error($"icon {name}: {ex.Message}"); return null; }
        }
    }
}
