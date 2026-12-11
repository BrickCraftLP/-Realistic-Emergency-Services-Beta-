using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.UI.Binding;

namespace RealisticEMS
{
    /// <summary>
    /// How many calls of each AMPDS protocol (1..32) happen per hour, weekday and weekend, in percent of the vanilla share
    /// (CallVolumeSystem multiplies by CallVolume). Over 100% CallVolumeSystem adds calls. Edited on the dispatch panel's
    /// Call times page. Stored as the hidden string Setting.CallCurves, overrides only: "29=24 weekday values/24 weekend values;...".
    /// </summary>
    public static class CallCurves
    {
        public const int Protocols = 32, Max = 300;
        // Come only from real vanilla events (fire, flood, lightning, collapse): can be thinned, not added.
        private static readonly int[] Locked = { 7, 8, 14, 15, 22 };
        public static bool IsLocked(int protocol) => Array.IndexOf(Locked, protocol) >= 0;
        // Patient flag for the extra calls; everything else is Sick.
        private static readonly int[] Injury = { 3, 4, 7, 16, 17, 21, 27, 29, 30 };
        public static bool IsInjury(int protocol) => Array.IndexOf(Injury, protocol) >= 0;

        // Default shapes, hour 0..23, weekday then weekend; scaled to a daily mean of 100% below.
        // ponytail: hand-drawn curves; players tune them on the Call times page.
        private static readonly float[][][] Shapes =
        {
            new[] { Flat(), Flat() },
            new[] { // traffic: commute peaks on weekdays, flat afternoon on weekends
                new[] { .3f, .2f, .2f, .2f, .3f, .6f, 1.2f, 2f, 2.2f, 1.4f, 1f, 1f, 1.1f, 1.1f, 1.2f, 1.5f, 2f, 2.2f, 1.8f, 1.2f, .9f, .7f, .5f, .4f },
                new[] { .6f, .6f, .5f, .4f, .3f, .3f, .4f, .6f, .8f, 1f, 1.2f, 1.3f, 1.4f, 1.4f, 1.4f, 1.4f, 1.4f, 1.3f, 1.2f, 1.1f, 1f, 1f, 1f, .8f } },
            new[] { // illness: people call when they wake up and in the evening; later morning on weekends
                new[] { .4f, .3f, .3f, .3f, .4f, .8f, 1.4f, 1.8f, 1.8f, 1.5f, 1.2f, 1f, 1f, .9f, .9f, 1f, 1.1f, 1.4f, 1.6f, 1.6f, 1.3f, 1f, .7f, .5f },
                new[] { .5f, .4f, .3f, .3f, .3f, .5f, .8f, 1.2f, 1.6f, 1.8f, 1.6f, 1.3f, 1.1f, 1f, .9f, 1f, 1.1f, 1.3f, 1.5f, 1.5f, 1.3f, 1f, .8f, .6f } },
            new[] { // injuries and falls: while people are up and about
                new[] { .3f, .3f, .2f, .2f, .3f, .5f, .9f, 1.2f, 1.3f, 1.3f, 1.3f, 1.4f, 1.4f, 1.4f, 1.4f, 1.4f, 1.5f, 1.5f, 1.4f, 1.2f, 1f, .8f, .6f, .4f },
                new[] { .6f, .5f, .4f, .3f, .3f, .3f, .5f, .7f, 1f, 1.2f, 1.4f, 1.5f, 1.5f, 1.5f, 1.5f, 1.5f, 1.5f, 1.4f, 1.3f, 1.2f, 1.1f, 1f, .9f, .8f } },
            new[] { // violence, overdose, psychiatry: evening and night, weekend nights most
                new[] { 1.2f, 1f, .8f, .6f, .4f, .3f, .3f, .4f, .5f, .6f, .7f, .8f, .9f, .9f, 1f, 1.1f, 1.2f, 1.3f, 1.4f, 1.5f, 1.6f, 1.7f, 1.6f, 1.4f },
                new[] { 2f, 1.9f, 1.6f, 1.2f, .8f, .5f, .3f, .3f, .3f, .4f, .5f, .6f, .7f, .8f, .9f, 1f, 1.1f, 1.2f, 1.4f, 1.6f, 1.8f, 2f, 2.2f, 2.1f } },
        };
        private static float[] Flat() => Enumerable.Repeat(1f, 24).ToArray();
        private const int F = 0, Traffic = 1, Ill = 2, Hurt = 3, Night = 4;
        // Shape per protocol 01..32 (index 0 unused).
        private static readonly int[] ShapeOf =
            { F, Ill, Ill, Hurt, Night, Ill, Ill, F, F, Ill, Ill, Ill, Ill, Ill, F, F, Hurt, Hurt, Ill, Ill, Ill, Hurt, F, Night, F, Night, Ill, Night, Ill, Traffic, Hurt, Ill, Ill };

        /// <summary>Default curve of a protocol, [weekday/weekend][hour] in percent, daily mean 100.</summary>
        public static int[][] Default(int protocol) => Shapes[ShapeOf[protocol]].Select(s =>
        {
            float mean = s.Average();
            return s.Select(v => Clamp(protocol, (int)Math.Round(v / mean * 10) * 10)).ToArray();
        }).ToArray();

        private static int Clamp(int protocol, int v) => Math.Max(0, Math.Min(IsLocked(protocol) ? 100 : Max, v));

