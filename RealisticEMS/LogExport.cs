using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace RealisticEMS
{
    /// <summary>
    /// Full: copies the log to a new folder with a SHA-256 manifest. No signing key ships in the DLL (it would be extractable), so this is not tamper-proof.
    /// Quick: one JSON file with only warnings/errors, grouped by source line (count, first/last time, a few samples), plus the log's tail.
    /// </summary>
    public static class LogExport
    {
        private const int Samples = 3, Tail = 20;
        // "[2026-11-26 20:30:35,072] [WARN]  realistic_ems::ambulance_stuck_guard:52: msg"
        private static readonly Regex s_Line = new Regex(@"^\[([^\]]+)\] \[(\w+)\]\s+(\S+?:\d+): (.*)$");

        private static string LogsDir => Path.Combine(Application.persistentDataPath, "Logs");

        private static byte[] ReadLog()
        {
            using (var fs = new FileStream(Path.Combine(LogsDir, "RealisticEMS.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var ms = new MemoryStream()) { fs.CopyTo(ms); return ms.ToArray(); }
        }

        public static void Run()
        {
            try
            {
                byte[] data = ReadLog();
                string sha;
                using (var h = SHA256.Create()) sha = BitConverter.ToString(h.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
                string ts = DateTime.UtcNow.ToString("o");

                string dir = Path.Combine(LogsDir, "RealisticEMS-export-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, "RealisticEMS.log"), data);
                File.WriteAllText(Path.Combine(dir, "RealisticEMS.log.sha256.json"),
                    "{\"version\":\"" + Mod.Version + "\",\"timestamp\":\"" + ts + "\",\"sha256\":\"" + sha + "\"}");
                Log.Warn("Log exported to " + dir); // Warn so it shows even with debug logging off
            }
            catch (Exception e) { Log.Warn("Log export failed: " + e.Message); }
        }

        public static void RunQuick()
        {
            try
            {
                string text = Scrub(Encoding.UTF8.GetString(ReadLog()));
                string path = Path.Combine(LogsDir, "RealisticEMS-report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json");
                var mods = OtherMods();
                // local file: the player reviews it before sharing, so suspects go in without asking
                File.WriteAllText(path, BuildQuick(text, DateTime.UtcNow.ToString("o"), mods, Suspects(text, mods)));
                Log.Warn("Quick report written to " + path);
            }
            catch (Exception e) { Log.Warn("Quick report failed: " + e.Message); }
        }

        // Google Form: form's /formResponse URL + the paragraph field's entry id (from "Get pre-filled link").
        private const string FormUrl = "https://docs.google.com/forms/d/e/1FAIpQLSdKT7o8tlhFNv1esBeWHzdCE6gcsUltWF8m3Ex9MjN6wMTO9A/formResponse";
        private const string FormField = "entry.1750832341";
        private const string NoteField = "entry.173188793"; // player's own description
        // One Paragraph field per screenshot (ReportShots.Max). Placeholder ids = screenshots are skipped.
        private static readonly string[] ShotFields = { "entry.1800094794", "entry.256618540", "entry.613124281" };
        private const int SheetCellLimit = 45000; // Google Sheets cell max is 50k chars
        private static bool s_Sending;

        /// <summary>Send progress for the UI: "sending", "sent", "failed", "cancelled", "noconsent".</summary>
        public static event Action<string> StateChanged;
        private static void State(string s, string log) { Log.Warn(log); StateChanged?.Invoke(s); }
        // "D:\Max\Games\Mods\Foo.dll" -> "<path>\Foo.dll": folder names can hold real names, the file name is what helps debugging.
        // ponytail: may also swallow text between two paths on one line; over-scrubbing is the safe side
        private static readonly Regex s_Path = new Regex(@"[A-Za-z]:[\\/]+(?:[^\\/\r\n""]*[\\/]+)*");

        internal static string Scrub(string s) => s_Path.Replace(s, @"<path>\");

        /// <summary>Posts the quick report (plus up to ReportShots.Max screenshot file names) to the Google Form.
        /// If other mods look involved, asks first whether to name them. Non-blocking; result is logged and sent to StateChanged.</summary>
        public static void Send(IList<string> shots = null, string note = "")
        {
            if (Mod.Setting == null || !Mod.Setting.ReportConsent) { State("noconsent", "Report not sent: consent not given"); return; }
            if (s_Sending) return; // ponytail: no cooldown beyond in-flight; Google Forms has its own spam limits
            var picked = new List<string>();
            if (shots != null)
                foreach (var s in shots)
                    if (picked.Count < ReportShots.Max && ReportShots.IsValid(s) && !picked.Contains(s)) picked.Add(s);
            try
            {
                string text = Scrub(Encoding.UTF8.GetString(ReadLog()));
                var mods = OtherMods();
                var sus = Suspects(text, mods);
                if (sus.Count == 0) { Post(text, mods, sus, picked, note); return; }

                var names = new List<string>();
                foreach (var s in sus) names.Add(s.Name);
                bool de = Mod.German;
                var L = (Func<string, Game.UI.Localization.LocalizedString>)Game.UI.Localization.LocalizedString.Value;
                var dialog = new Game.UI.ConfirmationDialog(
                    L("Realistic EMS"),
                    L((de ? "Diese Mods tauchen in den Fehlern zusammen mit Realistic EMS auf: " : "These mods show up in the errors together with Realistic EMS: ")
                      + string.Join(", ", names)
                      + (de ? ". Ihre Namen, Versionen und Ladefehler zum Bericht hinzufügen?" : ". Add their names, versions and load errors to the report?")),
                    L(de ? "Hinzufügen und senden" : "Add and send"),
                    L(de ? "Abbrechen" : "Cancel"),
                    new[] { L(de ? "Ohne senden" : "Send without") });
                // game UI: 0 = confirm, 1 = cancel/close, 2+ = otherActions
                Game.SceneFlow.GameManager.instance.userInterface.appBindings.ShowConfirmationDialog(dialog, choice =>
                {
                    if (choice == 0) Post(text, mods, sus, picked, note);
                    else if (choice == 2) Post(text, mods, new List<ModEntry>(), picked, note);
                    else State("cancelled", "Report cancelled");
                });
            }
            catch (Exception e) { State("failed", "Report send failed: " + e.Message); }
        }

        private static void Post(string text, List<ModEntry> mods, List<ModEntry> suspects, List<string> shots, string note)
        {
            if (s_Sending) return;
            try
            {
                s_Sending = true;
                StateChanged?.Invoke("sending");
                var form = new WWWForm();
                int sent = 0;
                for (int i = 0; i < shots.Count && i < ShotFields.Length; i++)
                {
                    if (ShotFields[i].StartsWith("entry.SHOT")) { Log.Warn("screenshot skipped: form field id not set in LogExport.ShotFields"); break; }
                    string data = ReportShots.ToDataUrl(shots[i], SheetCellLimit);
                    if (data == null) { Log.Warn("screenshot skipped: could not shrink " + shots[i]); continue; }
                    form.AddField(ShotFields[sent], data);
                    sent++;
                }
                string json = BuildQuick(text, DateTime.UtcNow.ToString("o"), mods, suspects, sent);
                if (json.Length > SheetCellLimit) json = json.Substring(0, SheetCellLimit) + "\n...truncated";
                form.AddField(FormField, json);
                note = Scrub((note ?? "").Trim());
                form.AddField(NoteField, note.Length == 0 ? "-" : note.Length > 1500 ? note.Substring(0, 1500) : note); // required field in the form
                var req = UnityEngine.Networking.UnityWebRequest.Post(FormUrl, form);
                req.SendWebRequest().completed += _ =>
                {
                    s_Sending = false;
                    if (req.result == UnityEngine.Networking.UnityWebRequest.Result.Success) State("sent", $"Report sent, thank you (screenshots={sent})");
                    else State("failed", $"Report send failed: {req.responseCode} {req.error}");
                    req.Dispose();
                };
            }
            catch (Exception e) { s_Sending = false; State("failed", "Report send failed: " + e.Message); }
        }

        private class Group { public string Level, Source, First, Last; public int Count; public List<string> Samples = new List<string>(); }

        internal static string BuildQuick(string text, string timestamp, List<ModEntry> mods, List<ModEntry> suspects, int screenshots = 0)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            var levels = new SortedDictionary<string, int>();
            var groups = new Dictionary<string, Group>();
            var order = new List<Group>();
            Group cur = null; // group of the last WARN/ERROR line, so "caused by"/stack lines land in its last sample
            int total = 0;

            foreach (var line in lines)
            {
                if (line.Length == 0) continue;
                var m = s_Line.Match(line);
                if (!m.Success)
                {
                    if (cur != null && cur.Samples.Count > 0 && cur.Count <= Samples) cur.Samples[cur.Samples.Count - 1] += "\n" + line;
                    continue;
                }
                total++;
                string level = m.Groups[2].Value, src = m.Groups[3].Value;
                levels[level] = levels.TryGetValue(level, out int n) ? n + 1 : 1;
                if (level != "WARN" && level != "ERROR") { cur = null; continue; }

                string key = level + " " + src;
                if (!groups.TryGetValue(key, out cur))
                {
                    groups[key] = cur = new Group { Level = level, Source = src, First = m.Groups[1].Value };
                    order.Add(cur);
                }
                cur.Count++;
                cur.Last = m.Groups[1].Value;
                if (cur.Samples.Count < Samples) cur.Samples.Add(m.Groups[4].Value);
            }
            order.Sort((a, b) => a.Level != b.Level ? (a.Level == "ERROR" ? -1 : 1) : b.Count.CompareTo(a.Count));

            var sb = new StringBuilder("{\n");
            sb.Append("  \"kind\": \"quick\",\n");
            sb.Append("  \"version\": ").Append(Str(Mod.Version)).Append(",\n");
            sb.Append("  \"timestamp\": ").Append(Str(timestamp)).Append(",\n");
            sb.Append("  \"log_level\": ").Append(Str(Log.MaxLevel.ToString())).Append(",\n");
            sb.Append("  \"log_filter\": ").Append(Str(Log.Filter)).Append(",\n");
            int local = 0;
            foreach (var mod in mods) if (mod.Local) local++;
            sb.Append("  \"mods\": {\"published\": ").Append(mods.Count - local).Append(", \"local\": ").Append(local).Append("},\n");
            sb.Append("  \"suspected_mods\": [");
            for (int i = 0; i < suspects.Count; i++)
            {
                var s = suspects[i];
                sb.Append(i == 0 ? "\n    " : ",\n    ").Append("{\"name\": ").Append(Str(s.Name))
                  .Append(", \"version\": ").Append(Str(s.Version))
                  .Append(", \"state\": ").Append(Str(s.State));
                if (!string.IsNullOrEmpty(s.Error)) sb.Append(", \"error\": ").Append(Str(Scrub(s.Error)));
                sb.Append('}');
            }
            sb.Append(suspects.Count > 0 ? "\n  ],\n" : "],\n");
            sb.Append("  \"screenshots\": ").Append(screenshots).Append(",\n");
            sb.Append("  \"lines\": ").Append(total).Append(",\n");
            sb.Append("  \"levels\": {");
            bool first = true;
            foreach (var kv in levels) { sb.Append(first ? "" : ", ").Append(Str(kv.Key)).Append(": ").Append(kv.Value); first = false; }
            sb.Append("},\n  \"issues\": [");
            for (int i = 0; i < order.Count; i++)
            {
                var g = order[i];
                sb.Append(i == 0 ? "\n" : ",\n").Append("    {\"level\": ").Append(Str(g.Level))
                  .Append(", \"source\": ").Append(Str(g.Source))
                  .Append(", \"count\": ").Append(g.Count)
                  .Append(", \"first\": ").Append(Str(g.First))
                  .Append(", \"last\": ").Append(Str(g.Last))
                  .Append(", \"samples\": [");
                for (int j = 0; j < g.Samples.Count; j++) sb.Append(j == 0 ? "" : ", ").Append(Str(g.Samples[j]));
                sb.Append("]}");
            }
            sb.Append(order.Count > 0 ? "\n  ],\n" : "],\n");
            sb.Append("  \"tail\": [");
            int start = Math.Max(0, lines.Length - Tail - 1);
            first = true;
            for (int i = start; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue;
                sb.Append(first ? "\n    " : ",\n    ").Append(Str(lines[i]));
                first = false;
            }
            sb.Append(first ? "]\n}\n" : "\n  ]\n}\n");
            return sb.ToString();
        }

        internal class ModEntry { public string Name, Version, State, Error; public bool Local; public List<string> Tokens = new List<string>(); }

        // Namespace roots every mod shares with the game; matching them would flag everyone.
        private static readonly HashSet<string> s_CommonRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "System", "Unity", "UnityEngine", "Game", "Colossal", "Microsoft", "Mono", "HarmonyLib", "Harmony", "Newtonsoft", "cohtml", "RealisticEMS" };

        /// <summary>Other code mods with the names to look for in stack traces (assembly name + root namespaces).
        /// Asset-only subscriptions (maps, buildings) are not listed by ModManager.</summary>
        private static List<ModEntry> OtherMods()
        {
            var list = new List<ModEntry>();
            try
            {
                var mm = Game.SceneFlow.GameManager.instance?.modManager;
                if (mm == null) return list;
                string self = typeof(Mod).Assembly.GetName().Name;
                foreach (var info in mm)
                {
                    try
                    {
                    var an = new System.Reflection.AssemblyName(info.assemblyFullName ?? info.name ?? "?");
                    if (an.Name == self) continue;
                    var e = new ModEntry { Name = an.Name, Version = an.Version?.ToString() ?? "", State = info.state.ToString(),
                        Error = info.loadError, Local = info.asset == null || info.asset.isLocal };
                    e.Tokens.Add(an.Name);
                    var asm = info.asset?.assembly;
                    if (asm != null)
                    {
                        Type[] types;
                        try { types = asm.GetTypes(); } catch (System.Reflection.ReflectionTypeLoadException ex) { types = ex.Types; }
                        foreach (var t in types)
                        {
                            string root = t?.Namespace?.Split('.')[0];
                            if (!string.IsNullOrEmpty(root) && !e.Tokens.Contains(root)) e.Tokens.Add(root);
                        }
                    }
                    e.Tokens.RemoveAll(tok => tok.Length < 4 || s_CommonRoots.Contains(tok));
                    list.Add(e);
                    }
                    catch (Exception ex) { Log.Warn("mod skipped in list: " + ex.GetType().Name + " " + (ex.StackTrace ?? "").Split((char)10)[0]); }
                }
            }
            catch (Exception ex) { Log.Warn("mod list unavailable: " + ex.Message + " " + (ex.StackTrace ?? "").Split((char)10)[0]); }
            return list;
        }

        /// <summary>Mods that failed to load, or whose namespace/assembly name appears in our WARN/ERROR lines or their stack traces
        /// ("at OtherMod.Patches.Foo..."). ponytail: heuristic, only sees our own log; scan Player.log too if conflicts slip through.</summary>
        internal static List<ModEntry> Suspects(string log, List<ModEntry> mods)
        {
            var issues = new StringBuilder();
            bool inIssue = false;
            foreach (var line in log.Replace("\r\n", "\n").Split('\n'))
            {
                var m = s_Line.Match(line);
                if (m.Success) inIssue = m.Groups[2].Value == "WARN" || m.Groups[2].Value == "ERROR";
                if (inIssue) issues.Append(line).Append('\n');
            }
            string text = issues.ToString();
            var found = new List<ModEntry>();
            foreach (var mod in mods)
            {
                bool hit = mod.State.EndsWith("Error");
                foreach (var tok in mod.Tokens)
                    if (!hit && Regex.IsMatch(text, @"\b" + Regex.Escape(tok) + @"\.")) hit = true;
                if (hit) found.Add(mod);
            }
            return found;
        }

        internal static string Str(string s)
        {
            var sb = new StringBuilder(s.Length + 2).Append('"');
            foreach (char c in s ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4")); else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        internal static void SelfCheck()
        {
            void Expect(bool ok, string what) { if (!ok) Log.Error("log export self-check failed: " + what); }
            string log =
                "[2026-01-01 10:00:00,000] [INFO]  realistic_ems::mod:73: loaded\n" +
                "[2026-01-01 10:00:01,000] [WARN]  realistic_ems::a:5: stuck id=1\n" +
                "[2026-01-01 10:00:02,000] [WARN]  realistic_ems::a:5: stuck id=2\n" +
                "[2026-01-01 10:00:03,000] [ERROR] realistic_ems::b:9: boom \"x\"\n" +
                "  caused by: NullReferenceException: y\n" +
                "  at TrafficPlus.Patches.LaneFix.Postfix ()\n" +
                "[2026-01-01 10:00:04,000] [INFO]  realistic_ems::mod:80: prefab QuietMod.Thing\n";
            var mods = new List<ModEntry>
            {
                new ModEntry { Name = "TrafficPlus", Version = "1.0", State = "Loaded", Tokens = { "TrafficPlus" } },
                new ModEntry { Name = "QuietMod", Version = "1.0", State = "Loaded", Tokens = { "QuietMod" } },
                new ModEntry { Name = "Broken", Version = "1.0", State = "LoadAssemblyError", Local = true },
            };
            var sus = Suspects(log, mods);
            Expect(sus.Count == 2 && sus[0].Name == "TrafficPlus" && sus[1].Name == "Broken", "suspects: stack frame + load error, not info lines");
            string json = BuildQuick(log, "t", mods, sus);
            Expect(json.Contains("\"published\": 2, \"local\": 1"), "mod counts");
            Expect(json.Contains("\"name\": \"TrafficPlus\"") && !json.Contains("\"name\": \"QuietMod\""), "only suspects named");
            Expect(json.Contains("\"INFO\": 2") && json.Contains("\"WARN\": 2") && json.Contains("\"ERROR\": 1"), "level counts");
            Expect(json.Contains("\"source\": \"realistic_ems::a:5\", \"count\": 2"), "warnings grouped by source line");
            Expect(json.IndexOf("realistic_ems::b:9\"") < json.IndexOf("realistic_ems::a:5\""), "errors first");
            Expect(json.Contains("boom \\\"x\\\"\\n  caused by: NullReferenceException: y"), "continuation + escaping");
            Expect(!json.Contains("\"source\": \"realistic_ems::mod:73\""), "info not an issue");
            Expect(Scrub(@"in C:\Users\Roli\Mods\Foo.cs:52") == @"in <path>\Foo.cs:52", "path scrub keeps file name");
            Expect(Scrub(@"load D:/Max Muster/Games/Bar.dll failed") == @"load <path>\Bar.dll failed", "path scrub, spaces and /");
            Expect(Scrub("no paths here: a=1") == "no paths here: a=1", "path scrub leaves plain text");
        }
    }
}
