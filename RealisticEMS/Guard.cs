using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Entities;

namespace RealisticEMS
{
    /// <summary>
    /// Wraps one module's update: an exception skips that module for 1, 2, 4 ... 1024 updates and then retries,
    /// so one broken module neither takes the others down nor floods the log every frame.
    /// Logs "[ERROR] realistic_ems::&lt;module&gt;:0: Unrecoverable error in &lt;Module&gt; ..." (full stack on the first failure of a streak).
    /// Native crashes (access violations inside the engine) cannot be caught here.
    /// </summary>
    public sealed class Guard
    {
        /// <summary>Module name (without "System"), raised once per module and session on its first failure; DispatchUISystem shows crash.tsx.</summary>
        public static event Action<string> Critical;
        private static readonly HashSet<string> s_Announced = new HashSet<string>();

        private readonly string m_Name, m_File;
        private readonly Action m_Tick;
        private readonly bool m_Notify;
        private int m_Fails, m_Wait;

        public Guard(object system, Action tick)
        {
            m_Name = system.GetType().Name;
            m_File = m_Name + ".cs"; // logs under the module's own target, so the report groups each module separately
            m_Tick = tick;
            s_All.Add(this);
            m_Notify = system is ComponentSystemBase; // the self-check's fake module stays silent
        }

        // ---- stutter report: once a minute, how long frames took and how much of that was this mod ----
        private const int HitchMs = 50;
        private static readonly List<Guard> s_All = new List<Guard>();
        private static long s_FrameStart, s_Since, s_FrameMod, s_ModTotal, s_WorstTicks;
        private static int s_Frame = -1, s_Frames, s_Hitches, s_ModHitches, s_Gc;
        private static double s_Longest;
        private static string s_Worst = "";
        private long m_Total, m_Max, m_Bytes;

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        /// <summary>First module of a new frame: books the frame before it.</summary>
        // ponytail: includes time a module waits for the game's own jobs, and memory other threads take meanwhile.
        private static void Frame()
        {
            int frame = UnityEngine.Time.frameCount;
            if (frame == s_Frame) return;
            long now = Stopwatch.GetTimestamp();
            if (s_Frame >= 0)
            {
                double ms = Ms(now - s_FrameStart), mod = Ms(s_FrameMod);
                s_Frames++; s_ModTotal += s_FrameMod; s_Longest = Math.Max(s_Longest, ms);
                if (ms > HitchMs) s_Hitches++;
                if (mod > 10) { if (s_ModHitches++ < 5) Log.Info($"stutter: frame {ms:0} ms, this mod {mod:0} ms, most in {s_Worst} {Ms(s_WorstTicks):0} ms"); }
            }
            else s_Since = now;
            s_Frame = frame; s_FrameStart = now; s_FrameMod = s_WorstTicks = 0;
            if (Ms(now - s_Since) < 60000) return;
            s_All.Sort((a, b) => b.m_Total.CompareTo(a.m_Total));
            var top = new List<string>();
            for (int i = 0; i < s_All.Count && i < 6; i++) top.Add($"{s_All[i].m_Name} {Ms(s_All[i].m_Total) / s_Frames:0.00}/{Ms(s_All[i].m_Max):0}");
            int gc = GC.CollectionCount(0);
            Log.Info($"frame times: avg {Ms(now - s_Since) / s_Frames:0.0} ms, longest {s_Longest:0} ms, over {HitchMs} ms: {s_Hitches} of {s_Frames}; this mod avg {Ms(s_ModTotal) / s_Frames:0.00} ms, over 10 ms: {s_ModHitches}; gc {gc - s_Gc}; avg/max ms: {string.Join(", ", top)}");
            s_All.Sort((a, b) => b.m_Bytes.CompareTo(a.m_Bytes));
            long bytes = 0;
            foreach (var g in s_All) bytes += g.m_Bytes;
            top.Clear();
            for (int i = 0; i < s_All.Count && i < 6; i++) top.Add($"{s_All[i].m_Name} {s_All[i].m_Bytes / 1048576.0:0.0}");
            Log.Info($"memory: this mod {bytes / 1048576.0:0.0} MB per minute, heap {GC.GetTotalMemory(false) / 1048576} MB; MB: {string.Join(", ", top)}");
            foreach (var g in s_All) g.m_Total = g.m_Max = g.m_Bytes = 0;
            s_Gc = gc; s_Since = now; s_ModTotal = 0; s_Frames = s_Hitches = s_ModHitches = 0; s_Longest = 0;
        }

        public void Run()
        {
            if (m_Wait > 0) { m_Wait--; return; }
            Frame();
            long t0 = Stopwatch.GetTimestamp(), heap = GC.GetTotalMemory(false);
            try { m_Tick(); }
            catch (Exception e) { Fail(e); return; }
            finally { long d = Stopwatch.GetTimestamp() - t0; m_Total += d; m_Max = Math.Max(m_Max, d); m_Bytes += Math.Max(0, GC.GetTotalMemory(false) - heap); s_FrameMod += d; if (d > s_WorstTicks) { s_WorstTicks = d; s_Worst = m_Name; } }
            if (m_Fails > 0) { Log.Info($"{m_Name} recovered after {m_Fails} failed attempt(s)", m_File, 0); m_Fails = 0; }
        }

        internal void Fail(Exception e)
        {
            m_Fails++;
            m_Wait = 1 << Math.Min(m_Fails - 1, 10);
            string msg = $"Unrecoverable error in {m_Name} module (failure {m_Fails}), skipped, retrying in {m_Wait} update(s)";
            if (m_Fails == 1) Log.Error(e, msg, m_File, 0);
            else Log.Error($"{msg}: {e.GetType().Name}: {e.Message}", m_File, 0);
            if (m_Notify && s_Announced.Add(m_Name))
            {
                string module = m_Name.EndsWith("System") ? m_Name.Substring(0, m_Name.Length - 6) : m_Name;
                try { Critical?.Invoke(module); } catch { } // the notification must not fail the guard
            }
        }

        internal static void SelfCheck()
        {
            int calls = 0; bool boom = true;
            var g = new Guard(new object(), () => { calls++; if (boom) throw new InvalidOperationException("self-check"); });
            string filter = Log.Filter;
            Log.Filter = filter + ",object=off"; // keep the fake failure out of the log
            try
            {
                g.Run(); // fails, waits 1
                g.Run(); // skipped
                boom = false;
                g.Run(); // retries, recovers
            }
            finally { Log.Filter = filter; }
            if (calls != 2 || g.m_Fails != 0) Log.Error($"guard self-check failed: calls={calls} fails={g.m_Fails}");
        }
    }
}