        /// <summary>Resolved curves, index protocol (0 unused) -> [weekday/weekend][hour] percent.</summary>
        private static int[][][] Parse(string s)
        {
            var o = new int[Protocols + 1][][];
            for (int p = 1; p <= Protocols; p++) o[p] = Default(p);
            foreach (var entry in (s ?? "").Split(';'))
            {
                var kv = entry.Split('=');
                if (kv.Length != 2 || !int.TryParse(kv[0], out int p) || p < 1 || p > Protocols) continue;
                var days = kv[1].Split('/');
                for (int d = 0; d < 2 && d < days.Length; d++)
                {
                    var v = days[d].Split(',');
                    if (v.Length != 24) continue;
                    for (int h = 0; h < 24; h++) if (int.TryParse(v[h], out int x)) o[p][d][h] = Clamp(p, x);
                }
            }
            return o;
        }

        private static string Serialize(int[][][] curves)
        {
            var parts = new List<string>();
            for (int p = 1; p <= Protocols; p++)
                if (!Same(curves[p], Default(p))) parts.Add($"{p}={string.Join(",", curves[p][0])}/{string.Join(",", curves[p][1])}");
            return string.Join(";", parts);
        }

        private static bool Same(int[][] a, int[][] b) => a[0].SequenceEqual(b[0]) && a[1].SequenceEqual(b[1]);

        private static string _src; private static int[][][] _curves;
        private static int[][][] Curves() { var s = Mod.Setting?.CallCurves; if (_curves == null || s != _src) { _src = s; _curves = Parse(s); } return _curves; }

        /// <summary>Multiplier for a call of this protocol now (1 = vanilla share).</summary>
        public static float Get(int protocol, bool weekend, int hour) =>
            protocol < 1 || protocol > Protocols ? 1f : Curves()[protocol][weekend ? 1 : 0][Math.Max(0, Math.Min(23, hour))] / 100f;

        /// <summary>UI: "1,5,12" get the same 24 values (csv) for day 0 weekday / 1 weekend.</summary>
        public static void Set(string protocols, int day, string values)
        {
            var v = (values ?? "").Split(',');
            if (day < 0 || day > 1 || v.Length != 24) return;
            var curves = Parse(Mod.Setting.CallCurves);
            foreach (var p in Ids(protocols))
                for (int h = 0; h < 24; h++) if (int.TryParse(v[h], out int x)) curves[p][day][h] = Clamp(p, x);
            Mod.Setting.CallCurves = Serialize(curves);
            Mod.Setting.ApplyAndSave();
        }

        /// <summary>UI: back to the defaults for these protocols, "" = all.</summary>
        public static void Reset(string protocols)
        {
            var curves = Parse(Mod.Setting.CallCurves);
            foreach (var p in string.IsNullOrEmpty(protocols) ? Enumerable.Range(1, Protocols) : Ids(protocols)) curves[p] = Default(p);
            Mod.Setting.CallCurves = Serialize(curves);
            Mod.Setting.ApplyAndSave();
        }

        private static IEnumerable<int> Ids(string s) => (s ?? "").Split(',').Select(x => int.TryParse(x, out int p) ? p : 0).Where(p => p >= 1 && p <= Protocols).Distinct();

        /// <summary>[protocol-1] = [[24 weekday], [24 weekend], [changed, locked]] (arrays only, see cohtml type names).</summary>
        public static void Write(IJsonWriter w)
        {
            var curves = Curves();
            w.ArrayBegin((uint)Protocols);
            for (int p = 1; p <= Protocols; p++)
            {
                w.ArrayBegin(3u);
                for (int d = 0; d < 2; d++) { w.ArrayBegin(24u); for (int h = 0; h < 24; h++) w.Write(curves[p][d][h]); w.ArrayEnd(); }
                w.ArrayBegin(2u); w.Write(Same(curves[p], Default(p)) ? 0 : 1); w.Write(IsLocked(p) ? 1 : 0); w.ArrayEnd();
                w.ArrayEnd();
            }
            w.ArrayEnd();
        }

        internal static void SelfCheck(Action<bool, string> expect)
        {
            var d = Parse("");
            expect(d[29][0][8] > d[29][0][3], "call curve: weekday rush hour traffic > night");
            expect(d[26][0][8] > d[26][0][3] && d[26][0][19] > d[26][0][3], "call curve: illness morning/evening > night");
            expect(Enumerable.Range(1, Protocols).All(p => Math.Abs(d[p][0].Average() - 100) <= 10 && Math.Abs(d[p][1].Average() - 100) <= 10 || IsLocked(p)), "call curve: defaults average about 100%");
            expect(d[7][0].All(v => v <= 100) && Parse("7=" + string.Join(",", Enumerable.Repeat(250, 24)) + "/" + string.Join(",", Enumerable.Repeat(250, 24)))[7][1][5] == 100, "call curve: event-driven protocols clamp to 100%");
            var edited = Parse("");
            edited[29][1][17] = 250;
            var back = Parse(Serialize(edited));
            expect(back[29][1][17] == 250 && Same(back[26], d[26]) && Serialize(d) == "", "call curve: round trip");
        }
    }

    public partial class DispatchUISystem
    {
        private RawValueBinding m_CallCurves;
        private void CreateCallCurves()
        {
            AddBinding(m_CallCurves = new RawValueBinding(Group, "callCurves", CallCurves.Write));
            AddBinding(new TriggerBinding<string, int, string>(Group, "setCallCurve", (p, d, v) => { CallCurves.Set(p, d, v); m_CallCurves.Update(); }));
            AddBinding(new TriggerBinding<string>(Group, "resetCallCurves", p => { CallCurves.Reset(p); m_CallCurves.Update(); }));
        }
    }
}
