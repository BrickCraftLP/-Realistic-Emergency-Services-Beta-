using Colossal.Entities;
using Colossal.Serialization.Entities;
using Colossal.UI.Binding;
using Game.UI.InGame;
using System.Collections.Generic;
using System.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace RealisticEMS
{
    /// <summary>
    /// Player-set station callsign (1-MaxLen of A-Z/0-9/-). Saved as a marker + string; old saves stored 4 ASCII bytes packed
    /// in a uint (never equal to the marker), which Deserialize still reads.
    /// </summary>
    public struct StationCallsign : IComponentData, ISerializable
    {
        public const int MaxLen = 10;
        private const uint Marker = 0xFFFFFFFF;
        public Unity.Collections.FixedString32Bytes m_Name;

        public static bool TryParse(string s, out StationCallsign result)
        {
            result = default;
            s = (s ?? "").Trim().ToUpperInvariant();
            if (s.Length == 0 || s.Length > MaxLen || !s.All(c => (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-')) return false;
            result.m_Name = s;
            return true;
        }

        public override string ToString() => m_Name.ToString();

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter { writer.Write(Marker); writer.Write(m_Name.ToString()); }
        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            reader.Read(out uint v);
            if (v == Marker) { reader.Read(out string s); m_Name = s ?? ""; return; }
            var chars = new List<char>();
            for (int i = 0; i < 4; i++) { var c = (char)((v >> (8 * i)) & 0xFF); if (c != 0) chars.Add(c); }
            m_Name = new string(chars.ToArray());
        }
    }

    /// <summary>Player-set call sign of one vehicle (Operations page); overrides the automatic "RTW 1-01" style name. Saved with the city.</summary>
    public struct UnitCallsign : IComponentData, ISerializable
    {
        public Unity.Collections.FixedString32Bytes m_Name;
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter => writer.Write(m_Name.ToString());
        public void Deserialize<TReader>(TReader reader) where TReader : IReader { reader.Read(out string s); m_Name = s ?? ""; }
    }

    /// <summary>Separate callsign for the ambulances of a fire station (same format as StationCallsign). Own component so old saves stay valid.</summary>
    public struct AmbulanceCallsign : IComponentData, ISerializable
    {
        public StationCallsign m_Sign;
        public override string ToString() => m_Sign.ToString();
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter => m_Sign.Serialize(writer);
        public void Deserialize<TReader>(TReader reader) where TReader : IReader => m_Sign.Deserialize(reader);
    }

    /// <summary>
    /// Building-panel section for hospitals, ambulance depots, police and fire stations: edit the station callsign.
    /// Vehicles of the station are then named "RTW {callsign}-01" etc. Empty input clears it (back to the number).
    /// Fire stations (with Setting.FireStationAmbulances) and depots also get the ambulance slider (StationFleetSystem);
    /// hospitals get bed and doctor car sliders, police stations a patrol car slider (StationCaps).
    /// Rendered by UI/src/mods/station-section.tsx.
    /// </summary>
    public partial class StationCallsignSection : InfoSectionBase
    {
        protected override string group => nameof(StationCallsignSection);
        private string m_Callsign = "", m_AmbCallsign = "";
        private int m_Slots, m_Ambulances; // m_Slots 0 = no slider
        private int m_Livery;
        private bool m_Fire, m_NawOk, m_Volunteer;
        private int m_Naw;

        public static void Install(World world, List<ISectionSource> sections) =>
            sections.Insert(0, world.GetOrCreateSystemManaged<StationCallsignSection>());

        public static bool IsStation(EntityManager em, Entity e) =>
            em.HasComponent<Game.Buildings.Hospital>(e) || em.HasComponent<Game.Buildings.PoliceStation>(e) || em.HasComponent<Game.Buildings.FireStation>(e);

        /// <summary>Ambulance callsign of a fire station, else the station callsign, else null.</summary>
        public static string AmbulanceOf(EntityManager em, Entity station) =>
            em.TryGetComponent<AmbulanceCallsign>(station, out var c) ? c.ToString() : Of(em, station);

        /// <summary>The station's callsign, or null if none set.</summary>
        public static string Of(EntityManager em, Entity station) =>
            em.TryGetComponent<StationCallsign>(station, out var c) ? c.ToString() : null;

        protected override void OnCreate()
        {
            base.OnCreate();
            AddBinding(new TriggerBinding<string>(group, "set", Set));
            AddBinding(new TriggerBinding<string>(group, "setAmb", SetAmb));
            AddBinding(new TriggerBinding<int>(group, "setAmbulances", SetAmbulances));
            AddBinding(new TriggerBinding<int>(group, "setLivery", SetLivery));
            AddBinding(new TriggerBinding<bool>(group, "setVolunteer", SetVolunteer));
            AddBinding(new TriggerBinding<int>(group, "setNaw", SetNaw));
            AddBinding(new TriggerBinding<int>(group, "setBeds", v => SetCap(v, BedMax, 0)));
            AddBinding(new TriggerBinding<int>(group, "setNef", v => SetCap(v, NefMax, 1)));
            AddBinding(new TriggerBinding<int>(group, "setCars", v => SetCap(v, CarMax, 2)));
            AddBinding(new TriggerBinding<string>(group, "setModelAmb", v => SetModel(0, v)));
            AddBinding(new TriggerBinding<string>(group, "setModelEng", v => SetModel(1, v)));
            AddBinding(new TriggerBinding<string>(group, "setModelPol", v => SetModel(2, v)));
            AddBinding(new TriggerBinding(group, "heliCritical", HeliCritical));
            AddBinding(new TriggerBinding(group, "generate", () =>
            {
                var e = selectedEntity;
                if (!EntityManager.Exists(e) || !IsStation(EntityManager, e)) return;
                World.GetOrCreateSystemManaged<UnitNamingSystem>().GenerateFor(e);
                RequestUpdate();
            }));
            AddBinding(new TriggerBinding(group, "generateAll", () => { World.GetOrCreateSystemManaged<UnitNamingSystem>().RenameAll(); RequestUpdate(); }));
        }

        // Debug: one patient of this hospital critical -> rescue helicopter transfer (HelicopterSystem.DebugCriticalTransfer).
        private bool m_HeliDebug;
        private string m_HeliStatus = "";
        private Entity m_HeliStatusFor;

        private void HeliCritical()
        {
            var e = selectedEntity;
            if (!DispatchUISystem.DebugUnlocked || !EntityManager.Exists(e) || !IsHospital(e)) return;
            m_HeliStatus = World.GetOrCreateSystemManaged<HelicopterSystem>().DebugCriticalTransfer(e);
            m_HeliStatusFor = e;
            Log.Info($"debug: heli test hospital={e.Index}: {m_HeliStatus}");
            RequestUpdate();
        }

        private void SetAmbulances(int value)
        {
            var e = selectedEntity;
            int slots = EntityManager.Exists(e) ? Slots(e) : 0;
            if (slots == 0) return;
            EntityManager.AddComponentData(e, new StationFleet { m_Ambulances = math.clamp(value, 0, slots) });
            RequestUpdate();
        }

        // Hospital (has patients): bed + doctor car sliders; police station: patrol car slider. Max 0 = no slider.
        private bool IsHospital(Entity e) => EntityManager.HasComponent<Game.Buildings.Hospital>(e) && EntityManager.HasBuffer<Game.Buildings.Patient>(e);
        private int BedMax(Entity e) => IsHospital(e) ? StationFleetSystem.BedMax(EntityManager, e) : 0;
        private int NefMax(Entity e) => IsHospital(e) && Mod.Setting.EnableNef && BedMax(e) > 0 ? StationFleetSystem.NefMax : 0;
        private int CarMax(Entity e) => EntityManager.HasComponent<Game.Buildings.PoliceStation>(e) ? StationFleetSystem.CarSlots(EntityManager, e) : 0;

        private void SetCap(int value, System.Func<Entity, int> max, int field)
        {
            var e = selectedEntity;
            int m = EntityManager.Exists(e) ? max(e) : 0;
            if (m <= 0) return;
            var c = EntityManager.TryGetComponent(e, out StationCaps old) ? old : StationCaps.Unset;
            value = math.clamp(value, 0, m);
            if (field == 0) c.m_Beds = value; else if (field == 1) c.m_Nef = value; else c.m_Cars = value;
            EntityManager.AddComponentData(e, c);
            RequestUpdate();
        }

        private int Cap(Entity e, int max, int field)
        {
            if (max <= 0) return 0;
            int v = EntityManager.TryGetComponent(e, out StationCaps c) ? (field == 0 ? c.m_Beds : field == 1 ? c.m_Nef : c.m_Cars) : -1;
            return v >= 0 ? math.min(v, max) : field == 0 ? math.min(StationFleetSystem.BedSlots(EntityManager, e), max) : field == 1 ? math.min(Mod.Setting.NefPerHospital, max) : max;
        }

        /// <summary>NAW mode for the ambulance station / fire stations (1), NEF for fire stations (2), 0 = off. German only.</summary>
        private bool CanNaw(Entity e) => Mod.German && EntityManager.Exists(e)
            && (EntityManager.HasComponent<Game.Buildings.FireStation>(e) ? Mod.Setting.FireStationAmbulances : Slots(e) == 1);

        private void SetNaw(int mode)
        {
            var e = selectedEntity;
            if (!CanNaw(e)) return;
            if (mode == 2 && !(EntityManager.HasComponent<Game.Buildings.FireStation>(e) && Mod.Setting.EnableNef)) mode = 0;
            if (mode == 1 || mode == 2) EntityManager.AddComponentData(e, new StationNaw { m_Mode = (byte)mode });
            else EntityManager.RemoveComponent<StationNaw>(e);
            RequestUpdate();
        }

        // Vehicle models per station (StationModelSystem): 0 = ambulance (hospitals, depots, fire stations with ambulances), 1 = fire engine, 2 = patrol car.
        private readonly string[] m_Model = { "", "", "" };
        private readonly IReadOnlyList<string>[] m_Models = { new string[0], new string[0], new string[0] };

        private bool ModelKind(Entity e, int kind) => kind == 0
            ? EntityManager.HasComponent<Game.Buildings.Hospital>(e) && EntityManager.TryGetComponent(EntityManager.GetComponentData<Game.Prefabs.PrefabRef>(e).m_Prefab, out Game.Prefabs.HospitalData h) && h.m_AmbulanceCapacity > 0
            : kind == 1 ? EntityManager.HasComponent<Game.Buildings.FireStation>(e) : EntityManager.HasComponent<Game.Buildings.PoliceStation>(e);

        private void SetModel(int kind, string name)
        {
            var e = selectedEntity;
            if (!EntityManager.Exists(e) || !IsStation(EntityManager, e) || !ModelKind(e, kind)) return;
            // ponytail: StationModelSystem source is missing, so picking a model does nothing for now
            RequestUpdate();
        }

        /// <summary>0 = off, 1 = fire brigade red (fire stations only), 2 = Vienna.</summary>
        private void SetLivery(int mode)
        {
            var e = selectedEntity;
            if (!EntityManager.Exists(e) || Slots(e) <= 0 && NefMax(e) <= 0) return;
            if (mode == 1 && !EntityManager.HasComponent<Game.Buildings.FireStation>(e)) mode = 0;
            if (mode == 1 || mode == 2) EntityManager.AddComponentData(e, new FireLivery { m_On = (byte)mode });
            else EntityManager.RemoveComponent<FireLivery>(e);
            RequestUpdate();
        }

        private void SetVolunteer(bool on)
        {
            var e = selectedEntity;
            if (!EntityManager.Exists(e) || !EntityManager.HasComponent<Game.Buildings.FireStation>(e)) return;
            if (on) EntityManager.AddComponentData(e, new VolunteerStation { m_On = 1 });
            else EntityManager.RemoveComponent<VolunteerStation>(e);
            RequestUpdate();
        }

        /// <summary>Slider size: fire engine slots of a fire station (when it has ambulances), ambulance slots of a depot, else 0.</summary>
        private int Slots(Entity e)
        {
            var em = EntityManager;
            bool fire = em.HasComponent<Game.Buildings.FireStation>(e);
            if (fire ? !Mod.Setting.FireStationAmbulances : !em.HasComponent<Game.Buildings.Hospital>(e) || em.HasBuffer<Game.Buildings.Patient>(e)) return 0;
            return StationFleetSystem.Slots(em, e);
        }

        private void Set(string value)
        {
            var e = selectedEntity;
            if (!EntityManager.Exists(e) || !IsStation(EntityManager, e)) return;
            if (string.IsNullOrWhiteSpace(value)) { if (EntityManager.HasComponent<StationCallsign>(e)) EntityManager.RemoveComponent<StationCallsign>(e); }
            else if (StationCallsign.TryParse(value, out var sign) && !World.GetOrCreateSystemManaged<UnitNamingSystem>().Taken(value, e)) EntityManager.AddComponentData(e, sign);
            else return; // UI already restricts input; ignore anything else
            UnitNamingSystem.RenameStation(e);
            RequestUpdate();
        }

        private void SetAmb(string value)
        {
            var e = selectedEntity;
            if (!EntityManager.Exists(e) || !EntityManager.HasComponent<Game.Buildings.FireStation>(e)) return;
            if (string.IsNullOrWhiteSpace(value)) { if (EntityManager.HasComponent<AmbulanceCallsign>(e)) EntityManager.RemoveComponent<AmbulanceCallsign>(e); }
            else if (StationCallsign.TryParse(value, out var sign)) EntityManager.AddComponentData(e, new AmbulanceCallsign { m_Sign = sign });
            else return;
            UnitNamingSystem.RenameStation(e);
            RequestUpdate();
        }

        private int m_BedMax, m_Beds, m_NefMax, m_Nef, m_CarMax, m_Cars;

        protected override void Reset() { for (int k = 0; k < 3; k++) { m_Model[k] = ""; m_Models[k] = new string[0]; } m_Callsign = m_AmbCallsign = ""; m_Slots = m_Ambulances = m_BedMax = m_Beds = m_NefMax = m_Nef = m_CarMax = m_Cars = 0; m_Fire = m_Volunteer = false; m_Livery = 0; }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            visible = IsStation(EntityManager, selectedEntity);
            if (!visible) return;
            m_Callsign = Of(EntityManager, selectedEntity) ?? "";
            m_AmbCallsign = EntityManager.TryGetComponent<AmbulanceCallsign>(selectedEntity, out var ac) ? ac.ToString() : "";
            m_Slots = Slots(selectedEntity);
            m_Fire = EntityManager.HasComponent<Game.Buildings.FireStation>(selectedEntity);
            m_Livery = EntityManager.TryGetComponent(selectedEntity, out FireLivery fl) ? (fl.m_On == 2 ? 2 : 1) : 0;
            m_Volunteer = EntityManager.HasComponent<VolunteerStation>(selectedEntity);
            m_NawOk = CanNaw(selectedEntity); m_Naw = StationFleetSystem.Mode(EntityManager, selectedEntity);
            m_Ambulances = m_Slots > 0 ? StationFleetSystem.Ambulances(EntityManager, selectedEntity, m_Slots) : 0;
            var e = selectedEntity;
            m_BedMax = BedMax(e); m_Beds = Cap(e, m_BedMax, 0);
            m_NefMax = NefMax(e); m_Nef = Cap(e, m_NefMax, 1);
            m_CarMax = CarMax(e); m_Cars = Cap(e, m_CarMax, 2);
            for (int k = 0; k < 3; k++) { m_Models[k] = new string[0]; m_Model[k] = ""; } // model picker off, see SetModel
            m_HeliDebug = DispatchUISystem.DebugUnlocked && Mod.Setting.EnableHelicopter && IsHospital(e) && BedMax(e) > 0;
            if (m_HeliStatusFor != e) m_HeliStatus = ""; // status belongs to the hospital it was pressed on
        }

        protected override void OnProcess() { }

        public override void OnWriteProperties(IJsonWriter w)
        {
            w.PropertyName("callsign"); w.Write(m_Callsign);
            w.PropertyName("ambCallsign"); w.Write(m_AmbCallsign);
            w.PropertyName("slots"); w.Write(m_Slots);
            w.PropertyName("ambulances"); w.Write(m_Ambulances);
            w.PropertyName("fire"); w.Write(m_Fire);
            w.PropertyName("livery"); w.Write(m_Livery);
            w.PropertyName("volunteer"); w.Write(m_Volunteer);
            w.PropertyName("volunteerCut"); w.Write(m_Volunteer ? StationFleetSystem.UpkeepCutPercent(EntityManager, selectedEntity) : 0);
            w.PropertyName("ambCost"); w.Write(m_Volunteer ? StationFleetSystem.AmbulanceCostPercent(EntityManager, selectedEntity) : 0);
            w.PropertyName("nawOk"); w.Write(m_NawOk);
            w.PropertyName("naw"); w.Write(m_Naw);
            w.PropertyName("nefOk"); w.Write(m_Fire && Mod.Setting.EnableNef);
            w.PropertyName("bedMax"); w.Write(m_BedMax);
            w.PropertyName("beds"); w.Write(m_Beds);
            w.PropertyName("nefMax"); w.Write(m_NefMax);
            w.PropertyName("nef"); w.Write(m_Nef);
            w.PropertyName("carMax"); w.Write(m_CarMax);
            w.PropertyName("cars"); w.Write(m_Cars);
            foreach (var (k, key) in new[] { (0, "Amb"), (1, "Eng"), (2, "Pol") })
            {
                w.PropertyName("model" + key); w.Write(m_Model[k]);
                w.PropertyName("opts" + key); w.ArrayBegin(m_Models[k].Count);
                foreach (var n in m_Models[k]) w.Write(n);
                w.ArrayEnd();
            }
            w.PropertyName("heliDebug"); w.Write(m_HeliDebug);
            w.PropertyName("heliStatus"); w.Write(m_HeliStatus);
        }
    }
}
