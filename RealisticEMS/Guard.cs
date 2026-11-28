using System;
using System.Collections.Generic;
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
            m_Notify = system is ComponentSystemBase; // the self-check's fake module stays silent
        }

        public void Run()
        {
            if (m_Wait > 0) { m_Wait--; return; }
            try { m_Tick(); }
            catch (Exception e) { Fail(e); return; }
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
