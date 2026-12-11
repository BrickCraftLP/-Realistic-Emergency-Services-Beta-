using System.Linq;
using Colossal.UI.Binding;
using Unity.Entities;

namespace RealisticEMS
{
    /// <summary>
    /// Fire brigade Alarm- und Ausrückeordnung: one editable row per alarm level (Small..Public, FireAlarmSystem.Level).
    /// Stored as the hidden string Setting.FireAao "engines,escalate,maxAlarm,hours,ambulances,close;..." (5 rows + a 6th row whose first value is the engines of the Hilfeleistung (TH) keyword); edited on the Fire settings page.
    /// </summary>
    public static class FireAao
    {
        public struct Row { public int Engines, Escalate, MaxAlarm, Hours, Ambulances; public bool Close; }
        public static readonly string[] Fields = { "engines", "escalate", "maxAlarm", "hours", "ambulances", "close" };
        // min, max per field; ambulances -1 = what the AMPDS code of the fire asks for
        private static readonly int[][] Range = { new[] { 1, 12 }, new[] { 0, 6 }, new[] { 1, 5 }, new[] { 1, 12 }, new[] { -1, 6 }, new[] { 0, 1 } };
        private static readonly int[][] Default = {
            new[] { 2, 2, 3, 4, -1, 1 }, new[] { 3, 2, 3, 4, -1, 1 }, new[] { 5, 2, 3, 6, -1, 1 }, new[] { 4, 2, 3, 6, -1, 1 }, new[] { 5, 2, 3, 6, -1, 1 }, new[] { 1, 0, 1, 1, 0, 0 } };

        /// <summary>Keyword Hilfeleistung (TH): engines sent to an ambulance call that needs the fire brigade (AED first responder, locked door). 0 = none.</summary>
        public static int HelpEngines => Rows()[5][0];

        private static int[][] Parse(string s)
        {
            var rows = (s ?? "").Split(';');
            var o = new int[6][];
            for (int l = 0; l < 6; l++)
            {
                var f = l < rows.Length ? rows[l].Split(',') : new string[0];
                o[l] = new int[6];
                for (int i = 0; i < 6; i++) o[l][i] = i < f.Length && int.TryParse(f[i], out var v) ? System.Math.Max(Range[i][0], System.Math.Min(Range[i][1], v)) : Default[l][i];
            }
            return o;
        }

        private static string _src; private static int[][] _rows;
        private static int[][] Rows() { var s = Mod.Setting?.FireAao; if (_rows == null || s != _src) { _src = s; _rows = Parse(s); } return _rows; }

        public static Row Get(FireAlarmSystem.Level level)
        {
            var r = Rows()[(int)level];
            return new Row { Engines = r[0], Escalate = r[1], MaxAlarm = r[2], Hours = r[3], Ambulances = r[4], Close = r[5] != 0 };
        }

        public static void Set(int level, int field, int value)
        {
            if (level < 0 || level > 5 || field < 0 || field > 5 || level == 5 && field > 0) return;
            var rows = Parse(Mod.Setting.FireAao);
            rows[level][field] = System.Math.Max(Range[field][0], System.Math.Min(Range[field][1], value));
            Mod.Setting.FireAao = string.Join(";", rows.Select(r => string.Join(",", r)));
            Mod.Setting.ApplyAndSave();
        }

        public static void Reset() { Mod.Setting.FireAao = ""; Mod.Setting.ApplyAndSave(); }

        public static void Write(IJsonWriter w)
        {
            var rows = Rows();
            w.ArrayBegin(6u);
            for (int l = 0; l < 6; l++)
            {
                w.ArrayBegin(6u);
                for (int i = 0; i < 6; i++) w.Write(rows[l][i]);
                w.ArrayEnd();
            }
            w.ArrayEnd();
        }
    }

    public partial class DispatchUISystem
    {
        private RawValueBinding m_FireAao;
        private void CreateFireAao()
        {
            AddBinding(m_FireAao = new RawValueBinding(Group, "fireAao", FireAao.Write));
            AddBinding(new TriggerBinding<int, int, int>(Group, "setFireAao", (l, f, v) => { FireAao.Set(l, f, v); m_FireAao.Update(); }));
            AddBinding(new TriggerBinding(Group, "resetFireAao", () => { FireAao.Reset(); m_FireAao.Update(); }));
        }
    }
}
