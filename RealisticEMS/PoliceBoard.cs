using Colossal.Entities;
using Colossal.UI.Binding;
using Game.Buildings;
using Game.Common;
using Game.Events;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Game.Vehicles;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using PoliceCar = Game.Vehicles.PoliceCar;
using PoliceStation = Game.Buildings.PoliceStation;

namespace RealisticEMS
{
    /// <summary>Police statistics history, same layout as EmsHistory (StatLog.Save); on the city entity so it is saved with the city.</summary>
    public struct PolHistory : IBufferElementData, Colossal.Serialization.Entities.ISerializable
    {
        public int v;
        public void Serialize<TWriter>(TWriter writer) where TWriter : Colossal.Serialization.Entities.IWriter => writer.Write(v);
        public void Deserialize<TReader>(TReader reader) where TReader : Colossal.Serialization.Entities.IReader => reader.Read(out v);
    }

    public partial class DispatchUISystem
    {
        /// <summary>
        /// Rolling statistics of one app (AMB or POL): one game day of samples, 7 days of day-samples, response times and call counters.
        /// Per sample: onCall, returning, total, used, capacity (beds / jail cells), new calls, new calls per level (E D C B A O), arrivals within the target, arrivals.
        /// </summary>
        private sealed class StatLog
        {
            public const int HistoryLength = 256, ResponseLength = 200, WeekStep = 7, Stride = 14, Version = 1; // week: 256 samples of 7 day-samples = 7 game days
            private readonly Queue<int[]> m_History = new Queue<int[]>();
            private readonly Queue<int[]> m_Week = new Queue<int[]>(); // same layout; states averaged, counts summed over WeekStep samples
            private int[] m_WeekAcc = new int[Stride];
            private int m_WeekN, m_SampleOk, m_SampleArrived, m_TotalCalls, m_SampleCalls;
            private readonly int[] m_CallsByLevel = new int[6]; // E D C B A O, the order of the UI
            private readonly int[] m_SampleLevels = new int[6]; // same, for the current sample only
            private readonly Dictionary<string, int> m_Reasons = new Dictionary<string, int>();
            private readonly List<int> m_Response = new List<int>(); // game minutes from alarm to on scene, most recent last

            public void Clear()
            {
                m_History.Clear(); m_Week.Clear(); m_WeekAcc = new int[Stride]; m_Reasons.Clear(); m_Response.Clear();
                m_WeekN = m_SampleOk = m_SampleArrived = m_TotalCalls = m_SampleCalls = 0;
                System.Array.Clear(m_CallsByLevel, 0, 6); System.Array.Clear(m_SampleLevels, 0, 6);
            }

            public void NewCall() { m_TotalCalls++; m_SampleCalls++; }

            /// <summary>level 0 = Echo .. 5 = Omega.</summary>
            public void Coded(int level, string reason)
            {
                level = math.clamp(level, 0, 5);
                m_CallsByLevel[level]++; m_SampleLevels[level]++;
                m_Reasons[reason] = (m_Reasons.TryGetValue(reason, out var n) ? n : 0) + 1;
            }

            public void Arrived(int minutes, int target)
            {
                m_Response.Add(minutes); m_SampleArrived++; if (minutes <= target) m_SampleOk++;
                if (m_Response.Count > ResponseLength) m_Response.RemoveAt(0);
            }

            public void Sample(int onCall, int returning, int total, int used, int capacity)
            {
                m_History.Enqueue(new[] { onCall, returning, total, used, capacity, m_SampleCalls }.Concat(m_SampleLevels).Concat(new[] { m_SampleOk, m_SampleArrived }).ToArray());
                m_SampleCalls = m_SampleOk = m_SampleArrived = 0; System.Array.Clear(m_SampleLevels, 0, 6);
                while (m_History.Count > HistoryLength) m_History.Dequeue();
                var last = m_History.Last();
                for (int i = 0; i < Stride; i++) m_WeekAcc[i] += last[i];
                if (++m_WeekN < WeekStep) return;
                for (int i = 0; i < 5; i++) m_WeekAcc[i] = (int)math.round(m_WeekAcc[i] / (float)WeekStep); // states: mean; counts stay summed
                m_Week.Enqueue(m_WeekAcc); m_WeekAcc = new int[Stride]; m_WeekN = 0;
                while (m_Week.Count > HistoryLength) m_Week.Dequeue();
            }

