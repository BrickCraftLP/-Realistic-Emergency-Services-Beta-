using Colossal.Entities;
using Colossal.Serialization.Entities;
using Colossal.UI.Binding;
using Game;
using Game.Buildings;
using Game.Citizens;
using Game.Simulation;
using Game.UI;
using System.Collections.Generic;
using System.Text;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Hospital = Game.Buildings.Hospital;

namespace RealisticEMS
{
    /// <summary>
    /// Ward plan of one hospital, drawn in the Wards page (UI/src/mods/wards.tsx). Stored as the UI's compact plan string
    /// "1|mode|preset|manual|never|kind|shares|grid|nochildren|university": grid = 4 floors x 5 rows x 7 columns, '.' empty, 'a'+i = ward i of <see cref="WardSystem.Ids"/>.
    /// No component = vanilla hospital (takes every patient, prefab beds).
    /// </summary>
    public struct HospitalWards : IComponentData, ISerializable
    {
        public FixedString512Bytes m_Plan;
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter => writer.Write(m_Plan.ToString());
        public void Deserialize<TReader>(TReader reader) where TReader : IReader { reader.Read(out string s); m_Plan = s ?? ""; }
    }

    /// <summary>Patient brought by ambulance into <see cref="m_Ward"/> of a planned hospital; counts against the ward's ambulance share.</summary>
    public struct ByAmbulance : IComponentData, ISerializable
    {
        public Entity m_Hospital;
        public int m_Ward;
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter { writer.Write(m_Hospital); writer.Write(m_Ward); }
        public void Deserialize<TReader>(TReader reader) where TReader : IReader { reader.Read(out m_Hospital); reader.Read(out m_Ward); }
    }

    /// <summary>Skill tree state of the city, on the city entity: research points, the fraction towards the next point (thousandths), unlocked skills (comma list).</summary>
    public struct WardEconomy : IComponentData, ISerializable
    {
        public int m_Rp, m_Frac, m_Calls;
        public FixedString512Bytes m_Skills;
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter { writer.Write(m_Rp); writer.Write(m_Frac); writer.Write(m_Calls); writer.Write(m_Skills.ToString()); }
        public void Deserialize<TReader>(TReader reader) where TReader : IReader { reader.Read(out m_Rp); reader.Read(out m_Frac); reader.Read(out m_Calls); reader.Read(out string s); m_Skills = s ?? ""; }
    }

    /// <summary>
    /// Backend of the Wards page and the skill tree. Binding realisticEMS.wards (JSON: money, rp, calls, last, skills, plans by "index:version"),
    /// triggers wardsSetPlan(index, version, plan) and wardsUnlock(skill, cost). Building a ward cell costs city money, removing one refunds
    /// <see cref="Refund"/>, every bed costs <see cref="Run"/> a day. Coded calls earn research points (<see cref="AddCall"/>).
    /// Gameplay: the plan's beds become the hospital's bed cap (StationCaps), and <see cref="Drop"/> tells HospitalSelectionSystem which patients it takes.
    /// </summary>
    public partial class WardSystem : UISystemBase
    {
        private const string Group = "realisticEMS";
        // same order as WARDS in wards.tsx
        public static readonly string[] Ids = { "ed", "acc", "emu", "min", "gen", "tra", "res", "icu", "micu", "imc", "str", "car", "bur", "sur", "ped", "mat", "iso", "kid" };
        private static readonly int[] Build = { 15000, 14000, 13000, 6000, 5000, 35000, 32000, 30000, 28000, 14000, 22000, 20000, 26000, 40000, 9000, 10000, 12000, 11000 };
        private static readonly int[] Run = { 180, 170, 160, 80, 60, 300, 280, 400, 380, 160, 220, 200, 260, 350, 120, 130, 150, 140 };
        /// <summary>Beds of n plan cells: floorsOf(cap) floors filled = exactly cap beds (same as bedsFor in wards.tsx). A plan
        /// with more cells (<paramref name="total"/>) than that spreads the same beds over all of them, so it never has more than cap.</summary>
        private static int Beds(int cells, int cap, int total)
        {
            int floors = cap <= 50 ? 1 : cap <= 130 ? 2 : cap <= 220 ? 3 : 4;
            return (int)math.round(cells * (double)cap / math.max(floors * 35, total)); // 7 x 5 cells a floor
        }
        private static int Sum(int[] cells) { int n = 0; foreach (var c in cells) n += c; return n; }
        private const float Refund = 0.6f;
        private static readonly int[] CallsPerPoint = { 5, 7, 10, 15, 25, 40 }; // E D C B A O
        // wards that take arriving ambulance patients; a planned hospital without any of them does not get that kind of patient
        private static readonly HashSet<string> TakesInjured = new HashSet<string> { "ed", "acc", "min", "tra", "bur" };
        private static readonly HashSet<string> TakesSick = new HashSet<string> { "ed", "emu", "res", "car", "str", "iso", "kid", "mat" };

        private static WardSystem s_Instance;
        private CitySystem m_City;
        private SimulationSystem m_Sim;
        private ValueBinding<string> m_Data;
        private uint m_Day = uint.MaxValue;
        private string m_Last = "";
        private int m_Frame;

        protected override void OnCreate()
        {
            base.OnCreate();
            s_Instance = this;
            m_City = World.GetOrCreateSystemManaged<CitySystem>();
            m_Sim = World.GetOrCreateSystemManaged<SimulationSystem>();
            AddBinding(m_Data = new ValueBinding<string>(Group, "wards", ""));
            AddBinding(new TriggerBinding<int, int, string>(Group, "wardsSetPlan", (i, v, p) => Safe(() => SetPlan(new Entity { Index = i, Version = v }, p))));
            AddBinding(new TriggerBinding<string, int>(Group, "wardsUnlock", (id, cost) => Safe(() => Unlock(id, cost))));
        }

