using Colossal.Entities;
using Colossal.UI.Binding;
using Game.Buildings;
using Game.Common;
using Game.Events;
using Game.Tools;
using Game.Vehicles;
using System.Collections.Generic;
using System.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace RealisticEMS
{
    public partial class DispatchUISystem
    {
        // ---- FIRE app (ems-panel.tsx, app "fire"): fire brigade snapshot in the same shape as realisticEMS.state ----
        // vehicles = fire engines, hospitals = fire stations (used = engines out, beds = engines), overview bedsUsed/bedsTotal = stations with no engine free / stations,
        // calls = building fires (FireAlarmSystem.Scenes) and ambulance calls the engines stand by at, stats = fire history.
        // ponytail: fire history is kept in memory only (not saved with the city, unlike EmsHistory / PolHistory); add a FireHistory buffer if players want it to survive a reload.

        private RawValueBinding m_FireState;
        private readonly StatLog m_FireLog = new StatLog();
        private readonly Dictionary<Entity, (Entity site, uint since, bool arrived)> m_FireDispatch = new Dictionary<Entity, (Entity, uint, bool)>(); // engine -> current call
        private readonly HashSet<Entity> m_FireCounted = new HashSet<Entity>(); // call sites already counted
        private readonly Dictionary<Entity, (string no, string addr)> m_FireCallInfo = new Dictionary<Entity, (string, string)>();
        private int m_FireYear = -1, m_FireCounter;

        private void CreateFire() => AddBinding(m_FireState = new RawValueBinding(Group, "fireState", WriteFire));

        private void ClearFire()
        {
            m_FireLog.Clear(); m_FireDispatch.Clear(); m_FireCounted.Clear(); m_FireCallInfo.Clear(); m_FireYear = -1; m_FireCounter = 0;
        }

        /// <summary>Police / fire snapshots are only built for their own app and for the home screen's widgets.</summary>
        private bool Shows(string app) => m_App == app || (m_App == "home" && m_Open.value);

        /// <summary>Pushes the snapshot of the app that shows. Home shows all three; on the timer (all = false) police and fire take turns there.</summary>
        private void PushApp(bool all = true)
        {
            if (m_App == "pol") { m_PolState.Update(); return; }
            if (m_App == "fire") { m_FireState.Update(); return; }
            m_State.Update();
            if (!Shows("home")) return;
            int turn = m_HomePush++ & 3;
            if (all || turn == 1) m_PolState.Update();
            if (all || turn == 3) m_FireState.Update();
        }

        private struct FireCallRef
        {
            public Entity Key; public bool Assist, Changed; public int ClearLeft; public string Code, Level, Reason, Phase;
        }

        private static string FireReason(FireAlarmSystem.Level l)
        {
            switch (l)
            {
                case FireAlarmSystem.Level.Small: return Mod.T("Kleinbrand", "Small fire", "Petit incendie", "Incendio pequeño");
                case FireAlarmSystem.Level.Medium: return Mod.T("Mittelbrand", "Medium fire", "Incendie moyen", "Incendio medio");
                case FireAlarmSystem.Level.Large: return Mod.T("Grossbrand", "Large fire", "Grand incendie", "Incendio grande");
                case FireAlarmSystem.Level.Industrial: return Mod.T("Industriebrand", "Industrial fire", "Incendie industriel", "Incendio industrial");
                default: return Mod.T("Brand öffentl. Gebäude", "Public building fire", "Incendie de bâtiment public", "Incendio de edificio público");
            }
        }

        /// <summary>
        /// The call a fire engine serves: a building fire with a FireAlarmSystem scene (level letters like the UI's bars: Public E .. Small A),
        /// a burning building without one (alarms off), or an ambulance call it stands by at (ResponderDispatchSystem, keyed by patient). Key Null = none.
        /// </summary>
        private FireCallRef FireCall(Entity engine)
        {
            var em = EntityManager;
            if (em.TryGetComponent(engine, out Target t) && t.m_Target != Entity.Null)
            {
                uint now = m_Sim.frameIndex;
                if (FireAlarmSystem.Scenes.TryGetValue(t.m_Target, out var sc))
                {
                    int left = -1;
                    string phase;
                    if (sc.OutAt != 0)
                    {
                        uint rest = sc.MinFrames > now - sc.Start ? sc.MinFrames - (now - sc.Start) : 0;
                        left = (int)math.ceil(FireAlarmSystem.FireFrames(rest) / OnSceneCareSystem.FramesPerGameMinute);
                        phase = Mod.T($"Feuer aus, Nachsorge noch {left} min", $"Fire out, fire watch for {left} more min", $"Feu éteint, surveillance encore {left} min", $"Fuego apagado, vigilancia {left} min más");
                    }
                    else if (sc.ControlFrom != 0 && now >= sc.ControlFrom) phase = Mod.T("Feuer unter Kontrolle", "Fire under control", "Feu maîtrisé", "Fuego controlado");
                    else if (sc.SetupUntil > now) phase = Mod.T("Erkundung, Wasserversorgung", "Size-up, water supply", "Reconnaissance, alimentation en eau", "Reconocimiento, suministro de agua");
                    else if (sc.EngineLeader != Entity.Null) phase = Mod.T("Löschangriff", "Attack", "Attaque", "Ataque");
                    else phase = Mod.T("Anfahrt", "En route");
                    char abbr = "SMLIP"[(int)sc.Level];
                    return new FireCallRef { Key = t.m_Target, Code = $"FD-{abbr}{sc.Alarm}", Level = "ABCDE"[(int)sc.Level].ToString(), // Small A .. Public E
                        Reason = FireReason(sc.Level), Changed = sc.Alarm > 1, ClearLeft = left, Phase = phase };
                }
                if (em.HasComponent<OnFire>(t.m_Target))
                    return new FireCallRef { Key = t.m_Target, Code = "FD-1", Level = "A", Reason = Mod.T("Gebäudebrand", "Building fire", "Incendie de bâtiment", "Incendio de edificio"), ClearLeft = -1,
                        Phase = Mod.T("Anfahrt", "En route") };
            }
            var patient = m_Responders.PatientOf(engine);
            if (patient == Entity.Null) return default;
            return new FireCallRef { Key = patient, Assist = true, Code = "FD-RD", Level = "A", ClearLeft = -1,
                Reason = Mod.T("Assistenz: ", "Assist: ") + (ResponderDispatchSystem.CodeByPatient.TryGetValue(patient, out var code) && code != null ? code.Reason : Mod.T("Rettungsdienst", "ambulance")),
                Phase = ResponderDispatchSystem.HeldAt.ContainsKey(engine) ? Mod.T("Vor Ort, sichert die Einsatzstelle", "On scene, securing the site") : Mod.T("Anfahrt", "En route") };
        }

        private (string no, string addr) FireCallInfo(FireCallRef c)
        {
            if (c.Key == Entity.Null) return ("", "");
            if (c.Assist) { var amb = CallInfo(c.Key); return (amb.no.Length > 0 ? "F" + amb.no.Substring(1) : "", amb.addr); } // the ambulance call's number, F instead of R
            if (m_FireCallInfo.TryGetValue(c.Key, out var ci)) return ci;
            int year = m_Time.GetCurrentDateTime().Year;
            if (year != m_FireYear) { m_FireYear = year; m_FireCounter = 0; }
            m_FireCounter = m_FireCounter % 1000 + 1;
            ci = ($"F{year % 100:00}{m_FireCounter:0000}", BuildingUtils.GetAddress(EntityManager, c.Key, out var road, out var number) ? $"{Name(road)} {number}" : Name(c.Key));
            m_FireCallInfo[c.Key] = ci;
            return ci;
        }

        private List<(Entity e, Entity owner, string status)> FireEngines()
        {
            using var all = m_Fire.ToEntityArray(Unity.Collections.Allocator.Temp);
            var rows = new List<(Entity, Entity, string)>();
            foreach (var e in all) rows.Add((e, EntityManager.GetComponentData<Owner>(e).m_Owner, FireStatus(e)));
            return rows;
        }

        /// <summary>Counts each new fire call once and measures the game time from alarm to on scene, per engine.</summary>
        private void FireTrack(uint now)
        {
            var seen = new HashSet<Entity>();
            foreach (var (e, _, status) in FireEngines())
            {
                if (status == "frei" || status == "ausser Dienst") continue;
                var c = FireCall(e);
                if (c.Key == Entity.Null) continue;
                seen.Add(e);
                if (m_FireCounted.Add(c.Key)) { m_FireLog.NewCall(); m_FireLog.Coded(LevelIndex(c.Level), c.Reason); FireCallInfo(c); }
                if (Mod.Setting.KeepCallHistory && !c.Assist) { var ci = FireCallInfo(c); LogLive(c.Key, 'F', ci.no, ci.addr, c.Code, c.Level, c.Reason, m_Units.TryGetCallsign(e, out var cs) ? cs : $"#{e.Index}"); }
                bool onScene = status == "am Einsatzort";
                // first seen already on scene (e.g. just loaded): no response time, the alarm time is unknown
                if (!m_FireDispatch.TryGetValue(e, out var d) || d.site != c.Key) d = (c.Key, now, onScene);
                if (!d.arrived && onScene) { m_FireLog.Arrived((int)math.round((now - d.since) / OnSceneCareSystem.FramesPerGameMinute), Hilfsfrist); d.arrived = true; }
                m_FireDispatch[e] = d;
            }
            foreach (var gone in m_FireDispatch.Keys.Where(e => !seen.Contains(e)).ToList()) m_FireDispatch.Remove(gone);
            var live = new HashSet<Entity>(m_FireDispatch.Values.Select(d => d.site)); // finished calls drop their number
            m_FireCounted.IntersectWith(live);
            foreach (var gone in m_FireCallInfo.Keys.Where(k => !live.Contains(k)).ToList()) { LogClosed(gone, 'F'); m_FireCallInfo.Remove(gone); }
        }

        private void FireSample()
        {
            var rows = FireEngines();
            var perStation = rows.GroupBy(r => r.owner).ToList();
            m_FireLog.Sample(rows.Count(r => OnCall(r.status)), rows.Count(r => r.status == "Rückfahrt"), rows.Count, perStation.Count(g => !g.Any(r => Available(r.status))), perStation.Count);
        }

        private void WriteFire(IJsonWriter w)
        {
            if (!Shows("fire")) { w.WriteNull(); return; } // not built during load or while another app shows; setApp("fire") updates it
            // Own type names (fire.*), see WritePolice; ems.Station and ems.Stats are shared and keep identical properties.
            var rows = FireEngines();
            var perStation = rows.GroupBy(r => r.owner).ToList();
            var calls = rows.ToDictionary(r => r.e, r => r.status == "frei" || r.status == "ausser Dienst" ? default : FireCall(r.e));
            var perCall = calls.Values.Where(c => c.Key != Entity.Null).GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.Count());
            int down = perStation.Count(g => !g.Any(r => Available(r.status)));

            w.TypeBegin("fire.State");
            w.PropertyName("overview"); w.TypeBegin("fire.Overview");
            Prop(w, "total", rows.Count); Prop(w, "free", rows.Count(r => r.status == "frei")); Prop(w, "onCall", rows.Count(r => OnCall(r.status)));
            Prop(w, "returning", rows.Count(r => r.status == "Rückfahrt"));
            Prop(w, "bedsUsed", down); Prop(w, "bedsTotal", perStation.Count); Prop(w, "hospitals", perStation.Count); Prop(w, "depots", perStation.Count);
            w.TypeEnd();

            w.PropertyName("vehicles"); w.ArrayBegin((uint)rows.Count);
            foreach (var (e, owner, status) in rows.OrderBy(r => m_Units.CallsignOf(r.e)))
            {
                var c = calls[e];
                var info = FireCallInfo(c);
                int n = c.Key == Entity.Null ? 0 : perCall[c.Key];
                w.TypeBegin("fire.Vehicle");
                Prop(w, "callsign", m_Units.CallsignOf(e)); Prop(w, "status", status); Prop(w, "station", Name(owner));
                Prop(w, "code", c.Code ?? ""); Prop(w, "level", c.Level ?? ""); Prop(w, "reason", c.Reason ?? ""); Prop(w, "destination", "");
                Prop(w, "units", n == 0 ? "" : n > 1 ? Mod.T($"{n} Fahrzeuge", $"{n} engines", $"{n} véhicules", $"{n} vehículos") : Mod.T("1 Fahrzeug", "1 engine"));
                Prop(w, "phase", c.Phase ?? ""); Prop(w, "clear", c.Key == Entity.Null ? -1 : c.ClearLeft); Prop(w, "changed", c.Changed);
                Prop(w, "call", c.Key.Index); Prop(w, "callNo", info.no); Prop(w, "address", info.addr);
                Prop(w, "nef", false); Prop(w, "id", e.Index); Prop(w, "ver", e.Version); Pos(w, e);
                w.TypeEnd();
            }
            w.ArrayEnd();

            w.PropertyName("hospitals"); w.ArrayBegin((uint)perStation.Count);
            foreach (var g in perStation.OrderByDescending(g => (float)g.Count(r => !Available(r.status)) / g.Count()))
            {
                int used = g.Count(r => !Available(r.status));
                w.TypeBegin("fire.Station");
                Prop(w, "name", Name(g.Key)); Prop(w, "used", used); Prop(w, "beds", g.Count()); Prop(w, "accepts", used < g.Count());
                Prop(w, "ambulances", g.Count()); Pos(w, g.Key);
                Prop(w, "id", g.Key.Index); Prop(w, "ver", g.Key.Version);
                w.TypeEnd();
            }
            w.ArrayEnd();

            w.PropertyName("stations"); w.ArrayBegin((uint)perStation.Count);
            foreach (var g in perStation) WriteStation(w, g.Key, "fire", g.Select(r => r.status).ToList());
            w.ArrayEnd();
            w.PropertyName("police"); w.ArrayBegin(0u); w.ArrayEnd();
            w.PropertyName("fire"); w.ArrayBegin(0u); w.ArrayEnd();
            w.PropertyName("stats"); m_FireLog.Write(w);
            w.TypeEnd();
        }
    }
}