            /// <summary>[version, history count, week count, week step count, Stride week accumulators, history ints, week ints]</summary>
            public List<int> Save()
            {
                var b = new List<int> { Version, m_History.Count, m_Week.Count, m_WeekN };
                b.AddRange(m_WeekAcc);
                foreach (var row in m_History.Concat(m_Week)) b.AddRange(row);
                return b;
            }

            /// <summary>Unknown or damaged layout: stays empty.</summary>
            public void Load(IReadOnlyList<int> b)
            {
                if (b.Count < 4 + Stride || b[0] != Version) return;
                int nh = b[1], nw = b[2], i = 4 + Stride;
                if (nh < 0 || nw < 0 || nh > HistoryLength || nw > HistoryLength || b.Count != i + (nh + nw) * Stride) return;
                m_WeekN = math.clamp(b[3], 0, WeekStep - 1);
                for (int k = 0; k < Stride; k++) m_WeekAcc[k] = b[4 + k];
                int[] Row() { var row = new int[Stride]; for (int k = 0; k < Stride; k++) row[k] = b[i++]; return row; }
                for (int k = 0; k < nh; k++) m_History.Enqueue(Row());
                for (int k = 0; k < nw; k++) m_Week.Enqueue(Row());
            }

            public void Write(IJsonWriter w)
            {
                w.TypeBegin("ems.Stats");
                Prop(w, "calls", m_TotalCalls);
                Prop(w, "sampleMinutes", (int)math.round(SampleFrames / OnSceneCareSystem.FramesPerGameMinute));
                w.PropertyName("history"); Ints(w, m_History.SelectMany(x => x).ToList());
                w.PropertyName("week"); Ints(w, m_Week.SelectMany(x => x).ToList());
                w.PropertyName("levels"); Ints(w, m_CallsByLevel);
                w.PropertyName("response"); Ints(w, m_Response);
                var top = m_Reasons.OrderByDescending(kv => kv.Value).Take(6).ToList();
                w.PropertyName("reasons"); w.ArrayBegin((uint)top.Count);
                foreach (var kv in top) { w.TypeBegin("ems.Reason"); Prop(w, "reason", kv.Key); Prop(w, "n", kv.Value); w.TypeEnd(); }
                w.ArrayEnd();
                w.TypeEnd();
            }

            internal static void SelfCheck()
            {
                void Expect(bool ok, string what) { if (!ok) Log.Error("StatLog self-check failed: " + what); }
                var a = new StatLog();
                a.NewCall(); a.Coded(2, "x"); a.Arrived(10, 15); a.Arrived(20, 15);
                for (int k = 0; k < WeekStep + 1; k++) a.Sample(k, 1, 9, 2, 4);
                var b = new StatLog(); b.Load(a.Save());
                Expect(b.Save().SequenceEqual(a.Save()), "save/load round trip");
                Expect(a.m_Week.Count == 1 && a.m_History.Count == WeekStep + 1, "week sample after WeekStep samples");
                Expect(a.m_History.First()[6 + 2] == 1 && a.m_History.First()[12] == 1 && a.m_History.First()[13] == 2, "level and response counted in the first sample");
                var c = new StatLog(); c.Load(new List<int> { 99 }); Expect(c.Save().Count == 4 + Stride, "bad layout loads empty");
            }
        }

        // ---- POL app (ems-panel.tsx, app "pol"): police snapshot in the same shape as realisticEMS.state ----
        // vehicles = patrol cars, hospitals = police stations with jail cells (beds = cells), stations = police stations, stats = police history.

