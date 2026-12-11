using Colossal.Entities;
using Colossal.Serialization.Entities;
using Game;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Events;
using Game.Simulation;
using Game.Tools;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;

namespace RealisticEMS
{
    /// <summary>
    /// Manhunt (needs Setting.PoliceDispatch): vanilla lets a criminal who is not caught at the scene simply walk away for good.
    /// Here the police search for them: with CatchPercent the search finds them after 20-60 game minutes (retried while they are outdoors
    /// for up to 3 h), which opens a fresh crime scene in the building they stand in. Our dispatch sends a car, secures it, arrests,
    /// and the prisoner van (PoliceDispatchSystem) does the rest. The other 30 % stay free.
    /// Escape = a watched crime site vanished without being secured and its criminal is not arrested.
    /// The new scene keeps the original crime kind (Kinds, read by PoliceDispatchSystem.Claim) and sends Setting.ManhuntCars cars.
    /// ponytail: Kinds is not saved; a hunt running at save time resumes (ManhuntTarget is saved) but the scene then gets a random kind.
    /// </summary>
    /// <summary>On an escaped criminal being searched for. Saved with the citizen.</summary>
    public struct ManhuntTarget : IComponentData, ISerializable
    {
        public uint m_Due, m_Until;
        public byte m_Kind;
        public void Serialize<TWriter>(TWriter w) where TWriter : IWriter { w.Write(m_Due); w.Write(m_Until); w.Write(m_Kind); }
        public void Deserialize<TReader>(TReader r) where TReader : IReader { r.Read(out m_Due); r.Read(out m_Until); r.Read(out m_Kind); }
    }

    public partial class ManhuntSystem : GameSystemBase
    {
        /// <summary>Crime event of a manhunt scene -> kind of the original crime; PoliceDispatchSystem.Claim takes it (and sends the convoy).</summary>
        public static readonly Dictionary<Entity, byte> Kinds = new Dictionary<Entity, byte>();
        private sealed class Watch { public Entity Citizen; public bool Secured; public byte Kind; }
        private readonly Dictionary<Entity, Watch> m_Watch = new Dictionary<Entity, Watch>(); // crime site -> its criminal
        private EntityQuery m_Criminals, m_Sites, m_Hunted;
        private SimulationSystem m_Sim;
        private Unity.Mathematics.Random m_Random = new Unity.Mathematics.Random(0x4d4e48u);

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Sim = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_Criminals = GetEntityQuery(ComponentType.ReadOnly<Criminal>(), ComponentType.ReadOnly<Citizen>(), ComponentType.Exclude<Deleted>());
            m_Hunted = GetEntityQuery(ComponentType.ReadOnly<ManhuntTarget>(), ComponentType.ReadOnly<Citizen>(), ComponentType.Exclude<Deleted>());
            m_Sites = GetEntityQuery(ComponentType.ReadOnly<AccidentSite>(), ComponentType.Exclude<Deleted>());
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            m_Watch.Clear(); Kinds.Clear();
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();

        private void Tick()
        {
            uint now = m_Sim.frameIndex;
            if (now % 32 != 0 || !Mod.Setting.PoliceDispatch) return;
            var em = EntityManager;

            var byEvent = new Dictionary<Entity, Entity>();
            using (var crooks = m_Criminals.ToEntityArray(Allocator.Temp))
                foreach (var c in crooks)
                {
                    var cr = em.GetComponentData<Criminal>(c);
                    if (cr.m_Event != Entity.Null && (cr.m_Flags & (CriminalFlags.Arrested | CriminalFlags.Prisoner)) == 0) byEvent[cr.m_Event] = c;
                }

            var live = new HashSet<Entity>();
            using (var sites = m_Sites.ToEntityArray(Allocator.Temp))
                foreach (var s in sites)
                {
                    var a = em.GetComponentData<AccidentSite>(s);
                    if ((a.m_Flags & AccidentSiteFlags.CrimeScene) == 0) continue;
                    live.Add(s);
                    if (!m_Watch.TryGetValue(s, out var w))
                    {
                        if (!byEvent.TryGetValue(a.m_Event, out var citizen)) continue;
                        m_Watch[s] = w = new Watch { Citizen = citizen };
                    }
                    if ((a.m_Flags & AccidentSiteFlags.Secured) != 0) w.Secured = true;
                    if (em.TryGetComponent(s, out CrimeCall cc) && cc.m_Kind != 0) w.Kind = cc.m_Kind;
                }

            foreach (var s in new List<Entity>(m_Watch.Keys))
            {
                if (live.Contains(s)) continue;
                var w = m_Watch[s];
                m_Watch.Remove(s);
                if (w.Secured || !em.Exists(w.Citizen)) continue;
                if (em.TryGetComponent(w.Citizen, out Criminal cr) && (cr.m_Flags & (CriminalFlags.Arrested | CriminalFlags.Prisoner)) != 0) continue; // caught
                if (m_Random.NextInt(100) >= Mod.Setting.ManhuntCatchPercent) { Log.Info($"manhunt: criminal={w.Citizen.Index} escaped, search found nothing"); continue; }
                uint fpm = (uint)OnSceneCareSystem.FramesPerGameMinute;
                uint due = now + (uint)(Mod.Setting.ManhuntMinutes * m_Random.NextFloat(0.5f, 1.5f) * fpm);
                var mt = new ManhuntTarget { m_Due = due, m_Until = due + 180 * fpm, m_Kind = w.Kind };
                if (em.HasComponent<ManhuntTarget>(w.Citizen)) em.SetComponentData(w.Citizen, mt); else em.AddComponentData(w.Citizen, mt);
                Log.Info($"manhunt: criminal={w.Citizen.Index} escaped, search started");
            }

            using var hunted = m_Hunted.ToEntityArray(Allocator.Temp);
            foreach (var c in hunted)
            {
                var h = em.GetComponentData<ManhuntTarget>(c);
                if (now < h.m_Due && h.m_Due - now < 1000000u) continue; // second test: frame counter wrapped / bad save
                if (now > h.m_Until) { em.RemoveComponent<ManhuntTarget>(c); continue; }
                if (!em.TryGetComponent(c, out CurrentBuilding cb) || !em.HasComponent<Building>(cb.m_CurrentBuilding)) continue; // outdoors: look again
                em.RemoveComponent<ManhuntTarget>(c);
                var ev = DispatchUISystem.StartCrime(em, c, true);
                if (ev == Entity.Null) continue;
                Kinds[ev] = h.m_Kind;
                Log.Info($"manhunt: criminal={c.Index} found in building={cb.m_CurrentBuilding.Index}");
            }
        }
    }
}
