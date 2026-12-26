using Colossal.Entities;
using Colossal.UI.Binding;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Objects;
using Game.Tools;
using Game.UI.InGame;
using Game.Vehicles;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Ambulance = Game.Vehicles.Ambulance;
using PoliceCar = Game.Vehicles.PoliceCar;

namespace RealisticEMS
{
    /// <summary>
    /// Extra section in the selected-vehicle panel: Einsatzcode, a detail text and every unit on the same call.
    /// Shown for ambulances, NEF and ResponderDispatchSystem police/fire cars. Rendered by UI/src/mods/detail-sections.tsx.
    /// Fires (FireAlarmSystem): the same overview on the burning building and on every unit sent there.
    /// </summary>
    public partial class CallInfoSection : InfoSectionBase
    {
        protected override string group => nameof(CallInfoSection);

        private UnitNamingSystem m_Units;
        private ResponderDispatchSystem m_Responders;
        private OnSceneCareSystem m_Care;
        private Game.Simulation.SimulationSystem m_Sim;
        private string m_Phase;
        private readonly List<(string label, string value, float progress)> m_Bars = new List<(string, string, float)>();
        private EntityQuery m_Ambulances, m_Responders2;
        private AmpdsCode m_Code;
        private string m_Info;
        private readonly List<(Entity e, string callsign, string status, float progress, string eta)> m_List = new List<(Entity, string, string, float, string)>();
        private readonly List<(string label, string value)> m_Stats = new List<(string, string)>();