        private RawValueBinding m_PolState;
        private EntityQuery m_PoliceStations, m_RouteStations;
        private readonly List<PatrolWaypoint> m_RouteWps = new List<PatrolWaypoint>();
        private string m_App = "home"; // app open in the panel; the police snapshot is only built while POL shows
        private readonly StatLog m_Ems = new StatLog(), m_Pol = new StatLog();
        private readonly Dictionary<Entity, (Entity site, uint since, bool arrived)> m_PolDispatch = new Dictionary<Entity, (Entity, uint, bool)>(); // car -> current call
        private readonly HashSet<Entity> m_PolCounted = new HashSet<Entity>(); // call sites already counted
        // Police call number P<yy><counter>, like the R-numbers of CallInfo. ponytail: not saved, restarts after loading.
        private readonly Dictionary<Entity, (string no, string addr)> m_PolCallInfo = new Dictionary<Entity, (string, string)>();
        private int m_PolYear = -1, m_PolCounter;

        private void CreatePolice()
        {
            m_PoliceStations = GetEntityQuery(ComponentType.ReadOnly<PoliceStation>(), ComponentType.ReadOnly<PrefabRef>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_RouteStations = GetEntityQuery(ComponentType.ReadOnly<PoliceStation>(), ComponentType.ReadOnly<PatrolRoute>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            AddBinding(m_PolState = new RawValueBinding(Group, "polState", WritePolice));
            CreateFire(); // FIRE app: fireState (FireBoard.cs)
            AddBinding(new TriggerBinding<string>(Group, "setApp", app => { m_App = app; PushApp(); }));
        }

        private void ClearPolice()
        {
            m_Pol.Clear(); m_PolDispatch.Clear(); m_PolCounted.Clear(); m_PolCallInfo.Clear(); m_PolYear = -1; m_PolCounter = 0;
        }

        private struct PolCallRef
        {
            public Entity Key; public bool Ems, Changed, Lights; public int Prio, Cars, ClearLeft; public string Code, Level, Reason, Phase;
        }

        /// <summary>
        /// The call a police car serves: an ambulance call it supports (ResponderDispatchSystem, keyed by patient)
        /// or a vanilla emergency (PoliceEmergencyRequest site with an AccidentSite: crime scene or traffic accident). Key Null = patrol / none.
        /// </summary>
        private PolCallRef PolCall(Entity car, PoliceCar p)
        {
            var em = EntityManager;
            var patient = m_Responders.PatientOf(car);
            if (patient != Entity.Null)
            {
                ResponderDispatchSystem.CodeByPatient.TryGetValue(patient, out var code);
                // AMPDS Echo/Delta -> P1, Charlie -> P2, Bravo -> P3, Alpha/Omega -> P4; the protocol may raise it (weapons, assault); cardiac arrest P0
                int prio = code == null ? 3 : code.Level >= AmpdsLevel.Delta ? 1 : code.Level == AmpdsLevel.Charlie ? 2 : code.Level == AmpdsLevel.Bravo ? 3 : 4;
                var (sfx, min) = AssistSuffix(code);
                if (code != null && code.P0) min = 0;
                prio = math.min(prio, min);
                var c = new PolCallRef { Key = patient, Ems = true, Prio = prio, Code = $"PD-P{prio}-{sfx}", Level = PoliceCallType.Level(prio),
                    Reason = Mod.T("Assistenz: ", "Assist: ") + (code?.Reason ?? Mod.T("Rettungsdienst", "ambulance")), Cars = math.max(1, code?.Police ?? 1), Lights = prio <= 3, ClearLeft = -1 };
                c.Phase = ResponderDispatchSystem.HeldAt.ContainsKey(car) ? Mod.T("Vor Ort, unterstützt den Rettungsdienst", "On scene, assisting the ambulance") : Mod.T("Anfahrt", "En route");
                return c;
            }
            var site = PoliceDispatchSystem.SiteOf(em, car);
            if (site == Entity.Null && (p.m_State & PoliceCarFlags.AccidentTarget) != 0 && em.TryGetComponent(car, out Target t)) site = t.m_Target;
            if (site == Entity.Null || !em.HasComponent<AccidentSite>(site) && !em.HasComponent<PoliceCall>(site)) return default;
            var type = PoliceDispatchSystem.Classify(em, site);
            bool ours = em.TryGetComponent(site, out PoliceCall call);
            int pr = ours ? call.m_Prio : type.Prio;
            uint now = m_Sim.frameIndex;
            int left = ours && call.m_ClearAt > now ? (int)math.ceil((call.m_ClearAt - now) / OnSceneCareSystem.FramesPerGameMinute) : -1;
            em.TryGetComponent(site, out AccidentSite a);
            string phase = left >= 0 ? Mod.T($"Lage gesichert, Abschluss in {left} min", $"Scene secured, done in {left} min", $"Lieux sécurisés, fin dans {left} min", $"Lugar asegurado, fin en {left} min")
                : (a.m_Flags & AccidentSiteFlags.Secured) != 0 ? Mod.T("Lage gesichert", "Scene secured")
                : (a.m_Flags & AccidentSiteFlags.CrimeScene) != 0 ? ((a.m_Flags & AccidentSiteFlags.CrimeFinished) != 0 ? Mod.T("Täter flüchtig", "Offender gone") : Mod.T("Tat im Gange", "Crime in progress"))
                : Mod.T("Anfahrt", "En route");
            return new PolCallRef { Key = site, Prio = pr, Code = type.Code(pr), Level = PoliceCallType.Level(pr), Reason = type.Reason, Cars = 1,
                Lights = pr <= 3, Changed = ours && (call.m_Flags & PoliceCall.Changed) != 0, ClearLeft = left, Phase = phase };
        }

        /// <summary>Assist suffix by AMPDS protocol, plus the highest priority that protocol needs at least (4 = none).</summary>
        private static (string sfx, int min) AssistSuffix(AmpdsCode code)
        {
            switch (code?.Protocol ?? 0)
            {
                case 4: return (Mod.T("KV", "ASLT"), 2);        // assault / sexual assault
                case 27: return (Mod.T("WAFFE", "WPN"), 1);     // stab / gunshot
                case 25: return ("PSY", 4);                     // psychiatric / suicide attempt
                case 9: return ("REA", 4);                      // cardiac arrest: first responder with AED
                case 29: return (Mod.T("VU", "RTC"), 3);        // traffic accident
                case 23: return ("INTOX", 4);                   // overdose / poisoning
                case 7: return (Mod.T("EXPL", "BURN"), 2);      // burns / explosion
                case 14: return (Mod.T("WASSER", "WATER"), 4);  // drowning
                case 22: return (Mod.T("EINGEKL", "TRAP"), 4); // entrapment
                case 32: return (Mod.T("UNKL", "UNK"), 4);      // unknown problem
                default: return code != null && code.Aed > 0 ? ("FR", 4) : (Mod.T("RD", "AMB"), 4); // first responder with the AED, else plain assist
            }
        }

        private (string no, string addr) PolCallInfo(PolCallRef c)
        {
            if (c.Key == Entity.Null) return ("", "");
            if (c.Ems) { var amb = CallInfo(c.Key); return (amb.no.Length > 0 ? "P" + amb.no.Substring(1) : "", amb.addr); } // the ambulance call's number, P instead of R
            if (m_PolCallInfo.TryGetValue(c.Key, out var ci)) return ci;
            int year = m_Time.GetCurrentDateTime().Year;
            if (year != m_PolYear) { m_PolYear = year; m_PolCounter = 0; }
            m_PolCounter = m_PolCounter % 1000 + 1;
            ci = ($"P{year % 100:00}{m_PolCounter:0000}", BuildingUtils.GetAddress(EntityManager, c.Key, out var road, out var number) ? $"{Name(road)} {number}" : Name(c.Key));
            m_PolCallInfo[c.Key] = ci;
            return ci;
        }

        private static int LevelIndex(string level) => level.Length == 0 ? 4 : math.max(0, "EDCBAO".IndexOf(level[0]));

        private List<(Entity e, PoliceCar p, Entity owner, string status)> PolCars()
        {
            var em = EntityManager;
            using var cars = m_Police.ToEntityArray(Allocator.Temp);
            var rows = new List<(Entity, PoliceCar, Entity, string)>();
            foreach (var e in cars)
            {
                if (NefDispatchSystem.IsNef(em, e)) continue;
                var p = em.GetComponentData<PoliceCar>(e);
                rows.Add((e, p, em.GetComponentData<Owner>(e).m_Owner, PoliceStatus(em, e, p, em.HasComponent<ParkedCar>(e))));
            }
            return rows;
        }

        /// <summary>Police stations with jail cells. ponytail: base prefab capacity only, like the hospital beds; upgrades are not added.</summary>
        private List<(Entity e, int used, int cells)> Jails()
        {
            var em = EntityManager;
            using var stations = m_PoliceStations.ToEntityArray(Allocator.Temp);
            var rows = new List<(Entity, int, int)>();
            foreach (var s in stations)
            {
                var prefab = em.GetComponentData<PrefabRef>(s).m_Prefab;
                int cells = em.TryGetComponent(prefab, out PoliceStationData d) ? d.m_JailCapacity : 0;
                if (cells > 0) rows.Add((s, em.HasBuffer<Occupant>(s) ? em.GetBuffer<Occupant>(s, true).Length : 0, cells));
            }
            return rows;
        }

        /// <summary>Counts each new police call once and measures the game time from alarm to on scene, per car.</summary>
        private void PolTrack(uint now)
        {
            var em = EntityManager;
            var seen = new HashSet<Entity>();
            foreach (var (e, p, _, status) in PolCars())
            {
                if (status == "frei" || status == "ausser Dienst") continue;
                var c = PolCall(e, p);
                if (c.Key == Entity.Null) continue;
                seen.Add(e);
                if (m_PolCounted.Add(c.Key)) { m_Pol.NewCall(); m_Pol.Coded(LevelIndex(c.Level), c.Reason); PolCallInfo(c); }
                if (Mod.Setting.KeepCallHistory && !c.Ems) { var ci = PolCallInfo(c); LogLive(c.Key, 'P', ci.no, ci.addr, c.Code, c.Level, c.Reason, m_Units.TryGetCallsign(e, out var cs) ? cs : $"#{e.Index}"); }
                bool onScene = status == "am Einsatzort";
                // first seen already on scene (e.g. just loaded): no response time, the alarm time is unknown
                if (!m_PolDispatch.TryGetValue(e, out var d) || d.site != c.Key) d = (c.Key, now, onScene);
                if (!d.arrived && onScene) { m_Pol.Arrived((int)math.round((now - d.since) / OnSceneCareSystem.FramesPerGameMinute), Hilfsfrist); d.arrived = true; }
                m_PolDispatch[e] = d;
            }
            foreach (var gone in m_PolDispatch.Keys.Where(e => !seen.Contains(e)).ToList()) m_PolDispatch.Remove(gone);
            var live = new HashSet<Entity>(m_PolDispatch.Values.Select(d => d.site)); // finished calls drop their number
            m_PolCounted.IntersectWith(live);
            foreach (var gone in m_PolCallInfo.Keys.Where(k => !live.Contains(k)).ToList()) { LogClosed(gone, 'P'); m_PolCallInfo.Remove(gone); }
        }

        private void PolSample()
        {
            var cars = PolCars(); var jails = Jails();
            m_Pol.Sample(cars.Count(c => OnCall(c.status)), cars.Count(c => c.status == "Rückfahrt"), cars.Count, jails.Sum(j => j.used), jails.Sum(j => j.cells));
        }

        private void WritePolice(IJsonWriter w)
        {
            if (!Shows("pol")) { w.WriteNull(); return; } // not built during load or while another app shows; setApp("pol") updates it
            // Own type names (pol.*): a TypeBegin name written with a different property set than elsewhere (ems.* in Write)
            // crashed cohtml natively in TypeEnd. Shared names (ems.Station, ems.Stats) must keep identical properties.
            var em = EntityManager;
            var cars = PolCars(); var jails = Jails();
            var perOwner = cars.GroupBy(c => c.owner).ToDictionary(g => g.Key, g => g.Count());

            w.TypeBegin("pol.State");
            w.PropertyName("overview"); w.TypeBegin("pol.Overview");
            Prop(w, "total", cars.Count); Prop(w, "free", cars.Count(c => c.status == "frei")); Prop(w, "onCall", cars.Count(c => OnCall(c.status)));
            Prop(w, "returning", cars.Count(c => c.status == "Rückfahrt"));
            Prop(w, "bedsUsed", jails.Sum(j => j.used)); Prop(w, "bedsTotal", jails.Sum(j => j.cells)); Prop(w, "hospitals", jails.Count); Prop(w, "depots", perOwner.Count);
            var (_, officers, perDay) = World.GetOrCreateSystemManaged<PoliceDispatchSystem>().Personnel();
            Prop(w, "officers", officers); Prop(w, "costDay", perDay); Prop(w, "injured", cars.Count(c => c.status == "verletzt"));
            Prop(w, "shift", Mod.Setting.PoliceShift12h ? 12 : 24); Prop(w, "rules", Mod.Setting.PoliceDispatch);
            w.TypeEnd();

            w.PropertyName("vehicles"); w.ArrayBegin((uint)cars.Count);
            foreach (var (e, p, owner, status) in cars.OrderBy(c => m_Units.CallsignOf(c.e)))
            {
                var c = status == "frei" || status == "ausser Dienst" ? default : PolCall(e, p);
                var info = PolCallInfo(c);
                w.TypeBegin("pol.Vehicle");
                Prop(w, "callsign", m_Units.CallsignOf(e)); Prop(w, "status", status); Prop(w, "station", Name(owner));
                Prop(w, "code", c.Code ?? ""); Prop(w, "level", c.Level ?? ""); Prop(w, "reason", c.Reason ?? ""); Prop(w, "destination", "");
                Prop(w, "units", c.Key == Entity.Null ? "" : (c.Cars > 1 ? Mod.T($"{c.Cars} Streifen", $"{c.Cars} patrol cars", $"{c.Cars} patrouilles", $"{c.Cars} patrullas") : Mod.T("1 Streife", "1 patrol car"))
                    + (c.Lights ? Mod.T(" · mit Sondersignal", " · lights and siren") : Mod.T(" · ohne Sondersignal", " · no lights")));
                Prop(w, "phase", c.Phase ?? ""); Prop(w, "clear", c.Key == Entity.Null ? -1 : c.ClearLeft); Prop(w, "changed", c.Changed);
                Prop(w, "call", c.Key.Index); Prop(w, "callNo", info.no); Prop(w, "address", info.addr);
                Prop(w, "nef", false); Prop(w, "id", e.Index); Prop(w, "ver", e.Version); Pos(w, e);
                w.TypeEnd();
            }
            w.ArrayEnd();

            w.PropertyName("hospitals"); w.ArrayBegin((uint)jails.Count);
            foreach (var j in jails.OrderByDescending(j => (float)j.used / j.cells))
            {
                w.TypeBegin("pol.Jail");
                Prop(w, "name", Name(j.e)); Prop(w, "used", j.used); Prop(w, "beds", j.cells); Prop(w, "accepts", j.used < j.cells);
                Prop(w, "ambulances", perOwner.TryGetValue(j.e, out var n) ? n : 0); Pos(w, j.e);
                Prop(w, "id", j.e.Index); Prop(w, "ver", j.e.Version);
                w.TypeEnd();
            }
            w.ArrayEnd();

            var stations = cars.GroupBy(c => c.owner).ToList();
            w.PropertyName("stations"); w.ArrayBegin((uint)stations.Count);
            foreach (var g in stations) WriteStation(w, g.Key, "police", g.Select(c => c.status).ToList());
            w.ArrayEnd();
            w.PropertyName("police"); w.ArrayBegin(0u); w.ArrayEnd();
            w.PropertyName("fire"); w.ArrayBegin(0u); w.ArrayEnd();
            w.PropertyName("stats"); m_Pol.Write(w);
            WriteRoutes(w);
            w.TypeEnd();
        }

        /// <summary>Patrol routes of all stations (PatrolRouteSystem) for the POL map and its Routes page; geo = 8 ints (bezier a-d as x,z) per road segment.</summary>
        private void WriteRoutes(IJsonWriter w)
        {
            var em = EntityManager;
            uint now = m_Sim.frameIndex;
            var rows = new List<(Entity station, PatrolRoute r)>();
            using (var stations = m_RouteStations.ToEntityArray(Allocator.Temp))
                foreach (var s in stations) foreach (var r in PatrolRoutes.All(em, s)) rows.Add((s, r));
            w.PropertyName("routes"); w.ArrayBegin((uint)rows.Count);
            foreach (var (s, r) in rows)
            {
                PatrolRoutes.TryGet(em, s, r.m_Id, out _, m_RouteWps);
                var path = PatrolLeg.Path(em, m_RouteWps);
                var key = (s, r.m_Id);
                PatrolRouteSystem.Running.TryGetValue(key, out var running);
                PatrolRouteSystem.Warnings.TryGetValue(key, out var warn);
                PatrolRouteSystem.Trend.TryGetValue(key, out var trend);
                var geo = new List<int>();
                foreach (var e in path.edges)
                    if (em.TryGetComponent(e, out Game.Net.Curve c))
                        foreach (var p in new[] { c.m_Bezier.a, c.m_Bezier.b, c.m_Bezier.c, c.m_Bezier.d }) { geo.Add((int)p.x); geo.Add((int)p.z); }
                w.TypeBegin("pol.Route");
                Prop(w, "name", r.m_Name.ToString()); Prop(w, "color", PatrolRouteSection.Hex(r.m_Color)); Prop(w, "station", Name(s));
                Prop(w, "enabled", r.m_Enabled != 0); Prop(w, "mode", (int)r.m_Mode); Prop(w, "cars", (int)r.m_Cars); Prop(w, "running", running);
                Prop(w, "from", (int)r.m_From); Prop(w, "to", (int)r.m_To); Prop(w, "interval", (int)r.m_Interval);
                Prop(w, "laps", r.m_Laps); Prop(w, "missed", r.m_Missed); Prop(w, "interrupts", r.m_Interrupts);
                Prop(w, "coverage", PatrolRouteSystem.Coverage(path.edges, now)); Prop(w, "crime", trend != null && trend.Count > 0 ? trend[trend.Count - 1] : -1);
                Prop(w, "lengthM", (int)path.length); Prop(w, "warn", warn ?? "");
                Prop(w, "id", s.Index); Prop(w, "ver", s.Version);
                w.PropertyName("geo"); Ints(w, geo);
                w.TypeEnd();
            }
            w.ArrayEnd();
        }

        /// <summary>Both histories into their buffers on the city entity (saved with the city).</summary>
        private void Persist()
        {
            var city = (m_CitySys ??= World.GetOrCreateSystemManaged<CitySystem>()).City;
            if (city == Entity.Null || !EntityManager.Exists(city)) return;
            // One buffer at a time: adding the second buffer invalidates the first one's handle.
            var ems = EntityManager.HasBuffer<EmsHistory>(city) ? EntityManager.GetBuffer<EmsHistory>(city) : EntityManager.AddBuffer<EmsHistory>(city);
            ems.Clear(); foreach (var v in m_Ems.Save()) ems.Add(v);
            var pol = EntityManager.HasBuffer<PolHistory>(city) ? EntityManager.GetBuffer<PolHistory>(city) : EntityManager.AddBuffer<PolHistory>(city);
            pol.Clear(); foreach (var v in m_Pol.Save()) pol.Add(new PolHistory { v = v });
            PersistCallLog(city);
        }

        private void LoadHistories()
        {
            var city = (m_CitySys ??= World.GetOrCreateSystemManaged<CitySystem>()).City;
            if (city == Entity.Null) return;
            if (EntityManager.HasBuffer<EmsHistory>(city)) { var b = EntityManager.GetBuffer<EmsHistory>(city, true); var l = new List<int>(b.Length); for (int i = 0; i < b.Length; i++) l.Add(b[i].v); m_Ems.Load(l); }
            if (EntityManager.HasBuffer<PolHistory>(city)) { var b = EntityManager.GetBuffer<PolHistory>(city, true); var l = new List<int>(b.Length); for (int i = 0; i < b.Length; i++) l.Add(b[i].v); m_Pol.Load(l); }
            LoadCallLog(city);
        }

        internal static void SelfCheck() => StatLog.SelfCheck();
    }
}
