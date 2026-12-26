using System;
using System.IO;
using System.Text.RegularExpressions;

namespace RealisticEMS
{
    /// <summary>
    /// CS2's LoadSettings drops the whole file when one value fails to read (wrong type, renamed enum value, hand edit),
    /// so the player gets the setup screen and defaults on every launch. This re-reads RealisticEMS.coc line by line after
    /// it and applies every top-level value that still parses; a bad value only loses itself.
    /// When the normal load worked this just sets the same values again.
    /// </summary>
    internal static class SettingsRescue
    {
        // Top-level entries only (4-space indent): "Name": value,  Object values (key bindings) are left to the game.
        private static readonly Regex Line = new Regex(@"^    ""(\w+)"":\s*(.+?),?\s*$");

        public static void Apply(Setting s)
        {
            string path = Path.Combine(UnityEngine.Application.persistentDataPath, nameof(RealisticEMS) + ".coc");
            string[] lines;
            try { if (!File.Exists(path)) return; lines = File.ReadAllLines(path); }
            catch (Exception e) { UnityEngine.Debug.LogWarning($"[RealisticEMS] settings file unreadable: {e.Message}"); return; }

            foreach (var raw in lines)
            {
                var m = Line.Match(raw); if (!m.Success) continue;
                var p = typeof(Setting).GetProperty(m.Groups[1].Value);
                if (p == null || !p.CanRead || p.GetSetMethod() == null) continue; // no getter = a button (export, open link): never trigger it
                string v = m.Groups[2].Value;
                try
                {
                    var t = p.PropertyType; object val;
                    if (t == typeof(bool)) val = bool.Parse(v);
                    else if (t == typeof(int)) val = int.Parse(v, System.Globalization.CultureInfo.InvariantCulture);
                    else if (t == typeof(float)) val = float.Parse(v, System.Globalization.CultureInfo.InvariantCulture);
                    else if (t == typeof(string) && v.Length >= 2 && v[0] == '"' && v[v.Length - 1] == '"') val = Regex.Unescape(v.Substring(1, v.Length - 2));
                    else if (t.IsEnum && v.Length >= 2 && v[0] == '"') val = Enum.Parse(t, v.Trim('"'));
                    else continue;
                    p.SetValue(s, val);
                }
                catch (Exception e) { UnityEngine.Debug.LogWarning($"[RealisticEMS] setting {p.Name} = {v} ignored ({e.GetType().Name}), default kept"); }
            }
        }
    }
}
