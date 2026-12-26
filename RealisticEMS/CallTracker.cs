using Game.Buildings;
using System.Collections.Generic;
using System.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace RealisticEMS
{
    public partial class DispatchUISystem
    {
        /// <summary>The call a police car or fire engine serves. Key = call site, or the patient of an ambulance call it assists at; Null = none.</summary>
        private struct CallRef
        {
            public Entity Key; public bool Assist, Changed; public int ClearLeft; public string Code, Level, Reason, Phase;
            public bool Lights; public int Prio, Cars; // police only
        }

        /// <summary>Call numbers, call counts and response times of one service (POL or FIRE app).</summary>
        private sealed class CallTracker
        {
            private readonly DispatchUISystem m_Ui;
            private readonly StatLog m_Stats;
            private readonly char m_Letter; // P / F: call number prefix and call log service
            private readonly Dictionary<Entity, (Entity site, uint since, bool arrived)> m_Dispatch = new Dictionary<Entity, (Entity, uint, bool)>(); // vehicle -> current call
            private readonly HashSet<Entity> m_Counted = new HashSet<Entity>(); // call sites already counted
            // Call number <letter><yy><counter>, like the R-numbers of CallInfo. ponytail: not saved, restarts after loading.
            private readonly Dictionary<Entity, (string no, string addr)> m_Info = new Dictionary<Entity, (string, string)>();
            private int m_Year = -1, m_Counter;

            public CallTracker(DispatchUISystem ui, StatLog stats, char letter) { m_Ui = ui; m_Stats = stats; m_Letter = letter; }

            public void Clear() { m_Stats.Clear(); m_Dispatch.Clear(); m_Counted.Clear(); m_Info.Clear(); m_Year = -1; m_Counter = 0; }

            public (string no, string addr) Info(CallRef c)
            {
                if (c.Key == Entity.Null) return ("", "");
                if (c.Assist) { var amb = m_Ui.CallInfo(c.Key); return (amb.no.Length > 0 ? m_Letter + amb.no.Substring(1) : "", amb.addr); } // the ambulance call's number, own letter instead of R
                if (m_Info.TryGetValue(c.Key, out var ci)) return ci;
                int year = m_Ui.m_Time.GetCurrentDateTime().Year;
                if (year != m_Year) { m_Year = year; m_Counter = 0; }
                m_Counter = m_Counter % 1000 + 1;
                ci = ($"{m_Letter}{year % 100:00}{m_Counter:0000}", BuildingUtils.GetAddress(m_Ui.EntityManager, c.Key, out var road, out var number) ? $"{m_Ui.Name(road)} {number}" : m_Ui.Name(c.Key));
                m_Info[c.Key] = ci;
                return ci;
            }

            /// <summary>Counts each new call once and measures the game time from alarm to on scene, per vehicle.</summary>
            public void Track(uint now, IEnumerable<(Entity e, string status, CallRef call)> busy)
            {
                var seen = new HashSet<Entity>();
                foreach (var (e, status, c) in busy)
                {
                    if (c.Key == Entity.Null) continue;
                    seen.Add(e);
                    if (m_Counted.Add(c.Key)) { m_Stats.NewCall(); m_Stats.Coded(LevelIndex(c.Level), c.Reason); Info(c); }
                    if (Mod.Setting.KeepCallHistory && !c.Assist) { var ci = Info(c); m_Ui.LogLive(c.Key, m_Letter, ci.no, ci.addr, c.Code, c.Level, c.Reason, m_Ui.m_Units.TryGetCallsign(e, out var cs) ? cs : $"#{e.Index}"); }
                    bool onScene = status == "am Einsatzort";
                    // first seen already on scene (e.g. just loaded): no response time, the alarm time is unknown
                    if (!m_Dispatch.TryGetValue(e, out var d) || d.site != c.Key) d = (c.Key, now, onScene);
                    if (!d.arrived && onScene) { m_Stats.Arrived((int)math.round((now - d.since) / OnSceneCareSystem.FramesPerGameMinute), Hilfsfrist); d.arrived = true; }
                    m_Dispatch[e] = d;
                }
                foreach (var gone in m_Dispatch.Keys.Where(e => !seen.Contains(e)).ToList()) m_Dispatch.Remove(gone);
                var live = new HashSet<Entity>(m_Dispatch.Values.Select(d => d.site)); // finished calls drop their number
                m_Counted.IntersectWith(live);
                foreach (var gone in m_Info.Keys.Where(k => !live.Contains(k)).ToList()) { m_Ui.LogClosed(gone, m_Letter); m_Info.Remove(gone); }
            }
        }

        /// <summary>Not parked at the station: may be on a call.</summary>
        private static bool Out(string status) => status != "frei" && status != "ausser Dienst";
    }
}