        public static void Install(World world, List<ISectionSource> sections) =>
            sections.Insert(0, world.GetOrCreateSystemManaged<CallInfoSection>());

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Units = World.GetOrCreateSystemManaged<UnitNamingSystem>();
            m_Responders = World.GetOrCreateSystemManaged<ResponderDispatchSystem>();
            m_Care = World.GetOrCreateSystemManaged<OnSceneCareSystem>();
            m_Sim = World.GetOrCreateSystemManaged<Game.Simulation.SimulationSystem>();
            m_Ambulances = GetEntityQuery(ComponentType.ReadOnly<Ambulance>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Responders2 = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Target>() },
                Any = new[] { ComponentType.ReadOnly<PoliceCar>(), ComponentType.ReadOnly<FireEngine>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() },
            });
        }

        protected override void Reset() { m_Code = null; m_FireCode = null; m_Info = ""; m_Phase = ""; m_Bars.Clear(); m_List.Clear(); m_Stats.Clear(); }

        private Entity PatientOf(Entity e)
        {
            var em = EntityManager;
            if (em.TryGetComponent<Ambulance>(e, out var a))
            {
                if (a.m_TargetPatient != Entity.Null) return a.m_TargetPatient;
                var viaNef = NefDispatchSystem.NefByPatient.FirstOrDefault(kv => kv.Value == e).Key;
                return viaNef != Entity.Null ? viaNef : HelicopterSystem.PatientOf(e);
            }
            var p = m_Responders.PatientOf(e);
            if (p == Entity.Null) p = HelicopterSystem.PatientOf(e); // doctor shuttle police car
            if (p != Entity.Null || !(em.HasComponent<PoliceCar>(e) || em.HasComponent<FireEngine>(e))
                || !em.TryGetComponent<Target>(e, out var t) || t.m_Target == Entity.Null) return p;
            // After a load ResponderDispatchSystem forgets its cars: match by call location instead.
            using var amb = m_Ambulances.ToEntityArray(Allocator.Temp);
            foreach (var v in amb)
            {
                var va = em.GetComponentData<Ambulance>(v);
                if (va.m_TargetLocation == t.m_Target && va.m_TargetPatient != Entity.Null) return va.m_TargetPatient;
            }
            return Entity.Null;
        }

        private static readonly Dictionary<string, string> StatusEn = new()
        {
            ["frei"] = "free", ["alarmiert"] = "alerted", ["Anfahrt"] = "en route", ["am Einsatzort"] = "on scene", ["Transport"] = "transporting",
            ["Rückfahrt"] = "returning", ["ausser Dienst"] = "out of service", ["Streife"] = "patrol", ["unterwegs"] = "on the move",
        };

        private string StatusOf(Entity e)
        {
            var s = RawStatusOf(e);
            return StatusEn.TryGetValue(s, out var en) ? Mod.T(s, en) : s;
        }

        private string RawStatusOf(Entity e)
        {
            var em = EntityManager;
            if (StationFleetSystem.Alerted(em, e)) return "alarmiert"; // volunteer station: crew not there yet
            if (ResponderDispatchSystem.Standby.Contains(e)) return ResponderDispatchSystem.HeldAt.ContainsKey(e) ? "am Einsatzort" : "Anfahrt";
            if (m_Responders.IsCordon(e)) return ResponderDispatchSystem.HeldAt.ContainsKey(e) ? Mod.T("Strassensperre", "Road block") : Mod.T("Anfahrt Sperre", "En route to road block");
            bool parked = em.HasComponent<ParkedCar>(e);
            if (em.TryGetComponent<Ambulance>(e, out var a)) return DispatchUISystem.Status(em, e, a, parked);
            if (em.TryGetComponent<PoliceCar>(e, out var p)) return DispatchUISystem.PoliceStatus(em, e, p, parked);
            return ResponderDispatchSystem.HeldAt.ContainsKey(e) ? "am Einsatzort" : "Anfahrt"; // fire engine
        }

        /// <summary>Burning building the selection belongs to: the building itself, or a police car / engine sent there.</summary>
        private Entity FireOf(Entity e)
        {
            var em = EntityManager;
            if (FireAlarmSystem.Scenes.ContainsKey(e)) return e;
            var b = m_Responders.FireOf(e);
            if (b != Entity.Null) return FireAlarmSystem.Scenes.ContainsKey(b) ? b : Entity.Null;
            return em.HasComponent<FireEngine>(e) && em.TryGetComponent<Target>(e, out var t) && FireAlarmSystem.Scenes.ContainsKey(t.m_Target) ? t.m_Target : Entity.Null;
        }

        private void UpdateFire(Entity building)
        {
            var em = EntityManager;
            var s = FireAlarmSystem.Scenes[building];
            var units = m_Responders.CarsAtFire(building).Where(em.Exists).ToList();
            using (var cars = m_Responders2.ToEntityArray(Allocator.Temp))
                foreach (var c in cars) if (!units.Contains(c) && em.HasComponent<FireEngine>(c) && em.GetComponentData<Target>(c).m_Target == building) units.Add(c);
            foreach (var e in s.Engines) if (!units.Contains(e) && em.Exists(e) && !em.HasComponent<Deleted>(e) && em.HasComponent<TripSource>(e)) units.Add(e); // fire watch
            // Ambulances/NEFs for patients from the fire: picked up at the building, or hurt by its fire and already outside.
            var fireEvent = em.TryGetComponent<Game.Events.OnFire>(building, out var onFire) ? onFire.m_Event : Entity.Null;
            using (var amb = m_Ambulances.ToEntityArray(Allocator.Temp))
                foreach (var a in amb)
                {
                    if (units.Contains(a)) continue;
                    var va = em.GetComponentData<Ambulance>(a);
                    if (va.m_TargetPatient == Entity.Null) continue;
                    bool fromFire = va.m_TargetLocation == building
                        || fireEvent != Entity.Null && em.TryGetComponent<Game.Citizens.HealthProblem>(va.m_TargetPatient, out var hp) && hp.m_Event == fireEvent;
                    if (fromFire) units.Add(a);
                }
            if (selectedEntity != building && !units.Contains(selectedEntity)) units.Add(selectedEntity);
            units = units.OrderBy(u => em.HasComponent<FireEngine>(u) ? 0 : em.HasComponent<Ambulance>(u) ? 1 : 2).ToList(); // engines, rescue, police

            int engines = units.Count(u => em.HasComponent<FireEngine>(u));
            int nefs = units.Count(u => NefDispatchSystem.IsNef(em, u));
            int rtws = units.Count(u => em.HasComponent<Ambulance>(u)) - nefs;
            int police = units.Count - engines - rtws - nefs;
            m_FireCode = s.Code?.ToString() ?? "";
            m_FireLevel = s.Code != null ? s.Code.Level.ToString()[0].ToString() : "";
            var lines = new List<string>
            {
                s.Code != null ? $"{s.Code.Level}: {s.Code.Complaint}" : "",
                s.Code?.Reason ?? "",
                s.Code != null ? Mod.T("Alarmiert: ", "Dispatched: ") + s.Code.UnitsText() : "",
                Mod.T("Gebäudebrand: ", "Building fire: ") + LevelName(s.Level) + Mod.T($", Alarmstufe {s.Alarm}", $", alarm {s.Alarm}", $", alarme {s.Alarm}", $", alarma {s.Alarm}"),
                Mod.T($"Im Einsatz: {engines} Löschfahrzeuge, {rtws} RTW, {nefs} NEF, {police} Polizei", $"Responding: {engines} engines, {rtws} AMB, {nefs} DOC, {police} police",
                    $"Engagés : {engines} engins incendie, {rtws} AMB, {nefs} SMUR, {police} police", $"En servicio: {engines} autobombas, {rtws} AMB, {nefs} SVA, {police} policía"),
            };
            if (s.Closed) lines.Add(Mod.T("Strasse gesperrt, Umleitung aktiv", "Street closed, detour active"));
            m_Info = string.Join("\n", lines.Where(l => l != ""));
            uint now = m_Sim.frameIndex;
            m_Phase = s.OutAt == 0 ? Mod.T("Brandbekämpfung", "Firefighting") : Mod.T("Nachlöscharbeiten / Brandwache", "Overhaul / fire watch");
            m_Bars.Clear();
            m_Bars.Add((Mod.T("Seit Alarmierung", "Since dispatch", "Depuis l'alerte", "Desde el aviso"), Min(FireAlarmSystem.FireFrames(now - s.Start)), math.saturate((float)(now - s.Start) / s.MinFrames)));
            m_List.Clear();
            foreach (var u in units) AddUnit(u);
        }

        private static string LevelName(FireAlarmSystem.Level l) => l switch
        {
            FireAlarmSystem.Level.Small => Mod.T("Einfamilienhaus / Kleinbau", "house / small building"),
            FireAlarmSystem.Level.Medium => Mod.T("Mehrfamilienhaus", "medium residential"),
            FireAlarmSystem.Level.Large => Mod.T("Hochhaus / Bürogebäude", "high-rise / office"),
            FireAlarmSystem.Level.Industrial => Mod.T("Industrie", "industrial"),
            _ => Mod.T("Spital / Schule", "hospital / school"),
        };

        private string m_FireCode, m_FireLevel;

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            var em = EntityManager;
            m_FireCode = null;
            m_Stats.Clear();
            var fire = FireOf(selectedEntity);
            if (fire != Entity.Null) { visible = true; UpdateFire(fire); return; }
            var patient = PatientOf(selectedEntity);
            visible = patient != Entity.Null;
            if (!visible) { IdleAmbulance(); return; }

            using var amb = m_Ambulances.ToEntityArray(Allocator.Temp);
            var units = amb.Where(v => em.GetComponentData<Ambulance>(v).m_TargetPatient == patient).ToList();
            m_Code = null;
            foreach (var v in units) if (m_Units.TryGetCode(v, out var c) && c != null) { m_Code = c; break; }
            visible = m_Code != null;
            if (!visible) { IdleAmbulance(); return; }

            if (NefDispatchSystem.NefByPatient.TryGetValue(patient, out var nef) && em.Exists(nef) && !units.Contains(nef)) units.Add(nef);
            // Rescue heli and its doctor shuttle from dispatch on, not only once landed.
            if (HelicopterSystem.HeliByPatient.TryGetValue(patient, out var heli) && em.Exists(heli) && !units.Contains(heli)) units.Add(heli);
            if (HelicopterSystem.ShuttleByPatient.TryGetValue(patient, out var shuttle) && em.Exists(shuttle) && !units.Contains(shuttle)) units.Add(shuttle);
            units.AddRange(m_Responders.CarsOf(patient).Where(em.Exists));
            // Police/fire heading to the same location (covers cars from before a load).
            var location = units.Select(v => em.TryGetComponent<Ambulance>(v, out var va) ? va.m_TargetLocation : Entity.Null).FirstOrDefault(l => l != Entity.Null);
            if (location != Entity.Null)
            {
                using var cars = m_Responders2.ToEntityArray(Allocator.Temp);
                foreach (var c in cars)
                    if (!units.Contains(c) && em.GetComponentData<Target>(c).m_Target == location
                        && !(em.TryGetComponent<PoliceCar>(c, out var pc) && (pc.m_State & PoliceCarFlags.Returning) != 0)) units.Add(c);
            }
            if (!units.Contains(selectedEntity)) units.Add(selectedEntity);

            var lines = new List<string>
            {
                $"{m_Code.Level}: {m_Code.Complaint}",
                m_Code.Reason,
            };
            if (m_Care.FoundOf(patient, out _) is AmpdsLevel found)
                lines.Add(Mod.T("Befund vor Ort: ", "Found on scene: ", "Constaté sur place : ", "Hallazgo en el lugar: ") + found);
            if (ResponderDispatchSystem.LockedDoor.Contains(patient)) lines.Add(Mod.T("Tür verschlossen", "Door locked"));
            m_Info = string.Join("\n", lines.Where(l => !string.IsNullOrEmpty(l)));

            Timeline(patient, units);

            m_List.Clear();
            foreach (var u in units) if (u != selectedEntity || !em.HasComponent<Ambulance>(u) || NefDispatchSystem.IsNef(em, u)) AddUnit(u); // the bars already are the selected ambulance
            AddFirstresponder(patient);
        }

        /// <summary>Row for the Firstresponder App volunteer on a living cardiac arrest, until transport. Gone too if the
        /// ambulance was there before them.</summary>
        private void AddFirstresponder(Entity patient)
        {
            var em = EntityManager;
            var helper = m_Care.HelperOf(patient);
            if (m_Code.Protocol != 9 || m_Code.Level < AmpdsLevel.Delta || !em.Exists(helper) || em.HasComponent<Deleted>(helper)
                || !m_Care.TryGetTimes(patient, out var dispatch, out var arrive, out _, out _, out var transport) || transport != 0
                || !em.TryGetComponent<Game.Citizens.HealthProblem>(patient, out var hp) || (hp.m_Flags & Game.Citizens.HealthProblemFlags.Dead) != 0) return;
            float cprAt = FirstresponderSystem.ArrivalMinutes * OnSceneCareSystem.FramesPerResponseMinute;
            if (arrive != 0 && arrive - dispatch < cprAt) return;
            bool walking = m_Sim.frameIndex - dispatch < cprAt;
            m_List.Add((helper, "Firstresponder", walking ? Mod.T("alarmiert", "alerted", "alerté", "alertado") : Mod.T("reanimiert", "doing CPR", "en réanimation", "haciendo RCP"),
                walking ? math.saturate((m_Sim.frameIndex - dispatch) / cprAt) : 1f, ""));
        }

        private void AddUnit(Entity u)
        {
            var (progress, _, minutes) = Travel.Of(EntityManager, u);
            m_List.Add((u, m_Units.CallsignOf(u), StatusOf(u), progress, minutes < 0 ? "" : $"~{minutes} min"));
        }

        /// <summary>The selected ambulance / doctor car without a call still shows its stats.</summary>
        private void IdleAmbulance()
        {
            visible = EntityManager.HasComponent<Ambulance>(selectedEntity);
            if (!visible) return;
            m_Code = null; m_Info = ""; m_Phase = StatusOf(selectedEntity); m_Bars.Clear(); m_List.Clear();
            VehicleStats(selectedEntity);
        }

        private void VehicleStats(Entity v)
        {
            var em = EntityManager;
            if (!em.HasComponent<Game.Vehicles.Vehicle>(v) && !em.HasComponent<Car>(v) && !em.HasComponent<Ambulance>(v)) return;
            m_Names ??= World.GetOrCreateSystemManaged<Game.UI.NameSystem>();
            if (em.TryGetComponent<Owner>(v, out var owner) && em.Exists(owner.m_Owner))
                m_Stats.Add((Mod.T("Wache", "Station", "Base", "Base"), m_Names.GetRenderedLabelName(owner.m_Owner)));
            float speed = em.TryGetComponent<Moving>(v, out var mv) ? math.length(mv.m_Velocity) * 3.6f : 0f;
            m_Stats.Add((Mod.T("Tempo", "Speed", "Vitesse", "Velocidad"), $"{speed:0} km/h"));
            var (_, metres, minutes) = Travel.Of(em, v);
            if (metres >= 0)
            {
                m_Stats.Add((Mod.T("Reststrecke", "Distance left", "Distance restante", "Distancia restante"), metres < 1000 ? $"{metres:0} m" : $"{metres / 1000f:0.0} km"));
                m_Stats.Add((Mod.T("Ankunft in", "Arrives in", "Arrivée dans", "Llega en"), $"~{minutes} min"));
            }
        }

        private Game.UI.NameSystem m_Names;
        /// <summary>"Transport to St. Mary · Trauma bay": hospital of the transporting unit and the ward that takes the patient.</summary>
        private string TransportPhase(List<Entity> units)
        {
            var em = EntityManager;
            foreach (var v in units)
            {
                if (!em.TryGetComponent(v, out Game.Vehicles.Ambulance a) || (a.m_State & Game.Vehicles.AmbulanceFlags.Transporting) == 0 || !em.HasComponent<Game.Common.Target>(v)) continue;
                var h = em.GetComponentData<Game.Common.Target>(v).m_Target;
                if (h == Entity.Null || !em.Exists(h)) continue;
                m_Names ??= World.GetOrCreateSystemManaged<Game.UI.NameSystem>();
                return Mod.T("Transport: ", "Transport: ", "Transport : ", "Traslado: ") + WardSystem.Destination(em, v, m_Names.GetRenderedLabelName(h), m_Units.TryGetCode(v, out var c) ? c : null);
            }
            return Mod.T("Transport ins Krankenhaus", "Transport to hospital");
        }

        private static string Min(uint frames) => $"{frames / OnSceneCareSystem.FramesPerGameMinute:0} min";

        // One bar per step: the way to the patient and the treatment, then only the way to the hospital.
        private void Timeline(Entity patient, List<Entity> units)
        {
            var em = EntityManager;
            uint now = m_Sim.frameIndex;
            uint care = m_Care.FoundOf(patient, out var frames) != null ? frames
                : (uint)(Mod.Setting.OnSceneMinutes * OnSceneCareSystem.FramesPerGameMinute);
            m_Bars.Clear();
            if (!m_Care.TryGetTimes(patient, out var dispatch, out var arrive, out _, out var start, out var transport)) { m_Phase = Mod.T("Anfahrt", "En route"); return; }
            if (transport != 0)
            {
                m_Phase = TransportPhase(units);
                var carrier = units.FirstOrDefault(v => em.TryGetComponent<Ambulance>(v, out var a) && (a.m_State & AmbulanceFlags.Transporting) != 0);
                AddArrival(Mod.T("Ankunft im Krankenhaus", "Arrival at hospital", "Arrivée à l'hôpital", "Llegada al hospital"), carrier, now - transport);
                return;
            }
            m_Phase = start != 0 ? Mod.T("Versorgung", "Treatment") : arrive != 0 ? Mod.T("Vor Ort, wartet auf NEF", "On scene, waiting for doctor") : Mod.T("Anfahrt", "En route");
            var arrival = Mod.T("Ankunft RTW", "Ambulance arrival", "Arrivée de l'ambulance", "Llegada de la ambulancia");
            // Same comparison as the wellbeing effect (OnSceneCareSystem.Outcome).
            float target = m_Care.TargetOf(patient);
            bool missed = ((arrive != 0 ? arrive : now) - dispatch) / OnSceneCareSystem.FramesPerResponseMinute > target;
            var verdict = missed ? Mod.T($"Ziel {target:0} min verfehlt", $"{target:0} min target missed", $"objectif {target:0} min dépassé", $"objetivo {target:0} min superado")
                : arrive != 0 ? Mod.T($"Ziel {target:0} min erreicht", $"{target:0} min target met", $"objectif {target:0} min atteint", $"objetivo {target:0} min cumplido")
                : Mod.T($"Ziel {target:0} min", $"target {target:0} min", $"objectif {target:0} min", $"objetivo {target:0} min");
            if (arrive != 0) m_Bars.Add((arrival, Mod.T("nach ", "after ", "après ", "tras ") + $"{(arrive - dispatch) / OnSceneCareSystem.FramesPerResponseMinute:0} min · " + verdict, 1f));
            else AddArrival(arrival, units.FirstOrDefault(v => em.HasComponent<Ambulance>(v) && !NefDispatchSystem.IsNef(em, v)), now - dispatch, verdict);
            if (care > 0) // no on-scene time set: nothing to wait for
                m_Bars.Add((Mod.T("Behandlung", "Treatment", "Soins", "Tratamiento"), start != 0 ? $"{math.min(now - start, care) / OnSceneCareSystem.FramesPerGameMinute:0} / {Min(care)}" : Min(care),
                    start != 0 ? math.saturate((float)(now - start) / care) : 0f));
        }

        /// <summary>Bar by time (elapsed of elapsed + remaining), so it is right even when the window opens halfway.</summary>
        private void AddArrival(string label, Entity unit, uint elapsed, string note = null)
        {
            int minutes = unit == Entity.Null ? -1 : Travel.Of(EntityManager, unit).minutes;
            float gone = elapsed / OnSceneCareSystem.FramesPerResponseMinute;
            var value = minutes < 0 ? "" : $"~{minutes} min";
            if (note != null) value = value == "" ? note : value + " · " + note;
            m_Bars.Add((label, value, minutes < 0 ? 0f : gone / (gone + minutes)));
        }

        protected override void OnProcess() { }

        public override void OnWriteProperties(IJsonWriter w)
        {
            w.PropertyName("code"); w.Write(m_FireCode ?? m_Code?.ToString() ?? "");
            w.PropertyName("level"); w.Write(m_FireCode != null ? m_FireLevel : m_Code != null ? m_Code.Level.ToString()[0].ToString() : "");
            w.PropertyName("info"); w.Write(m_Info ?? "");
            w.PropertyName("phase"); w.Write(m_Phase ?? "");
            w.PropertyName("bars"); w.ArrayBegin(m_Bars.Count);
            foreach (var b in m_Bars)
            {
                w.TypeBegin("ems.CallBar");
                w.PropertyName("label"); w.Write(b.label);
                w.PropertyName("value"); w.Write(b.value);
                w.PropertyName("progress"); w.Write(b.progress);
                w.TypeEnd();
            }
            w.ArrayEnd();
            w.PropertyName("stats"); w.ArrayBegin(m_Stats.Count);
            foreach (var st in m_Stats)
            {
                w.TypeBegin("ems.Stat");
                w.PropertyName("label"); w.Write(st.label);
                w.PropertyName("value"); w.Write(st.value);
                w.TypeEnd();
            }
            w.ArrayEnd();
            w.PropertyName("units"); w.ArrayBegin(m_List.Count);
            foreach (var u in m_List)
            {
                w.TypeBegin("ems.CallUnit");
                w.PropertyName("entity"); w.Write(u.e);
                w.PropertyName("callsign"); w.Write(u.callsign);
                w.PropertyName("status"); w.Write(u.status);
                w.PropertyName("self"); w.Write(u.e == selectedEntity);
                w.PropertyName("progress"); w.Write(u.progress);
                w.PropertyName("eta"); w.Write(u.eta);
                w.TypeEnd();
            }
            w.ArrayEnd();
        }
    }
}