        private static void Safe(System.Action a) { try { a(); } catch (System.Exception e) { Log.Error($"wards: {e}"); } }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode) { base.OnGamePreload(purpose, mode); m_Day = uint.MaxValue; s_Skills = ""; s_ResusHold.Clear(); s_Beds.Clear(); s_Drop.Clear(); s_Auto.Clear(); }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (m_City.City == Entity.Null || !EntityManager.Exists(m_City.City)) return;
            uint day = m_Sim.frameIndex / (uint)TimeSystem.kTicksPerDay;
            if (m_Day == uint.MaxValue) m_Day = day; // no charge for the days before loading
            else if (day != m_Day) { m_Day = day; ChargeUpkeep(); }
            if (++m_Frame % 20 == 0) { HoldResusBeds(); MovePatients(); Publish(); ForgetDischarged(); }
        }

        /// <summary>No health problem any more: a later walk-in of the same citizen must not count as brought in.</summary>
        private void ForgetDischarged()
        {
            using var q = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<ByAmbulance>(), ComponentType.Exclude<HealthProblem>());
            if (!q.IsEmptyIgnoreFilter) EntityManager.RemoveComponent<ByAmbulance>(q);
        }

        private WardEconomy Eco()
        {
            if (EntityManager.TryGetComponent(m_City.City, out WardEconomy e)) return e;
            e = new WardEconomy { m_Skills = "base" };
            EntityManager.AddComponentData(m_City.City, e);
            return e;
        }

        private static string s_Skills = "";
        /// <summary>Unlocked in the skill tree of the loaded city (e.g. "tele" lowers doctor call-ins).</summary>
        public static bool HasSkill(string id) => Mod.Setting.WardPlanning && ("," + s_Skills + ",").Contains("," + id + ",");

        /// <summary>Bed limit of a hospital: the building panel's bed slider if set, else the prefab beds. Ward plans must fit in it.</summary>
        public static int BedLimit(EntityManager em, Entity e)
        {
            int max = StationFleetSystem.BedMax(em, e);
            return em.TryGetComponent(e, out StationCaps c) && c.m_Beds >= 0 ? math.min(c.m_Beds, max) : math.min(StationFleetSystem.BedSlots(em, e), max);
        }

        /// <summary>Ward plan of a hospital. None while Setting.WardPlanning is off: the saved plans stay, but nothing uses them.</summary>
        public static bool TryPlan(EntityManager em, Entity e, out HospitalWards plan)
        {
            plan = default;
            return Mod.Setting.WardPlanning && em.TryGetComponent(e, out plan);
        }

        /// <summary>Beds drawn in the ward plan, -1 without a plan.</summary>
        public static int PlannedBeds(EntityManager em, Entity e)
        {
            if (!TryPlan(em, e, out var w)) return -1;
            int n = Sum(Count(w.m_Plan.ToString()));
            return Beds(n, BedLimit(em, e), n);
        }

        /// <summary>
        /// Beds where ambulance patients arrive: A&E, accident unit, emergency unit and children's emergency. The other wards only
        /// get patients from there. Without a plan, or with none of these units drawn yet, a fifth of the beds.
        /// </summary>
        public static int EmergencyBeds(EntityManager em, Entity e)
        {
            int cap = BedLimit(em, e);
            if (TryPlan(em, e, out var w))
            {
                var cells = Usable(w.m_Plan.ToString());
                int n = Cell(cells, "ed") + Cell(cells, "acc") + Cell(cells, "emu") + Cell(cells, "kid");
                if (n > 0) return Beds(n, cap, Sum(cells));
            }
            return (int)math.round(cap / 5f);
        }

        private static int[] Count(string plan)
        {
            var n = new int[Ids.Length];
            var parts = (plan ?? "").Split('|');
            if (parts.Length < 8) return n;
            foreach (char c in parts[7]) { int i = c - 'a'; if (i >= 0 && i < n.Length) n[i]++; }
            return n;
        }

        private void SetPlan(Entity e, string plan)
        {
            var em = EntityManager;
            if (plan == null || plan.Length > 500 || !System.Linq.Enumerable.All(plan, ch => ch >= 'a' && ch <= 'z' || ch >= '0' && ch <= '9' || ".|,*-".IndexOf(ch) >= 0) || !em.Exists(e) || !em.HasComponent<Hospital>(e) || !em.HasBuffer<Patient>(e)) return;
            var cells = Count(plan);
            int max = BedLimit(em, e), total = Sum(cells);
            // ponytail: the first plan of a hospital is free (it replaces the wards the building already had), later edits pay the difference
            if (em.TryGetComponent(e, out HospitalWards old))
            {
                var was = Count(old.m_Plan.ToString());
                int wasTotal = Sum(was);
                long cost = 0;
                for (int i = 0; i < cells.Length; i++)
                {
                    int d = Beds(cells[i], max, total) - Beds(was[i], max, wasTotal);
                    cost += d > 0 ? (long)d * Build[i] : (long)(d * Build[i] * Refund);
                }
                if (cost != 0 && em.TryGetComponent(m_City.City, out Game.City.PlayerMoney money) && !money.m_Unlimited)
                {
                    if (cost > 0 && money.money < cost) { Log.Info($"wards: plan of {e.Index} costs {cost}, not enough money"); Publish(true); return; }
                    if (cost > 0) money.Subtract((int)cost); else money.Add((int)-cost);
                    em.SetComponentData(m_City.City, money);
                }
            }
            em.AddComponentData(e, new HospitalWards { m_Plan = plan });
            if (!em.HasComponent<StationCaps>(e)) em.AddComponentData(e, StationCaps.Unset); // so StationFleetSystem.EnforceBeds sees the hospital
            s_Drop.Remove(e);
            Publish(true);
        }

        // same table as SKILLS in economy.ts: research point cost and required skills
        private static readonly Dictionary<string, (int cost, string[] req)> Skills = new Dictionary<string, (int, string[])>
        {
            ["resus"] = (60, new[] { "base" }), ["tele"] = (80, new[] { "base" }),
            ["micu"] = (160, new[] { "resus" }), ["card"] = (90, new[] { "resus" }), ["imc"] = (70, new[] { "resus" }), ["burn"] = (180, new[] { "resus" }),
            ["neuro"] = (110, new[] { "card" }),
        };

        private void Unlock(string id, int _)
        {
            var eco = Eco();
            if (id == null || !Skills.TryGetValue(id, out var sk) || HasSkillIn(eco, id) || eco.m_Rp < sk.cost || !System.Array.TrueForAll(sk.req, r => r == "base" || HasSkillIn(eco, r))) return;
            eco.m_Rp -= sk.cost;
            eco.m_Skills = eco.m_Skills.ToString() + "," + id;
            EntityManager.SetComponentData(m_City.City, eco);
            Publish(true);
        }

        private static bool HasSkillIn(WardEconomy eco, string id) => ("," + eco.m_Skills.ToString() + ",").Contains("," + id + ",");

        private string m_Gain = "";
        /// <summary>A call was coded (DispatchUISystem): level 0 = Echo .. 5 = Omega. Every few calls give a research point.</summary>
        public static void AddCall(int level)
        {
            var s = s_Instance;
            if (!Mod.Setting.WardPlanning || s == null || s.m_City.City == Entity.Null || !s.EntityManager.Exists(s.m_City.City)) return;
            var eco = s.Eco();
            eco.m_Calls++;
            eco.m_Frac += 1000 / CallsPerPoint[math.clamp(level, 0, CallsPerPoint.Length - 1)];
            if (eco.m_Frac >= 1000) { eco.m_Rp += eco.m_Frac / 1000; s.m_Gain = $"+{eco.m_Frac / 1000}"; eco.m_Frac %= 1000; }
            s.EntityManager.SetComponentData(s.m_City.City, eco);
        }

        private void ChargeUpkeep()
        {
            var em = EntityManager;
            if (!Mod.Setting.WardPlanning || !em.TryGetComponent(m_City.City, out Game.City.PlayerMoney money) || money.m_Unlimited) return;
            using var q = em.CreateEntityQuery(ComponentType.ReadOnly<HospitalWards>(), ComponentType.Exclude<Game.Common.Deleted>());
            using var all = q.ToComponentDataArray<HospitalWards>(Allocator.Temp);
            using var ents = q.ToEntityArray(Allocator.Temp);
            long sum = 0;
            for (int k = 0; k < all.Length; k++) { int cap = BedLimit(em, ents[k]); var n = Count(all[k].m_Plan.ToString()); for (int i = 0; i < n.Length; i++) sum += (long)Beds(n[i], cap, Sum(n)) * Run[i]; }
            if (sum <= 0) return;
            money.Subtract((int)sum);
            em.SetComponentData(m_City.City, money);
            Log.Info($"wards: daily upkeep {sum}");
        }

        // per hospital: CanCure* flags its wards cannot take, plus everything while closed by hand. Cached until the plan changes.
        private static readonly Dictionary<Entity, HospitalFlags> s_Drop = new Dictionary<Entity, HospitalFlags>();
        public static HospitalFlags Drop(EntityManager em, Entity e)
        {
            if (!TryPlan(em, e, out var w)) return 0;
            return Base(em, e, w) | (AutoClosed(em, e) ? HospitalFlags.CanCureInjury | HospitalFlags.CanCureDisease : 0);
        }

        // Overcrowding: a planned hospital closes for ambulances at 95% of its beds and opens again at 80%.
        private const float CloseAt = 0.95f, OpenAt = 0.80f;
        private static readonly HashSet<Entity> s_Auto = new HashSet<Entity>();
        public static bool AutoClosed(EntityManager em, Entity e)
        {
            int beds = BedLimit(em, e); // the bed slider, like the load shown on the Wards page
            float load = beds > 0 && em.HasBuffer<Patient>(e) ? (float)em.GetBuffer<Patient>(e, true).Length / beds : 1f;
            if (load >= CloseAt) { if (s_Auto.Add(e)) Log.Info($"wards: hospital {e.Index} closed for ambulances ({load:P0})"); }
            else if (load <= OpenAt && s_Auto.Remove(e)) Log.Info($"wards: hospital {e.Index} open again ({load:P0})");
            return s_Auto.Contains(e);
        }

        private static HospitalFlags Base(EntityManager em, Entity e, HospitalWards w)
        {
            if (s_Drop.TryGetValue(e, out var f)) return f;
            var plan = w.m_Plan.ToString();
            var parts = plan.Split('|');
            var n = Usable(plan);
            bool injured = false, sick = false;
            for (int i = 0; i < n.Length; i++) { if (n[i] == 0) continue; injured |= TakesInjured.Contains(Ids[i]); sick |= TakesSick.Contains(Ids[i]); }
            f = 0;
            if (!injured || parts.Length > 3 && parts[3] == "1") f |= HospitalFlags.CanCureInjury;
            if (!sick || parts.Length > 3 && parts[3] == "1") f |= HospitalFlags.CanCureDisease;
            s_Drop[e] = f;
            return f;
        }

        /// <summary>
        /// Specialised wards a coded patient should reach, best first: burns unit, maternity, stroke / cardiac unit, trauma bay
        /// or medical resus for severe cases, paediatrics for children and teens. Empty = any hospital.
        /// </summary>
        public static List<string> WardsFor(AmpdsCode code, bool injured, CitizenAge age)
        {
            var list = new List<string>(2);
            if (code == null) return list;
            bool severe = code.Level >= AmpdsLevel.Delta, urgent = code.Level >= AmpdsLevel.Charlie;
            bool child = age == CitizenAge.Child || age == CitizenAge.Teen;
            if (code.Protocol == 7 && urgent) { list.Add("bur"); if (severe) list.Add("tra"); }
            else if (code.Protocol == 24) list.Add("mat");
            else if (code.Protocol == 28 && urgent) list.Add("str");
            else if ((code.Protocol == 10 || code.Protocol == 19) && urgent) list.Add("car");
            else
            {
                if (severe) list.Add(injured ? "tra" : "res");
                if (child && !injured) list.Add("kid");
                if (child) list.Add("ped");
            }
            return list;
        }

        private static int Cells(EntityManager em, Entity h, string ward)
        {
            if (!TryPlan(em, h, out var w)) return 0;
            int i = System.Array.IndexOf(Ids, ward);
            return i < 0 ? 0 : Usable(w.m_Plan.ToString())[i];
        }
        public static bool HasWard(EntityManager em, Entity h, string ward) => Cells(em, h, ward) > 0;
        /// <summary>The hospital has the ward and, for medical resus, a free bed in it.</summary>
        public static bool WardFree(EntityManager em, Entity h, string ward) => HasWard(em, h, ward) && !(ward == "res" && ResusFull(em, h));

        // ---- medical resus: at most two beds per hospital, each blocked for two game hours or more ----
        private const int MaxResusBeds = 2;
        private const uint ResusHoldFrames = (uint)(120 * OnSceneCareSystem.FramesPerGameMinute);
        private static readonly int Resus = System.Array.IndexOf(Ids, "res");
        // patient -> bed blocked since arrival, also after the patient has left. ponytail: not saved, after loading only beds with a patient in them count
        private static readonly Dictionary<Entity, (Entity hospital, uint until)> s_ResusHold = new Dictionary<Entity, (Entity, uint)>();

        private static int ResusLimit(int beds, int share) => math.clamp(AmbulanceLimit(beds, share), 1, MaxResusBeds);

        private static bool InHospital(EntityManager em, Entity patient, Entity h)
        {
            if (!em.HasBuffer<Patient>(h)) return false;
            var patients = em.GetBuffer<Patient>(h, true);
            for (int i = 0; i < patients.Length; i++) if (patients[i].m_Patient == patient) return true;
            return false;
        }

        /// <summary>Starts the two hours when a patient arrives; forgets a bed once they are over and the patient has left.</summary>
        private void HoldResusBeds()
        {
            var em = EntityManager;
            uint now = m_Sim.frameIndex;
            foreach (var p in new List<Entity>(s_ResusHold.Keys))
                if (now >= s_ResusHold[p].until && !InHospital(em, p, s_ResusHold[p].hospital)) s_ResusHold.Remove(p);
            using var q = em.CreateEntityQuery(ComponentType.ReadOnly<ByAmbulance>());
            using var tagged = q.ToEntityArray(Allocator.Temp);
            foreach (var p in tagged)
            {
                var b = em.GetComponentData<ByAmbulance>(p);
                if (b.m_Ward != Resus || s_ResusHold.TryGetValue(p, out var hold) && hold.hospital == b.m_Hospital || !InHospital(em, p, b.m_Hospital)) continue;
                s_ResusHold[p] = (b.m_Hospital, now + ResusHoldFrames);
                Log.Debug($"wards: hospital {b.m_Hospital.Index} medical resus bed blocked by patient={p.Index}");
            }
        }

        // ---- ward of every patient, walk-ins too: they arrive in an emergency unit and move on to a ward after treatment ----
        // patient -> hospital, ward (index in Ids) and frame of the last move. ponytail: not saved, after loading everyone starts in the intake ward (ambulance patients in their saved ward)
        private static readonly Dictionary<Entity, (Entity hospital, int ward, uint since)> s_Beds = new Dictionary<Entity, (Entity, int, uint)>();

        /// <summary>Game minutes until a patient moves on; 0 = stays until discharge (unless the ward is overfull).</summary>
        private static int StayMinutes(string ward) => ward switch
        {
            "ed" or "acc" or "emu" or "kid" or "tra" => 60,
            "res" or "sur" => 120,
            "icu" or "micu" or "imc" => 480,
            _ => 0,
        };

        /// <summary>Wards a patient can move to from <paramref name="ward"/>, best first.</summary>
        private static string[] NextWards(string ward, bool injured, bool child, int health, bool infectious)
        {
            bool critical = health < 30;
            switch (ward)
            {
                case "tra": return new[] { "sur", "icu", "imc", "gen" };
                case "res": return new[] { "micu", "icu", "imc", "gen" };
                case "icu": case "micu": return child ? new[] { "imc", "ped", "gen" } : new[] { "imc", "gen" };
                case "imc": return child ? new[] { "ped", "gen" } : new[] { "gen" };
                case "sur": if (critical) return new[] { "icu", "imc", "gen" }; break;
                case "ed": case "acc": case "emu": case "kid": case "min":
                    if (injured && health < 50) return new[] { "sur", "icu", "imc", "gen" };
                    if (critical) return new[] { "micu", "icu", "imc", "gen" };
                    if (infectious) return child ? new[] { "iso", "ped", "gen" } : new[] { "iso", "gen", "imc" };
                    break;
            }
            return child ? new[] { "ped", "gen", "imc" } : new[] { "gen", "imc" };
        }

        /// <summary>Gives new patients a ward and moves those whose treatment there is over, or whose ward is overfull, to one with a free bed.</summary>
        private void MovePatients()
        {
            var em = EntityManager;
            uint now = m_Sim.frameIndex;
            var seen = new HashSet<Entity>();
            using var q = em.CreateEntityQuery(ComponentType.ReadOnly<HospitalWards>(), ComponentType.ReadOnly<Patient>(), ComponentType.Exclude<Game.Common.Deleted>());
            using var hospitals = q.ToEntityArray(Allocator.Temp);
            foreach (var h in hospitals)
            {
                if (!TryPlan(em, h, out var w)) continue;
                var plan = w.m_Plan.ToString();
                var cells = Count(plan);
                int cap = BedLimit(em, h), total = Sum(cells);
                if (total == 0) continue;
                bool adultsOnly = NoChildren(plan, cells); // children's wards are normal beds then
                var beds = new int[cells.Length]; var used = new int[cells.Length];
                for (int i = 0; i < cells.Length; i++) beds[i] = Beds(cells[i], cap, total);
                beds[Resus] = math.min(beds[Resus], MaxResusBeds);
                var patients = em.GetBuffer<Patient>(h, true); // in order of arrival
                var ward = new int[patients.Length];
                for (int i = 0; i < patients.Length; i++)
                {
                    var p = patients[i].m_Patient;
                    seen.Add(p);
                    bool known = s_Beds.TryGetValue(p, out var bed) && bed.hospital == h;
                    int at = known ? bed.ward : em.TryGetComponent(p, out ByAmbulance b) && b.m_Hospital == h ? b.m_Ward : -1;
                    if (at < 0 || at >= cells.Length || cells[at] == 0)
                    {
                        // new walk-in, or the ward was removed from the plan
                        var (injured, age) = PatientKind(em, p);
                        var id = System.Array.Find(Intake(injured, age), x => Cell(cells, x) > 0);
                        at = id != null ? System.Array.IndexOf(Ids, id) : -1;
                        known = false;
                    }
                    ward[i] = at;
                    if (at < 0) continue;
                    used[at]++;
                    if (!known) SetBed(em, p, h, at, now);
                }
                for (int i = 0; i < patients.Length; i++)
                {
                    var p = patients[i].m_Patient;
                    int at = ward[i], to = -1;
                    if (at < 0) // no emergency unit in this hospital: the ward with the most free beds, a specialised one only if there is no other
                    {
                        foreach (bool special in new[] { false, true })
                        {
                            for (int k = 0; k < beds.Length; k++)
                                if (cells[k] > 0 && System.Array.IndexOf(Specialised, Ids[k]) >= 0 == special && (to < 0 || beds[k] - used[k] > beds[to] - used[to])) to = k;
                            if (to >= 0) break;
                        }
                        if (to < 0) continue;
                    }
                    else
                    {
                        int stay = StayMinutes(Ids[at]);
                        bool done = stay > 0 && now - s_Beds[p].since >= (uint)(stay * OnSceneCareSystem.FramesPerGameMinute);
                        if (!done && used[at] <= beds[at]) continue;
                        var (hurt, years) = PatientKind(em, p);
                        int health = em.TryGetComponent(p, out Citizen c) ? c.m_Health : 50;
                        // ponytail: one in ten sick patients counts as infectious, the game has no such data
                        foreach (var id in NextWards(Ids[at], hurt, IsChild(years), health, !hurt && p.Index % 10 == 0))
                        {
                            int k = System.Array.IndexOf(Ids, id);
                            if (k != at && used[k] < beds[k]) { to = k; break; }
                        }
                        if (to < 0 && adultsOnly)
                            foreach (var id in OwnWards[Children]) { int k = System.Array.IndexOf(Ids, id); if (k != at && used[k] < beds[k]) { to = k; break; } }
                        if (to < 0) continue; // every fitting ward is full: waits here
                        used[at]--;
                    }
                    used[to]++;
                    SetBed(em, p, h, to, now);
                }
            }
            foreach (var p in new List<Entity>(s_Beds.Keys)) if (!seen.Contains(p)) s_Beds.Remove(p);
        }

        /// <summary>Also moves the ambulance tag, so the emergency unit's ambulance share is free again.</summary>
        private static void SetBed(EntityManager em, Entity patient, Entity h, int ward, uint now)
        {
            s_Beds[patient] = (h, ward, now);
            if (em.TryGetComponent(patient, out ByAmbulance b) && b.m_Hospital == h && b.m_Ward != ward) em.SetComponentData(patient, new ByAmbulance { m_Hospital = h, m_Ward = ward });
        }

        /// <summary>Medical resus beds taken: patients in them, patients on the way and beds still blocked.</summary>
        private static int ResusUsed(EntityManager em, Entity h)
        {
            var taken = new HashSet<Entity>();
            bool Tagged(Entity p) => em.TryGetComponent(p, out ByAmbulance b) && b.m_Hospital == h && b.m_Ward == Resus;
            if (em.HasBuffer<Patient>(h))
            {
                var patients = em.GetBuffer<Patient>(h, true);
                for (int i = 0; i < patients.Length; i++) if (Tagged(patients[i].m_Patient)) taken.Add(patients[i].m_Patient);
            }
            using var q = em.CreateEntityQuery(ComponentType.ReadOnly<Game.Vehicles.Ambulance>(), ComponentType.Exclude<Game.Common.Deleted>(), ComponentType.Exclude<Game.Tools.Temp>());
            using var ambulances = q.ToComponentDataArray<Game.Vehicles.Ambulance>(Allocator.Temp);
            foreach (var a in ambulances)
                if ((a.m_State & Game.Vehicles.AmbulanceFlags.Transporting) != 0 && Tagged(a.m_TargetPatient)) taken.Add(a.m_TargetPatient);
            uint now = s_Instance.m_Sim.frameIndex;
            foreach (var kv in s_ResusHold) if (kv.Value.hospital == h && now < kv.Value.until) taken.Add(kv.Key);
            return taken.Count;
        }

        private static bool ResusFull(EntityManager em, Entity h)
        {
            if (!TryPlan(em, h, out var w)) return false;
            var plan = w.m_Plan.ToString();
            var cells = Usable(plan);
            if (cells[Resus] == 0) return false;
            var shares = plan.Split('|')[6].Split(',');
            int share = Resus < shares.Length && int.TryParse(shares[Resus], out int n) ? n : 50;
            return ResusUsed(em, h) >= ResusLimit(Beds(cells[Resus], BedLimit(em, h), Sum(cells)), share);
        }

        /// <summary>Index (in <see cref="Ids"/>) of the ward that receives this patient: the specialised one if the hospital
        /// has it (medical resus: with a free bed), else its intake ward; -1 without a plan.</summary>
        public static int ReceivingWard(EntityManager em, Entity hospital, AmpdsCode code, bool injured, CitizenAge age)
        {
            if (!TryPlan(em, hospital, out _)) return -1;
            var id = WardsFor(code, injured, age).Find(x => WardFree(em, hospital, x))
                ?? System.Array.Find(Intake(injured, age), x => WardFree(em, hospital, x));
            return id == null ? -1 : System.Array.IndexOf(Ids, id);
        }

        /// <summary>Trauma bay or medical resus: patients for these beds travel with an emergency doctor if one is free.</summary>
        public static bool IsResus(int ward) => ward >= 0 && (Ids[ward] == "tra" || Ids[ward] == "res");

        /// <summary>Ward of this patient at <paramref name="hospital"/>: the one assigned on departure, else the one that would receive them.</summary>
        private static int WardOf(EntityManager em, Entity hospital, AmpdsCode code, Entity patient)
        {
            if (TryPlan(em, hospital, out _) && em.TryGetComponent(patient, out ByAmbulance b) && b.m_Hospital == hospital) return b.m_Ward;
            var (injured, age) = PatientKind(em, patient);
            return ReceivingWard(em, hospital, code, injured, age);
        }

        /// <summary>Whether this patient gets a resus bed at <paramref name="hospital"/>.</summary>
        public static bool ResusAt(EntityManager em, Entity hospital, AmpdsCode code, Entity patient) => IsResus(WardOf(em, hospital, code, patient));

        /// <summary>Beds ambulance patients may fill: their share of the ward plus half of the walk-in share.</summary>
        public static int AmbulanceLimit(int beds, int share)
        {
            int amb = (int)System.Math.Round(beds * math.clamp(share, 0, 100) / 100.0, System.MidpointRounding.AwayFromZero);
            return amb + (beds - amb) / 2;
        }

        // ponytail: patients still on the way are not counted, so a ward can overshoot by a few
        public static bool AmbulanceFull(EntityManager em, Entity h, int ward)
        {
            if (ward < 0 || !TryPlan(em, h, out var w) || !em.HasBuffer<Patient>(h)) return false;
            if (ward == Resus) return ResusFull(em, h);
            var plan = w.m_Plan.ToString();
            var parts = plan.Split('|');
            if (parts.Length < 8) return false;
            var shares = parts[6].Split(',');
            if (ward >= shares.Length || !int.TryParse(shares[ward], out int share)) return false;
            int used = 0;
            var patients = em.GetBuffer<Patient>(h, true);
            for (int i = 0; i < patients.Length; i++)
                if (em.TryGetComponent(patients[i].m_Patient, out ByAmbulance b) && b.m_Hospital == h && b.m_Ward == ward) used++;
            var cells = Usable(plan);
            return used >= AmbulanceLimit(Beds(cells[ward], BedLimit(em, h), Sum(cells)), share);
        }

        /// <summary>"Never refuse trauma and ICU" switch of the plan: severe patients are taken even when closed or full.</summary>
        private static bool NeverRefuses(EntityManager em, Entity h)
        {
            if (!TryPlan(em, h, out var w)) return false;
            var parts = w.m_Plan.ToString().Split('|');
            return parts.Length > 4 && parts[4] == "1";
        }

        // ---- university hospital: a switch of the plan ----
        /// <summary>Share of the cardiac arrest patients who would die on scene that the way to a university hospital saves.</summary>
        public const float UniversityRescue = 0.25f;
        /// <summary>Health a critical patient (Delta, Echo) gains there. The vanilla death roll is (10 - health / 10)² + 8: at health 10 this cuts it from 89 to 33.</summary>
        public const int UniversityHealth = 40;

        /// <summary>Metres (straight line) a university hospital may be farther than the nearest other one: about 3 to 4 minutes of driving.</summary>
        public const float UniversityDetour = 3000f;

        private static bool University(string plan) { var p = plan.Split('|'); return p.Length > 9 && p[9] == "1"; }
        public static bool IsUniversity(EntityManager em, Entity h) => TryPlan(em, h, out var w) && University(w.m_Plan.ToString());

        /// <summary>Whether this critical patient, still on scene, would be taken to a university hospital (same choice as AmbulanceReturnSystem).</summary>
        public static bool UniversityAwaits(EntityManager em, AmpdsCode code, Entity patient, float3 from, Entity station) =>
            ExpectedHospital(em, code, patient, from, station, false) is var h && h != Entity.Null && IsUniversity(em, h);

        /// <summary>Whether this patient, still on scene, would get a resus bed. ponytail: an estimate, the hospital is only chosen on departure.</summary>
        public static bool ResusAwaits(EntityManager em, AmpdsCode code, Entity patient, float3 from, Entity station) =>
            ExpectedHospital(em, code, patient, from, station, true) is var h && h != Entity.Null && ResusAt(em, h, code, patient);

        /// <summary>Nearest hospital with a specialised ward for the patient; with <paramref name="any"/>, else the nearest that takes them.</summary>
        private static Entity ExpectedHospital(EntityManager em, AmpdsCode code, Entity patient, float3 from, Entity station, bool any)
        {
            if (!Mod.Setting.WardPlanning) return Entity.Null;
            var (injured, age) = PatientKind(em, patient);
            var callCity = Cities.At(em, from);
            foreach (var ward in WardsFor(code, injured, age))
            {
                var h = FindWardHospital(em, ward, code, injured, age, from, callCity, station);
                if (h != Entity.Null) return h;
            }
            return any ? FindWardHospital(em, null, code, injured, age, from, callCity, station) : Entity.Null;
        }

        /// <summary>Whether the ambulance ward share of this hospital sends this patient elsewhere.</summary>
        public static bool Refuses(EntityManager em, Entity h, AmpdsCode code, bool injured, CitizenAge age)
        {
            if (!TryPlan(em, h, out var w)) return false;
            var plan = w.m_Plan.ToString();
            if (!Suits(plan, code, injured, age)) return true; // not this hospital's kind of patient, whatever the switch says
            var cells = Usable(plan);
            int group = PatientGroup(cells, injured, age);
            if (code != null && code.Level >= AmpdsLevel.Delta && NeverRefuses(em, h)) return false;
            int ward = ReceivingWard(em, h, code, injured, age);
            return GroupFull(em, h, cells, group) || (ward < 0 ? !injured && ResusFull(em, h) : AmbulanceFull(em, h, ward)); // no ward left: its only fitting ward is a full medical resus
        }

        private static readonly string[] Specialised = { "tra", "res", "bur", "car", "str", "mat", "iso" };

        /// <summary>
        /// Whether this plan has a ward meant for the patient, full or not: an emergency unit for injured or sick, or the special
        /// ward of the code. Severe injuries fit a trauma bay, births a maternity ward and so on; nobody else goes there.
        /// </summary>
        public static bool Suits(string plan, AmpdsCode code, bool injured, CitizenAge age)
        {
            if (!Takes(plan, injured, age)) return false;
            var cells = Usable(plan);
            bool Has(string id) => Cell(cells, id) > 0;
            if (System.Array.Exists(Intake(injured, age), Has) || WardsFor(code, injured, age).Exists(Has)) return true;
            return !System.Array.Exists(Specialised, Has) && !System.Array.Exists(IntakeInjured, Has) && !System.Array.Exists(IntakeSickChild, Has); // only normal beds: still being drawn
        }

        /// <summary>As above for a hospital; one without a plan suits everyone.</summary>
        public static bool Suits(EntityManager em, Entity h, AmpdsCode code, Entity patient)
        {
            if (!TryPlan(em, h, out var w)) return true;
            var (injured, age) = PatientKind(em, patient);
            return Suits(w.m_Plan.ToString(), code, injured, age);
        }

        // ---- specialty: the emergency units decide who a hospital treats; shared beds are split by their tiles ----
        public const int Injured = 0, Sick = 1, Children = 2;
        private static int Cell(int[] cells, string id) => cells[System.Array.IndexOf(Ids, id)];
        private static readonly string[] SharedWards = { "gen", "icu", "imc", "sur" };
        private static readonly string[][] OwnWards = { new[] { "acc", "tra", "min", "bur" }, new[] { "emu", "res", "car", "str", "iso", "mat" }, new[] { "kid", "ped" } };

        private static bool IsChild(CitizenAge age) => age == CitizenAge.Child || age == CitizenAge.Teen;

        /// <summary>Children's hospital: a children's emergency and no emergency unit for adults. Its accident unit and resus room are for children too.</summary>
        public static bool ChildrenOnly(int[] cells) => Cell(cells, "kid") > 0 && Cell(cells, "ed") == 0 && Cell(cells, "emu") == 0;

        /// <summary>The player switched children off for this hospital (a children's hospital has no such switch).</summary>
        private static bool NoChildren(string plan, int[] cells) { var p = plan.Split('|'); return p.Length > 8 && p[8] == "1" && !ChildrenOnly(cells); }

        /// <summary>Cells as patients can use them: with children switched off the children's wards are normal beds.</summary>
        private static int[] Usable(string plan)
        {
            var n = Count(plan);
            if (!NoChildren(plan, n)) return n;
            int kid = System.Array.IndexOf(Ids, "kid"), ped = System.Array.IndexOf(Ids, "ped");
            n[System.Array.IndexOf(Ids, "gen")] += n[kid] + n[ped];
            n[kid] = n[ped] = 0;
            return n;
        }

        /// <summary>
        /// Whether the hospital treats this patient at all: a children's hospital only children and teens; children only where
        /// there is a children's ward and they are not switched off; then the emergency units decide.
        /// </summary>
        public static bool Takes(string plan, bool injured, CitizenAge age)
        {
            var raw = Count(plan);
            var w = Weights(raw);
            if (IsChild(age))
            {
                if (NoChildren(plan, raw)) return false;
                if (Cell(raw, "kid") + Cell(raw, "ped") == 0 && w[0] + w[1] + w[2] > 0) return false;
            }
            else if (ChildrenOnly(raw)) return false;
            var cells = Usable(plan);
            return Admits(cells, PatientGroup(cells, injured, age));
        }

        /// <summary>Injured patients (any age) are Injured; sick children are Children when the plan has a children's emergency, else Sick.</summary>
        public static int PatientGroup(int[] cells, bool injured, CitizenAge age) =>
            injured ? Injured : IsChild(age) && Cell(cells, "kid") > 0 ? Children : Sick;

        /// <summary>Tile weights of the emergency units per group; an A&E counts half injured, half sick.</summary>
        public static float[] Weights(int[] cells)
        {
            float ed = Cell(cells, "ed") * 0.5f, sick = Cell(cells, "emu") + Cell(cells, "res") + ed, kid = Cell(cells, "kid");
            if (ChildrenOnly(cells)) { kid += sick; sick = 0f; } // no sick adults here: their share is the children's
            return new[] { Cell(cells, "acc") + Cell(cells, "tra") + ed, sick, kid };
        }

        /// <summary>A plan without any emergency unit takes everyone (still being drawn).</summary>
        public static bool Admits(int[] cells, int group)
        {
            var w = Weights(cells);
            return w[0] + w[1] + w[2] <= 0 || w[group] > 0;
        }

        /// <summary>Beds a group may fill: its own wards plus its tile share of the shared wards (and half the A&E per adult group).</summary>
        public static int GroupLimit(int own, int shared, float weight, float total) =>
            own + (total <= 0 ? shared : (int)System.Math.Round(shared * weight / total, System.MidpointRounding.AwayFromZero));

        public static int GroupLimit(int[] cells, int cap, int group)
        {
            var w = Weights(cells);
            int shared = 0, own = 0, total = Sum(cells);
            foreach (var id in SharedWards) shared += Beds(Cell(cells, id), cap, total);
            foreach (var id in OwnWards[group]) own += Beds(Cell(cells, id), cap, total);
            if (group == Children && ChildrenOnly(cells)) foreach (var id in OwnWards[Sick]) own += Beds(Cell(cells, id), cap, total);
            if (group != Children) own += Beds(Cell(cells, "ed"), cap, total) / 2;
            return GroupLimit(own, shared, w[group], w[0] + w[1] + w[2]);
        }

        private static bool GroupFull(EntityManager em, Entity h, int[] cells, int group)
        {
            var w = Weights(cells);
            if (w[0] + w[1] + w[2] <= 0 || !em.HasBuffer<Patient>(h)) return false;
            var patients = em.GetBuffer<Patient>(h, true);
            int used = 0;
            for (int i = 0; i < patients.Length; i++)
            {
                var (inj, age) = PatientKind(em, patients[i].m_Patient);
                if (PatientGroup(cells, inj, age) == group) used++;
            }
            return used >= GroupLimit(cells, BedLimit(em, h), group);
        }

        /// <summary>
        /// Nearest hospital with <paramref name="ward"/> (null: any hospital, planned or not) that takes the patient now: open,
        /// with a free bed and ambulance share left, or, for a severe patient, one that never refuses. Entity.Null if none.
        /// With a <paramref name="station"/>, hospitals are ordered by <see cref="Cities.HospitalRank"/> first. Severe patients
        /// then prefer university hospitals up to <see cref="UniversityDetour"/> farther away.
        /// </summary>
        // ponytail: straight-line distance like FindNearestHospital
        public static Entity FindWardHospital(EntityManager em, string ward, AmpdsCode code, bool injured, CitizenAge age, float3 from, Entity callCity = default, Entity station = default, System.Func<Entity, bool> skip = null)
        {
            using var q = em.CreateEntityQuery(ComponentType.ReadOnly<Hospital>(), ComponentType.ReadOnly<Patient>(), ComponentType.ReadOnly<Game.Objects.Transform>(), ComponentType.Exclude<Game.Common.Deleted>(), ComponentType.Exclude<Game.Tools.Temp>());
            using var hs = q.ToEntityArray(Allocator.Temp);
            var kind = injured ? HospitalFlags.CanCureInjury : HospitalFlags.CanCureDisease;
            bool severe = code != null && code.Level >= AmpdsLevel.Delta;
            Entity best = Entity.Null; float bestD = float.MaxValue;
            foreach (var h in hs)
            {
                if (ward != null && !WardFree(em, h, ward) || skip != null && skip(h)) continue;
                if (!Mod.Setting.OutsideHospitals && HospitalSelectionSystem.IsOutside(em, h)) continue;
                var hospital = em.GetComponentData<Hospital>(h);
                bool planned = TryPlan(em, h, out var plan);
                if (planned && !Suits(plan.m_Plan.ToString(), code, injured, age)) continue; // also when it never refuses severe cases
                bool open = (planned ? (Drop(em, h) & kind) == 0 : (hospital.m_Flags & kind) != 0) && HospitalSelectionSystem.CanAcceptPatients(hospital);
                if (!(severe && NeverRefuses(em, h)) && (!open || Refuses(em, h, code, injured, age))) continue;
                float d = math.distance(from, em.GetComponentData<Game.Objects.Transform>(h).m_Position);
                d += 1000000f * Cities.HospitalRank(em, callCity, station, h);
                if (severe && !IsUniversity(em, h)) d += UniversityDetour;
                if (d < bestD) { bestD = d; best = h; }
            }
            return best;
        }

        /// <summary>Per built ward: name, beds, all patients in it, those brought by ambulance and their limit (selected-hospital window).</summary>
        public static void WardStats(EntityManager em, Entity h, List<(string name, int beds, int patients, int used, int limit)> into)
        {
            foreach (var (i, beds, patients, used, limit) in WardLoads(em, h))
                into.Add((Mod.T(Names[i, 0], Names[i, 1], Names[i, 2], Names[i, 3]), beds, patients, used, limit));
        }

        /// <summary>As <see cref="WardStats"/>, with the index in <see cref="Ids"/>. Empty without a plan.</summary>
        private static List<(int ward, int beds, int patients, int used, int limit)> WardLoads(EntityManager em, Entity h)
        {
            var into = new List<(int, int, int, int, int)>();
            if (!TryPlan(em, h, out var w) || !em.HasBuffer<Patient>(h)) return into;
            var plan = w.m_Plan.ToString();
            var parts = plan.Split('|');
            if (parts.Length < 8) return into;
            var shares = parts[6].Split(',');
            var cells = Count(plan);
            var patients = em.GetBuffer<Patient>(h, true);
            int cap = BedLimit(em, h);
            var used = new int[cells.Length]; var all = new int[cells.Length];
            for (int i = 0; i < patients.Length; i++)
                if (s_Beds.TryGetValue(patients[i].m_Patient, out var bed) && bed.hospital == h && bed.ward < all.Length) all[bed.ward]++;
            for (int i = 0; i < patients.Length; i++)
                if (em.TryGetComponent(patients[i].m_Patient, out ByAmbulance b) && b.m_Hospital == h && b.m_Ward >= 0 && b.m_Ward < used.Length) used[b.m_Ward]++;
            for (int ward = 0; ward < cells.Length; ward++)
            {
                if (cells[ward] == 0) continue;
                int beds = Beds(cells[ward], cap, Sum(cells)), share = ward < shares.Length && int.TryParse(shares[ward], out int n) ? n : 50;
                if (ward == Resus) { int taken = ResusUsed(em, h); into.Add((ward, math.min(beds, MaxResusBeds), math.max(all[ward], taken), taken, ResusLimit(beds, share))); }
                else into.Add((ward, beds, all[ward], used[ward], AmbulanceLimit(beds, share)));
            }
            return into;
        }

        /// <summary>Test plan: 4 cells of each ward.</summary>
        private static string TestPlan(bool noChildren, params string[] wards)
        {
            string grid = ""; foreach (var id in wards) grid += new string((char)('a' + System.Array.IndexOf(Ids, id)), 4);
            return $"1|e|0|0|1|*||{grid}|{(noChildren ? 1 : 0)}";
        }

        private static int[] KidOnly() { var c = new int[Ids.Length]; c[System.Array.IndexOf(Ids, "kid")] = 4; return c; }

        public static void SelfCheck()
        {
            // plans saved before the switch existed have no tenth field
            if (University(TestPlan(false, "ed")) || University(TestPlan(false, "ed") + "|0") || !University(TestPlan(false, "ed") + "|1")) Log.Error("wards SelfCheck: university switch");
            string kids = TestPlan(false, "kid", "acc", "ped", "res", "gen"), trauma = TestPlan(false, "acc", "tra", "gen"),
                general = TestPlan(false, "ed", "ped", "kid", "gen"), adults = TestPlan(true, "ed", "ped", "kid", "gen");
            foreach (var injured in new[] { true, false })
                if (!Takes(kids, injured, CitizenAge.Teen) || Takes(kids, injured, CitizenAge.Adult) || Takes(trauma, injured, CitizenAge.Child) || Takes(trauma, injured, CitizenAge.Adult) != injured
                    || !Takes(general, injured, CitizenAge.Child) || !Takes(general, injured, CitizenAge.Adult) || Takes(adults, injured, CitizenAge.Child) || !Takes(adults, injured, CitizenAge.Elderly))
                    Log.Error("wards SelfCheck: wrong hospital for children or adults");
            if (string.Join(",", System.Array.FindAll(Ids, x => IsResus(System.Array.IndexOf(Ids, x)))) != "tra,res" || IsResus(-1)
                || ResusLimit(20, 100) != 2 || ResusLimit(2, 100) != 2 || ResusLimit(1, 0) != 1) Log.Error("wards SelfCheck: resus beds");
            if (NextWards("tra", true, false, 10, false)[0] != "sur" || NextWards("kid", false, true, 60, false)[0] != "ped" || NextWards("emu", false, false, 10, false)[0] != "micu"
                || NextWards("ed", false, false, 60, false)[0] != "gen" || NextWards("ed", false, false, 60, true)[0] != "iso" || NextWards("icu", false, false, 10, false)[0] != "imc") Log.Error("wards SelfCheck: transfers");
            var burn = new AmpdsCode { Protocol = 7, Level = AmpdsLevel.Delta };
            AmpdsCode Code(int protocol, AmpdsLevel level) => new AmpdsCode { Protocol = protocol, Level = level };
            string birth = TestPlan(false, "mat", "ped", "sur", "gen"), bay = TestPlan(false, "tra", "gen"), burns = TestPlan(false, "bur", "gen");
            const CitizenAge adult = CitizenAge.Adult;
            if (Suits(trauma, Code(10, AmpdsLevel.Delta), false, adult) || !Suits(trauma, Code(17, AmpdsLevel.Alpha), true, adult) // accident unit: every injury, no illness
                || Suits(bay, Code(17, AmpdsLevel.Alpha), true, adult) || !Suits(bay, Code(17, AmpdsLevel.Delta), true, adult) // trauma bay alone: severe injuries
                || Suits(burns, Code(17, AmpdsLevel.Delta), true, adult) || !Suits(burns, burn, true, adult)
                || Suits(birth, Code(1, AmpdsLevel.Alpha), false, adult) || !Suits(birth, Code(24, AmpdsLevel.Alpha), false, adult) || Suits(birth, null, false, adult)
                || !Suits(TestPlan(false, "gen"), null, false, adult) || !Suits(general, null, true, CitizenAge.Child)) Log.Error("wards SelfCheck: wrong patients for special wards");
            // one of four floors filled = all beds; all four filled = the same beds, spread out
            if (Beds(35, 25, 35) != 25 || Beds(140, 25, 140) != 25 || Beds(35, 25, 140) != 6 || AmbulanceLimit(10, 0) != 5 || AmbulanceLimit(10, 100) != 10 || AmbulanceLimit(10, 60) != 8 || AmbulanceLimit(0, 50) != 0
                || string.Join(",", WardsFor(burn, true, CitizenAge.Adult)) != "bur,tra"
                || string.Join(",", WardsFor(new AmpdsCode { Protocol = 1, Level = AmpdsLevel.Alpha }, false, CitizenAge.Child)) != "kid,ped"
                || GroupLimit(0, 30, 2, 3) != 20 || GroupLimit(5, 30, 1, 3) != 15 || GroupLimit(0, 9, 0, 0) != 9
                || !Admits(KidOnly(), Children) || Admits(KidOnly(), Injured) || Admits(KidOnly(), Sick)
                || PatientGroup(KidOnly(), false, CitizenAge.Child) != Children || PatientGroup(KidOnly(), true, CitizenAge.Child) != Injured)
                Log.Error("wards SelfCheck failed");
        }

        // ward names in the order of Ids: de, en, fr, es (as NAMES / WARDS in wards.tsx)
        private static readonly string[,] Names = {
            { "Zentrale Notaufnahme", "Emergency dept (A&E)", "Urgences (SAU)", "Urgencias" }, { "Unfallambulanz", "Accident unit", "Urgences traumatologiques", "Urgencias de trauma" },
            { "Internistische Notaufnahme", "Emergency unit (medical)", "Urgences médicales", "Urgencias médicas" }, { "Erstversorgung leicht", "Minor injuries", "Urgences légères", "Urgencias menores" },
            { "Normalstation", "General ward", "Médecine générale", "Planta general" }, { "Schockraum Trauma", "Trauma bay", "Déchocage traumatologie", "Box vital trauma" },
            { "Schockraum Innere", "Medical resus", "Déchocage médical", "Box vital médico" }, { "Intensivstation", "ICU", "Réanimation", "UCI" },
            { "Internistische ITS", "MICU (medical ICU)", "Réanimation médicale", "UCI médica" }, { "Intermediate Care", "IMC step-down", "Soins continus", "Cuidados intermedios" },
            { "Stroke Unit", "Stroke unit", "Unité neurovasculaire", "Unidad de ictus" }, { "Chest Pain Unit", "Cardiac unit", "Cardiologie (USIC)", "Unidad coronaria" },
            { "Brandverletzte", "Burns unit", "Centre des brûlés", "Unidad de quemados" }, { "OP / Chirurgie", "Surgery / OR", "Bloc opératoire", "Quirófano" },
            { "Kinderklinik", "Paediatrics", "Pédiatrie", "Pediatría" }, { "Geburtshilfe", "Maternity", "Maternité", "Maternidad" }, { "Isolation", "Isolation", "Isolement", "Aislamiento" },
            { "Kindernotaufnahme", "Children's emergency", "Urgences pédiatriques", "Urgencias pediátricas" },
        };
        private static readonly string[] IntakeInjured = { "acc", "ed", "min" }, IntakeSick = { "emu", "ed" }, IntakeSickChild = { "kid", "emu", "ed" };
        /// <summary>Wards for arriving patients without a specialised one. Trauma bay, resus, burns, cardiac, stroke, maternity and isolation only get their own patients (<see cref="WardsFor"/>).</summary>
        private static string[] Intake(bool injured, CitizenAge age) => injured ? IntakeInjured : IsChild(age) ? IntakeSickChild : IntakeSick;

        /// <summary>Name of the ward that receives this patient; "" without a plan.</summary>
        private static string UnitLabel(EntityManager em, Entity hospital, AmpdsCode code, Entity patient)
        {
            int i = WardOf(em, hospital, code, patient);
            return i < 0 ? "" : Mod.T(Names[i, 0], Names[i, 1], Names[i, 2], Names[i, 3]);
        }

        /// <summary>"Hospital · ward" for a transporting ambulance; just the name without a ward plan.</summary>
        public static string Destination(EntityManager em, Entity ambulance, string hospitalName, AmpdsCode code)
        {
            var target = em.GetComponentData<Game.Common.Target>(ambulance).m_Target;
            var patient = em.TryGetComponent(ambulance, out Game.Vehicles.Ambulance a) ? a.m_TargetPatient : Entity.Null;
            var unit = UnitLabel(em, target, code, patient);
            return unit == "" ? hospitalName : hospitalName + " · " + unit;
        }

        public static (bool injured, CitizenAge age) PatientKind(EntityManager em, Entity patient)
        {
            if (patient == Entity.Null) return (false, CitizenAge.Adult);
            bool injured = em.TryGetComponent(patient, out HealthProblem hp) && (hp.m_Flags & HealthProblemFlags.Injured) != 0;
            return (injured, em.TryGetComponent(patient, out Citizen c) ? c.GetAge() : CitizenAge.Adult);
        }

        private void Publish(bool force = false)
        {
            var em = EntityManager;
            var eco = Eco();
            s_Skills = eco.m_Skills.ToString();
            em.TryGetComponent(m_City.City, out Game.City.PlayerMoney money);
            var sb = new StringBuilder(1024);
            sb.Append("{\"money\":").Append(money.m_Unlimited ? 999999999 : money.money)
              .Append(",\"rp\":").Append(eco.m_Rp).Append(",\"calls\":").Append(eco.m_Calls)
              .Append(",\"last\":\"").Append(m_Gain).Append("\",\"skills\":\"").Append(s_Skills).Append("\",\"plans\":{");
            using var q = em.CreateEntityQuery(ComponentType.ReadOnly<HospitalWards>(), ComponentType.Exclude<Game.Common.Deleted>());
            using var es = q.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < es.Length; i++)
            {
                if (i > 0) sb.Append(',');
                // plan strings only hold [a-z0-9.|,*] so no escaping is needed
                sb.Append('"').Append(es[i].Index).Append(':').Append(es[i].Version).Append("\":\"").Append(em.GetComponentData<HospitalWards>(es[i]).m_Plan.ToString()).Append('"');
            }
            // dashboard widgets: ambulance patients and their limit per ward id over all hospitals; planned hospitals closed for ambulances (1 = by hand, 2 = overcrowded)
            var used = new int[Ids.Length]; var limit = new int[Ids.Length];
            var closed = new StringBuilder();
            foreach (var h in es)
            {
                if (!TryPlan(em, h, out var w)) continue;
                foreach (var l in WardLoads(em, h)) { used[l.ward] += l.used; limit[l.ward] += l.limit; }
                var parts = w.m_Plan.ToString().Split('|');
                int why = parts.Length > 3 && parts[3] == "1" ? 1 : AutoClosed(em, h) ? 2 : 0;
                if (why > 0) closed.Append(closed.Length > 0 ? "," : "").Append('"').Append(h.Index).Append(':').Append(h.Version).Append("\":").Append(why);
            }
            sb.Append("},\"loads\":{");
            bool first = true;
            for (int i = 0; i < Ids.Length; i++)
            {
                if (limit[i] == 0 && used[i] == 0) continue;
                sb.Append(first ? "\"" : ",\"").Append(Ids[i]).Append("\":[").Append(used[i]).Append(',').Append(limit[i]).Append(']');
                first = false;
            }
            sb.Append("},\"closed\":{").Append(closed).Append("}}");
            var json = sb.ToString();
            if (!force && json == m_Last) return;
            m_Last = json;
            m_Data.Update(json);
        }
    }
}
