using Colossal.Entities;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Tools;
using Game.UI;
using Game.Vehicles;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Entities;

namespace RealisticEMS
{
    /// <summary>
    /// Gives every ambulance a callsign "RTW {station}-{nn}" and, while on a call, appends the call's AMPDS code.
    /// Police cars get "POL {station}-{nn}", fire engines "Engine {station}", "Engine {station}-2" (callsign only, no code).
    /// Fire stations are numbered automatically (lowest free number, saved as StationCallsign).
    /// {station} = the player-set StationCallsign of the owning building, else its number (numbered per vehicle type).
    /// Shown via the vanilla custom-name mechanism, so it appears as the title of the vehicle info panel.
    /// The code is fixed when the ambulance gets a new patient (assigned at call-taking, like a real dispatch centre).
    /// </summary>
    public partial class UnitNamingSystem : GameSystemBase
    {
        private EntityQuery m_Query, m_Police, m_Fire, m_Stations, m_FireDistricts;
        private static readonly HashSet<Entity> s_Renamed = new HashSet<Entity>();

        /// <summary>Station callsign changed: its vehicles get new callsigns on the next update.</summary>
        public static void RenameStation(Entity station) => s_Renamed.Add(station);
        private static readonly HashSet<Entity> s_RenamedUnits = new HashSet<Entity>();
        /// <summary>Vehicle got (or lost) a UnitCallsign: recompute its name on the next update.</summary>
        public static void RenameUnit(Entity vehicle) => s_RenamedUnits.Add(vehicle);
        /// <summary>Player-set call sign of the vehicle, else null.</summary>
        private string Custom(Entity e) => EntityManager.TryGetComponent<UnitCallsign>(e, out var u) && u.m_Name.Length > 0 ? u.m_Name.ToString() : null;
        private NameSystem m_NameSystem;
        private readonly Dictionary<Entity, string> m_Callsign = new Dictionary<Entity, string>();
        private readonly Dictionary<Entity, (Entity patient, AmpdsCode code)> m_Call = new Dictionary<Entity, (Entity, AmpdsCode)>();
        private readonly Dictionary<Entity, string> m_ShownName = new Dictionary<Entity, string>();

