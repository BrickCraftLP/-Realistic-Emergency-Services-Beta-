using System.Collections.Generic;
using System.Text;
using Colossal.UI.Binding;
using Unity.Entities;

namespace RealisticEMS
{
    /// <summary>One byte of the saved call archive (JSON lines), on the city entity like EmsHistory.</summary>
    public struct CallLogBytes : IBufferElementData, Colossal.Serialization.Entities.ISerializable
    {
        public byte b;
        public void Serialize<TWriter>(TWriter writer) where TWriter : Colossal.Serialization.Entities.IWriter => writer.Write(b);
        public void Deserialize<TReader>(TReader reader) where TReader : Colossal.Serialization.Entities.IReader => reader.Read(out b);
    }

    public partial class DispatchUISystem
    {
        // Archive of finished ambulance calls (setting KeepCallHistory), newest last. ponytail: R (ambulance), P (police) and F (fire) calls, told apart by their number prefix; assist rows of police/fire at an R call are not logged twice.
        private const int CallLogMax = 500;
        private struct CallRec { public string no, addr, code, level, reason, dest, units, closed; }
        private readonly List<CallRec> m_CallLog = new List<CallRec>();
        private readonly Dictionary<(Entity, char), CallRec> m_LiveCalls = new Dictionary<(Entity, char), CallRec>(); // call key + service letter -> last seen details
        private RawValueBinding m_CallLogBinding;
        private bool m_CallLogDirty, m_CallLogOpen;

        private void CreateCallLog()
        {
            AddBinding(m_CallLogBinding = new RawValueBinding(Group, "callHistory", WriteCallLog));
            AddBinding(new TriggerBinding<bool>(Group, "callHistoryOpen", on => { m_CallLogOpen = on; if (on) m_CallLogBinding.Update(); }));
        }

        /// <summary>Remembers a running call's details; called every track pass for each unit on it (svc R / P / F).</summary>
        private void LogLive(Entity key, char svc, string no, string addr, string code, string level, string reason, string callsign)
        {
            if (!Mod.Setting.KeepCallHistory || key == Entity.Null || string.IsNullOrEmpty(no)) return;
            m_LiveCalls.TryGetValue((key, svc), out var r);
            r.no = no; r.addr = addr;
            if (!string.IsNullOrEmpty(code)) { r.code = code; r.level = level; r.reason = reason; }
            r.units = r.units == null ? callsign : r.units.Contains(callsign) ? r.units : r.units + ", " + callsign;
            m_LiveCalls[(key, svc)] = r;
        }

        /// <summary>A call's number was dropped (call finished): moves it into the archive.</summary>
        private void LogClosed(Entity key, char svc)
        {
            if (!m_LiveCalls.TryGetValue((key, svc), out var r)) return;
            m_LiveCalls.Remove((key, svc));
            r.closed = m_Time.GetCurrentDateTime().ToString("yyyy-MM-dd HH:mm");
            m_CallLog.Add(r);
            if (m_CallLog.Count > CallLogMax) m_CallLog.RemoveAt(0);
            m_CallLogDirty = true;
            if (m_CallLogOpen) m_CallLogBinding.Update();
        }

        private void ClearCallLog() { m_CallLog.Clear(); m_LiveCalls.Clear(); m_CallLogDirty = true; if (m_CallLogOpen) m_CallLogBinding.Update(); }

        private void WriteCallLog(IJsonWriter w)
        {
            bool on = Mod.Setting.KeepCallHistory && m_CallLogOpen;
            w.ArrayBegin(on ? (uint)m_CallLog.Count : 0u);
            if (on)
                for (int i = m_CallLog.Count - 1; i >= 0; i--) // newest first
                {
                    var r = m_CallLog[i];
                    w.TypeBegin("ems.CallRec");
                    Prop(w, "callNo", r.no); Prop(w, "address", r.addr); Prop(w, "code", r.code); Prop(w, "level", r.level); Prop(w, "reason", r.reason);
                    Prop(w, "units", r.units); Prop(w, "closed", r.closed ?? "");
                    w.TypeEnd();
                }
            w.ArrayEnd();
        }

        // Tab-separated lines; fields never contain tabs/newlines (stripped on save).
        private static string Clean(string s) => (s ?? "").Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
        private void PersistCallLog(Entity city)
        {
            if (!m_CallLogDirty) return;
            m_CallLogDirty = false;
            var sb = new StringBuilder();
            foreach (var r in m_CallLog) sb.Append(Clean(r.no)).Append('\t').Append(Clean(r.addr)).Append('\t').Append(Clean(r.code)).Append('\t').Append(Clean(r.level)).Append('\t')
                .Append(Clean(r.reason)).Append('\t').Append(Clean(r.units)).Append('\t').Append(Clean(r.closed)).Append('\n');
            var buf = EntityManager.HasBuffer<CallLogBytes>(city) ? EntityManager.GetBuffer<CallLogBytes>(city) : EntityManager.AddBuffer<CallLogBytes>(city);
            buf.Clear(); foreach (var b in Encoding.UTF8.GetBytes(sb.ToString())) buf.Add(new CallLogBytes { b = b });
        }

        private void LoadCallLog(Entity city)
        {
            m_CallLog.Clear(); m_LiveCalls.Clear();
            if (!EntityManager.HasBuffer<CallLogBytes>(city)) return;
            var buf = EntityManager.GetBuffer<CallLogBytes>(city, true);
            var bytes = new byte[buf.Length]; for (int i = 0; i < bytes.Length; i++) bytes[i] = buf[i].b;
            foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n'))
            {
                var f = line.Split('\t');
                if (f.Length < 7) continue;
                m_CallLog.Add(new CallRec { no = f[0], addr = f[1], code = f[2], level = f[3], reason = f[4], units = f[5], closed = f[6] });
            }
        }
    }
}