        public override int GetUpdateInterval(SystemUpdatePhase phase) => 16;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_NameSystem = World.GetOrCreateSystemManaged<NameSystem>();
            m_Query = GetEntityQuery(ComponentType.ReadOnly<Ambulance>(), ComponentType.ReadOnly<Owner>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Police = GetEntityQuery(ComponentType.ReadOnly<PoliceCar>(), ComponentType.ReadOnly<Owner>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Fire = GetEntityQuery(ComponentType.ReadOnly<FireEngine>(), ComponentType.ReadOnly<Owner>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Stations = GetEntityQuery(new EntityQueryDesc
            {
                Any = new[] { ComponentType.ReadOnly<Game.Buildings.Hospital>(), ComponentType.ReadOnly<Game.Buildings.PoliceStation>(), ComponentType.ReadOnly<Game.Buildings.FireStation>() },
                None = new[] { ComponentType.ReadOnly<StationCallsign>(), ComponentType.ReadOnly<ServiceUpgrade>(), ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() }
            });
            m_AllStations = GetEntityQuery(new EntityQueryDesc
            {
                Any = new[] { ComponentType.ReadOnly<Game.Buildings.Hospital>(), ComponentType.ReadOnly<Game.Buildings.PoliceStation>(), ComponentType.ReadOnly<Game.Buildings.FireStation>() },
                None = new[] { ComponentType.ReadOnly<ServiceUpgrade>(), ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() }
            });
            m_FireDistricts = GetEntityQuery(ComponentType.ReadOnly<Game.Buildings.FireStation>(), ComponentType.ReadWrite<Game.Areas.ServiceDistrict>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            RequireAnyForUpdate(m_Query, m_Police, m_Fire);
        }

        /// <summary>Next free "{prefix}{nn}" for a new vehicle.</summary>
        private string NewCallsign(string prefix)
        {
            var used = new HashSet<string>(m_Callsign.Values.Where(s => s.StartsWith(prefix)));
            int n = 1;
            while (used.Contains($"{prefix}{n:00}")) n++;
            return $"{prefix}{n:00}";
        }

        /// <summary>Player-set station callsign, else the station's rank among stations of that vehicle type.</summary>
        private string StationLabel(Entity owner, List<Entity> stations) =>
            Bare(StationCallsignSection.Of(EntityManager, owner)) ?? (stations.IndexOf(owner) + 1).ToString();

        /// <summary>Callsign only, no code: police "POL x-nn", fire "FW x-nn".</summary>
        private void NameSimple(EntityQuery query, string prefix)
        {
            using var entities = query.ToEntityArray(Allocator.Temp);
            using var owners = query.ToComponentDataArray<Owner>(Allocator.Temp);
            List<Entity> stations = null; // same ponytail as RTW numbering
            for (int i = 0; i < entities.Length; i++)
            {
                var e = entities[i];
                if (!m_Callsign.TryGetValue(e, out var callsign))
                {
                    stations ??= owners.Select(o => o.m_Owner).Distinct().OrderBy(s => s.Index).ToList();
                    callsign = m_Callsign[e] = Custom(e) ?? NewCallsign($"{prefix} {StationLabel(owners[i].m_Owner, stations)}-");
                }
                if (!m_ShownName.TryGetValue(e, out var shown) || shown != callsign)
                {
                    m_NameSystem.SetCustomName(e, callsign);
                    m_ShownName[e] = callsign;
                }
            }
        }

        /// <summary>Name of the building's district, null if it is in none.</summary>
        private string DistrictName(Entity b) =>
            EntityManager.TryGetComponent(b, out Game.Areas.CurrentDistrict d) && d.m_District != Entity.Null ? m_NameSystem.GetRenderedLabelName(d.m_District) : null;

        /// <summary>Name of the street the building faces, null if none.</summary>
        private string StreetName(Entity b)
        {
            if (!EntityManager.TryGetComponent(b, out Game.Buildings.Building bl) || bl.m_RoadEdge == Entity.Null) return null;
            var named = bl.m_RoadEdge; // the street name lives on the aggregate of the road edge
            if (EntityManager.TryGetComponent(named, out Game.Net.Aggregated ag) && ag.m_Aggregate != Entity.Null) named = ag.m_Aggregate;
            return m_NameSystem.GetRenderedLabelName(named);
        }

        /// <summary>"Westend" -> "WSTND", "Old Harbor District" -> "OHD". Max `max` chars, null if nothing usable.</summary>
        // ponytail: plain heuristic, no dictionary; add per-language rules if some names come out unreadable.
        public static string Abbreviate(string name, int max = PlaceLen)
        {
            if (string.IsNullOrEmpty(name)) return null;
            const string vowels = "AEIOU";
            var norm = (name ?? "").Normalize(System.Text.NormalizationForm.FormD).ToUpperInvariant();
            var words = new List<string>(); var cur = new System.Text.StringBuilder();
            foreach (var c in norm)
            {
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) cur.Append(c);
                else if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark && cur.Length > 0) { words.Add(cur.ToString()); cur.Clear(); }
            }
            if (cur.Length > 0) words.Add(cur.ToString());
            if (words.Count == 0) return null;
            string s = words.Count > 1 ? string.Concat(words.Select(w => w[0])) : words[0].Length <= max ? words[0] : words[0][0] + new string(words[0].Skip(1).Where(c => !vowels.Contains(c)).ToArray());
            return s.Length > max ? s.Substring(0, max) : s;
        }

        private const int PlaceLen = 5; // "FIRE-" + 5 = StationCallsign.MaxLen
        private static readonly string[] s_TypePrefixes = { "PD-", "AMB-", "RTW-", "FIRE-", "HLF-", "PD", "AMB", "RTW", "FIRE", "HLF" }; // dashed first, so "PD-X" loses the dash too

        // ---- Naming rules: blocks joined by '|', each "kind" or "kind:arg" (built in the dispatch window's Callsigns page) ----

        /// <summary>"{type}-{place}", e.g. "PD-WSTND".</summary>
        public const string DefaultRule = "type|text:-|place:5";
        private const int MaxBlocks = 8;
        private static readonly string[] s_Blocks = { "type", "place", "district", "street", "text", "num" };

        /// <summary>0 police, 1 ambulance (depot or hospital), 2 fire.</summary>
        public int KindOf(Entity st) =>
            EntityManager.HasComponent<Game.Buildings.PoliceStation>(st) ? 0 : EntityManager.HasComponent<Game.Buildings.FireStation>(st) ? 2 : 1;

        /// <summary>Type block: police "PD", ambulance "AMB" (German "RTW"), fire "FIRE" ("HLF").</summary>
        public static string TypeName(int kind) => kind == 0 ? "PD" : kind == 2 ? Mod.T("HLF", "FIRE") : Mod.T("RTW", "AMB");

        public static string RuleOf(int kind)
        {
            var r = kind == 0 ? Mod.Setting.NameRulePolice : kind == 2 ? Mod.Setting.NameRuleFire : Mod.Setting.NameRuleAmbulance;
            return string.IsNullOrWhiteSpace(r) ? DefaultRule : r;
        }

        public static void SetRule(int kind, string rule)
        {
            rule = CleanRule(rule);
            if (kind == 0) Mod.Setting.NameRulePolice = rule; else if (kind == 2) Mod.Setting.NameRuleFire = rule; else Mod.Setting.NameRuleAmbulance = rule;
            Mod.Setting.ApplyAndSave();
        }

        private static string CleanText(string s) => new string((s ?? "").ToUpperInvariant().Where(c => (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-').ToArray());
        private static int Len(string a) => int.TryParse(a, out var n) ? System.Math.Max(1, System.Math.Min(StationCallsign.MaxLen, n)) : PlaceLen;

        /// <summary>Rule from the UI: unknown blocks dropped, text cleaned, lengths clamped, max MaxBlocks blocks. Empty = default.</summary>
        public static string CleanRule(string rule)
        {
            var blocks = (rule ?? "").Split('|').Select(t =>
            {
                int c = t.IndexOf(':'); string k = c < 0 ? t : t.Substring(0, c), a = c < 0 ? "" : t.Substring(c + 1);
                return k == "text" ? (CleanText(a).Length > 0 ? "text:" + CleanText(a) : null)
                     : k == "place" || k == "district" || k == "street" ? $"{k}:{Len(a)}"
                     : s_Blocks.Contains(k) ? k : null;
            }).Where(b => b != null).Take(MaxBlocks).ToList();
            return blocks.Count == 0 ? DefaultRule : string.Join("|", blocks);
        }

        /// <summary>Evaluates a rule: "type|text:-|place:5" + Westend -> "PD-WSTND". Cut to StationCallsign.MaxLen, may be empty.</summary>
        public static string Apply(string rule, int kind, string district, string street, int number)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var t in rule.Split('|'))
            {
                int c = t.IndexOf(':'); string k = c < 0 ? t : t.Substring(0, c), a = c < 0 ? "" : t.Substring(c + 1);
                switch (k)
                {
                    case "type": sb.Append(TypeName(kind)); break;
                    case "text": sb.Append(CleanText(a)); break;
                    case "place": sb.Append(Abbreviate(district, Len(a)) ?? Abbreviate(street, Len(a))); break;
                    case "district": sb.Append(Abbreviate(district, Len(a))); break;
                    case "street": sb.Append(Abbreviate(street, Len(a))); break;
                    case "num": sb.Append(number); break;
                }
            }
            var s = sb.ToString();
            return (s.Length > StationCallsign.MaxLen ? s.Substring(0, StationCallsign.MaxLen) : s).Trim('-');
        }

        private EntityQuery m_AllStations;

        /// <summary>Rule result for the first station of that kind (or "Westend"/"Main Street" if there is none) for the builder's preview.</summary>
        public string Preview(int kind)
        {
            using var all = m_AllStations.ToEntityArray(Allocator.Temp);
            var st = all.FirstOrDefault(e => KindOf(e) == kind);
            string d = st == Entity.Null ? null : DistrictName(st), s = st == Entity.Null ? null : StreetName(st);
            if (Abbreviate(d) == null && Abbreviate(s) == null) { d = "Westend"; s = "Main Street"; }
            var r = Apply(RuleOf(kind), kind, d, s, 1);
            return r.Length == 0 ? TypeName(kind) : r;
        }

        /// <summary>Station callsign without its type prefix ("AMB-WSTND" -> "WSTND"): vehicle names add their own ("RTW WSTND-01").</summary>
        public static string Bare(string callsign)
        {
            var p = s_TypePrefixes.FirstOrDefault(x => callsign != null && callsign.Length > x.Length && callsign.StartsWith(x));
            return p == null ? callsign : callsign.Substring(p.Length);
        }

        /// <summary>
        /// Callsign from the station kind's rule, unique among `used`: the Number block counts up, a rule without one gets a
        /// digit appended ("PD-WSTN2"). Rule needs a place but the station has none: "{type}-{n}" if forced or a fire
        /// station (as before), else null (retried later).
        /// </summary>
        private string Generate(Entity st, HashSet<string> used, bool force)
        {
            int kind = KindOf(st);
            string rule = RuleOf(kind), d = DistrictName(st), s = StreetName(st);
            var blocks = rule.Split('|').Select(t => t.Split(':')[0]).ToList();
            if (blocks.Any(b => b == "place" || b == "district" || b == "street") && Abbreviate(d) == null && Abbreviate(s) == null)
            {
                if (!force && kind != 2) return null;
                rule = "type|text:-|num"; blocks = new List<string> { "num" };
            }
            bool hasNum = blocks.Contains("num");
            for (int n = 1; n < 1000; n++)
            {
                string name = Apply(rule, kind, d, s, n);
                if (name.Length == 0) name = TypeName(kind);
                if (!hasNum && n > 1) { var x = n.ToString(); name = name.Substring(0, System.Math.Min(name.Length, StationCallsign.MaxLen - x.Length)) + x; }
                if (!used.Contains(name)) return name;
            }
            return null; // ponytail: 999 collisions; give up rather than loop
        }

        private void SetSign(Entity st, string name)
        {
            if (!StationCallsign.TryParse(name, out var sign)) return;
            EntityManager.AddComponentData(st, sign);
            RenameStation(st);
        }

        private HashSet<string> UsedSigns(Entity except = default)
        {
            using var all = GetEntityQuery(ComponentType.ReadOnly<StationCallsign>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>()).ToEntityArray(Allocator.Temp);
            return new HashSet<string>(all.Where(e => e != except).Select(e => StationCallsignSection.Of(EntityManager, e)));
        }

        /// <summary>True if another station already has this callsign (typed input is normalised like TryParse does).</summary>
        public bool Taken(string sign, Entity except) => StationCallsign.TryParse(sign, out var p) && UsedSigns(except).Contains(p.ToString());

        /// <summary>Hospitals, police and fire stations without a callsign get a generated one. Stored as StationCallsign so it saves and stays editable.</summary>
        private void NameStations()
        {
            if (m_Stations.IsEmpty) return;
            var used = UsedSigns();
            using var fresh = m_Stations.ToEntityArray(Allocator.Temp);
            foreach (var st in fresh.OrderBy(e => e.Index))
            {
                var name = Generate(st, used, false);
                if (name == null) continue; // hospital/police without a place name yet: retried next update
                SetSign(st, name);
                used.Add(name);
            }
        }

        /// <summary>Button: new generated callsign for one station (replaces the current one).</summary>
        public void GenerateFor(Entity st) => SetSign(st, Generate(st, UsedSigns(st), true));

        /// <summary>Button: new generated callsigns for every station, also those the player named. Returns how many.</summary>
        public int RenameAll()
        {
            using var all = m_AllStations.ToEntityArray(Allocator.Temp);
            var used = new HashSet<string>();
            foreach (var st in all.OrderBy(e => e.Index)) { var name = Generate(st, used, true); if (name == null) continue; SetSign(st, name); used.Add(name); }
            return all.Length;
        }

        /// <summary>Setting FireIgnoreDistricts: fire stations lose their district assignment, so the closest station responds.</summary>
        private void ClearFireDistricts()
        {
            if (!Mod.Setting.FireIgnoreDistricts) return;
            using var st = m_FireDistricts.ToEntityArray(Allocator.Temp);
            foreach (var e in st)
            {
                if (EntityManager.GetBuffer<Game.Areas.ServiceDistrict>(e, true).Length == 0) continue;
                EntityManager.GetBuffer<Game.Areas.ServiceDistrict>(e).Clear();
                Log.Info($"Fire station {StationCallsignSection.Of(EntityManager, e)}: district assignment cleared (closest station responds)");
            }
        }

        // ponytail: channel meaning depends on the fire engine mesh (like StationFleetSystem.FireColors); tweak if it looks off.
        private static readonly Game.Rendering.ColorSet LadderColors = new Game.Rendering.ColorSet
        { m_Channel0 = new UnityEngine.Color(0.55f, 0.04f, 0.05f), m_Channel1 = new UnityEngine.Color(0.92f, 0.92f, 0.9f), m_Channel2 = new UnityEngine.Color(0.6f, 0.62f, 0.65f) };

        /// <summary>Fire engines: "Engine 3", "Engine 3-2" (German "LF"). A station's second unit out becomes "Ladder 3" (German "DLK")
        /// if it has no ladder out yet, and gets a darker red with grey trim.</summary>
        // ponytail: ladder = same vanilla model in other colours; clone a real prefab when someone supplies a ladder mesh.
        private void NameFire()
        {
            using var entities = m_Fire.ToEntityArray(Allocator.Temp);
            using var owners = m_Fire.ToComponentDataArray<Owner>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                var e = entities[i];
                if (!m_Callsign.TryGetValue(e, out var callsign) && (callsign = Custom(e)) != null) m_Callsign[e] = callsign;
                else if (callsign == null)
                {
                    string station = Bare(StationCallsignSection.Of(EntityManager, owners[i].m_Owner)) ?? "?";
                    string engine = $"{Mod.T("LF", "Engine")} {station}", ladder = $"{Mod.T("DLK", "Ladder")} {station}";
                    var used = new HashSet<string>(m_Callsign.Values);
                    if (used.Contains(engine) && !used.Contains(ladder)) callsign = ladder;
                    else { callsign = engine; for (int k = 2; used.Contains(callsign); k++) callsign = $"{engine}-{k}"; }
                    m_Callsign[e] = callsign;
                    if (callsign == ladder) Paint(e);
                }
                if (!m_ShownName.TryGetValue(e, out var shown) || shown != callsign)
                {
                    m_NameSystem.SetCustomName(e, callsign);
                    m_ShownName[e] = callsign;
                }
            }
        }

        private void Paint(Entity e)
        {
            if (!EntityManager.HasBuffer<Game.Rendering.CustomMeshColor>(e)) { Log.Warn($"Ladder {e.Index}: fire engine body supports no custom colours"); return; }
            var buf = EntityManager.GetBuffer<Game.Rendering.CustomMeshColor>(e);
            buf.Clear();
            buf.Add(new Game.Rendering.CustomMeshColor { m_ColorSet = LadderColors });
            EntityManager.SetComponentEnabled<Game.Rendering.CustomMeshColor>(e, true);
            if (!EntityManager.HasComponent<BatchesUpdated>(e)) EntityManager.AddComponent<BatchesUpdated>(e);
        }

        public bool TryGetCallsign(Entity ambulance, out string callsign) => m_Callsign.TryGetValue(ambulance, out callsign);
        public string CallsignOf(Entity ambulance) => m_Callsign.TryGetValue(ambulance, out var c) ? c : $"#{ambulance.Index}";

        /// <summary>Current call code of an ambulance, if any (for logging/other systems).</summary>
        public bool TryGetCode(Entity ambulance, out AmpdsCode code)
        {
            bool ok = m_Call.TryGetValue(ambulance, out var call);
            code = call.code;
            return ok;
        }

        /// <summary>Code of the ambulance's current call, classified once per patient. False: not on a call.</summary>
        private bool UpdateCall(Entity e, Ambulance a)
        {
            if (a.m_TargetPatient == Entity.Null || (a.m_State & (AmbulanceFlags.Dispatched | AmbulanceFlags.Transporting)) == 0) { m_Call.Remove(e); return false; }
            if (m_Call.TryGetValue(e, out var call) && call.patient == a.m_TargetPatient) return true;
            call = (a.m_TargetPatient, Ampds.Classify(EntityManager, a.m_TargetPatient));
            m_Call[e] = call;
            if (call.code != null)
                Log.Debug($"{CallsignOf(e)} assigned {call.code} {call.code.Complaint} - {call.code.Reason} | needs {call.code.UnitsText()} (raw: {call.code.RawUnits}) {(call.code.Urgent ? "urgent" : "non-urgent")} (patient {a.m_TargetPatient.Index})");
            return true;
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            m_Callsign.Clear(); m_Call.Clear(); m_ShownName.Clear(); s_Renamed.Clear(); s_RenamedUnits.Clear();
        }

        private readonly HashSet<Entity> m_Alive = new HashSet<Entity>();
        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            NameStations();
            ClearFireDistricts();
            foreach (var v in s_RenamedUnits) m_Callsign.Remove(v);
            s_RenamedUnits.Clear();
            using var entities = m_Query.ToEntityArray(Allocator.Temp);
            using var ambulances = m_Query.ToComponentDataArray<Ambulance>(Allocator.Temp);
            if (!Mod.Setting.ShowUnitNames)
            {
                // Names off: the call codes are still needed (police, fire and doctor dispatch, survival read them via TryGetCode).
                for (int i = 0; i < entities.Length; i++) UpdateCall(entities[i], ambulances[i]);
                foreach (var gone in m_Call.Keys.Where(e => !EntityManager.Exists(e)).ToList()) m_Call.Remove(gone);
                return;
            }
            using var owners = m_Query.ToComponentDataArray<Owner>(Allocator.Temp);

            // ponytail: station number = rank of the owner's entity index; changes if stations are added/removed.
            // Store a numbered component on the building if stable numbers across sessions matter.
            List<Entity> stations = null; // only needed for a vehicle without a callsign yet
            using var police = m_Police.ToEntityArray(Allocator.Temp);
            using var fire = m_Fire.ToEntityArray(Allocator.Temp);
            var alive = m_Alive;
            alive.Clear();
            alive.UnionWith(entities);
            alive.UnionWith(police);
            alive.UnionWith(fire);
            if (s_Renamed.Count > 0)
            {
                foreach (var v in m_Callsign.Keys.Where(v => EntityManager.TryGetComponent<Owner>(v, out var o) && s_Renamed.Contains(o.m_Owner)).ToList()) m_Callsign.Remove(v);
                s_Renamed.Clear();
            }
            foreach (var gone in m_Callsign.Keys.Where(e => !alive.Contains(e)).ToList()) { m_Callsign.Remove(gone); m_Call.Remove(gone); m_ShownName.Remove(gone); }

            for (int i = 0; i < entities.Length; i++)
            {
                var e = entities[i];
                var a = ambulances[i];
                if (!m_Callsign.TryGetValue(e, out var callsign))
                {
                    stations ??= owners.Select(o => o.m_Owner).Distinct().OrderBy(s => s.Index).ToList();
                    string station = NefDispatchSystem.IsNef(EntityManager, e) ? StationLabel(owners[i].m_Owner, stations)
                        : Bare(StationCallsignSection.AmbulanceOf(EntityManager, owners[i].m_Owner)) ?? (stations.IndexOf(owners[i].m_Owner) + 1).ToString();
                    callsign = m_Callsign[e] = Custom(e) ?? NewCallsign($"{(NefDispatchSystem.IsNef(EntityManager, e) ? Mod.T("NEF", "DOC") : StationFleetSystem.IsNaw(EntityManager, e) ? "NAW" : EntityManager.HasComponent<Game.Vehicles.Helicopter>(e) ? Mod.T("RTH", "HEMS") : Mod.T("RTW", "AMB"))} {station}-");
                }

                string name = callsign;
                if (UpdateCall(e, a))
                {
                    var call = m_Call[e];
                    string status = (a.m_State & AmbulanceFlags.Transporting) != 0 ? Mod.T("Transport", "transporting") : Mod.T("Anfahrt", "en route");
                    name = call.code == null ? $"{callsign} | {status}"
                         : $"{callsign} | {call.code} {call.code.Reason} | {call.code.UnitsText()}{(ResponderDispatchSystem.LockedDoor.Contains(a.m_TargetPatient) ? Mod.T(" | Tür verschlossen", " | door locked") : "")} | {status}";
                }

                if (!m_ShownName.TryGetValue(e, out var shown) || shown != name)
                {
                    m_NameSystem.SetCustomName(e, name);
                    m_ShownName[e] = name;
                }
            }
            NameSimple(m_Police, "POL");
            NameFire();
        }
    }
}
