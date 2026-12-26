using Colossal.Entities;
using Game.Citizens;
using Game;
using Game.Common;
using Game.Pathfind;
using Game.Tools;
using Game.Objects;
using Game.Simulation;
using Game.Vehicles;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;

namespace RealisticEMS
{
    /// <summary>
    /// Vanilla lets a Returning ambulance take new calls (it is a dispatch source in HealthcarePathfindSetup and
    /// requests work itself in AmbulanceAISystem.RequestTargetIfNeeded). Marking it Disabled blocks both; ParkCar
    /// resets m_State when it arrives at its home depot, so it becomes available again only there.
    /// Also logs ambulance state changes for in-game testing.
    /// </summary>
    public partial class AmbulanceReturnSystem : GameSystemBase
    {
        private const AmbulanceFlags Mask = AmbulanceFlags.Returning | AmbulanceFlags.Dispatched | AmbulanceFlags.Transporting | AmbulanceFlags.Disabled;
        private EntityQuery m_Query;
        private HelicopterSystem m_Heli;
        private HospitalSelectionSystem m_Hospitals;
        private Dictionary<Entity, AmbulanceFlags> m_LastState = new Dictionary<Entity, AmbulanceFlags>();

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Heli = World.GetOrCreateSystemManaged<HelicopterSystem>();
            m_Hospitals = World.GetOrCreateSystemManaged<HospitalSelectionSystem>();
            m_Units = World.GetOrCreateSystemManaged<UnitNamingSystem>();
            // PathOwner = moving vehicle; parked ambulances lose it in ParkCar.
            m_Query = GetEntityQuery(ComponentType.ReadWrite<Ambulance>(), ComponentType.ReadOnly<PathOwner>(), ComponentType.ReadOnly<Owner>(), ComponentType.ReadOnly<Target>(),
                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            RequireForUpdate(m_Query);
        }

        private readonly Dictionary<Entity, int> m_Attempts = new Dictionary<Entity, int>();      // ambulance -> failed hospital searches this trip
        private readonly Dictionary<Entity, Entity> m_Borrowed = new Dictionary<Entity, Entity>(); // ambulance -> real owner while a hospital is borrowed
        private readonly HashSet<Entity> m_Redirected = new HashSet<Entity>(); // ward check done for this transport
        private readonly HashSet<Entity> m_HomeChecked = new HashSet<Entity>(); // same, after a failed search sent it back to its own hospital
        private UnitNamingSystem m_Units;

        private void Retarget(Entity e, Entity target) => VehicleOps.Retarget(EntityManager, e, target);

        /// <summary>
        /// Moves the vehicle to another owner's OwnedVehicle buffer too. Vanilla only removes a deleted vehicle from its
        /// current owner's buffer, so a stale entry left in the old one crashes that building's info panel.
        /// </summary>
        private void SetOwner(Entity e, Entity owner)
        {
            var em = EntityManager;
            var old = em.GetComponentData<Owner>(e).m_Owner;
            if (em.HasBuffer<OwnedVehicle>(old))
            {
                var b = em.GetBuffer<OwnedVehicle>(old);
                for (int i = b.Length - 1; i >= 0; i--) if (b[i].m_Vehicle == e) b.RemoveAt(i);
            }
            if (em.HasBuffer<OwnedVehicle>(owner)) em.GetBuffer<OwnedVehicle>(owner).Add(new OwnedVehicle(e));
            em.SetComponentData(e, new Owner(owner));
        }

        /// <summary>After delivering at a borrowed hospital: give the ambulance back to its depot.</summary>
        private void ReturnBorrowed()
        {
            var em = EntityManager;
            foreach (var e in new List<Entity>(m_Borrowed.Keys))
            {
                var home = m_Borrowed[e];
                if (!em.Exists(e) || em.HasComponent<Deleted>(e)) { m_Borrowed.Remove(e); continue; }
                if ((em.GetComponentData<Ambulance>(e).m_State & AmbulanceFlags.Transporting) != 0) continue; // still delivering
                m_Borrowed.Remove(e);
                if (!em.Exists(home)) // depot demolished: stays with the hospital that lent it; deleting a driving car crashes natively
                {
                    if (em.HasComponent<ParkedCar>(e)) em.AddComponent<Deleted>(e);
                    Log.Debug($"ambulance={e.Index} depot={home.Index} gone, staying with current owner");
                    continue;
                }
                SetOwner(e, home);
                if (em.HasComponent<ParkedCar>(e)) { em.AddComponent<Deleted>(e); continue; } // parked at the hospital: depot spawns a fresh one
                Retarget(e, home);
                Log.Debug($"ambulance={e.Index} patient delivered, returning to depot={home.Index}");
            }
        }

        /// <summary>
        /// Ambulances bringing a patient to this hospital. Only those already checked (or on the vanilla way home with
        /// one) count, so the first ones keep their place and two deciding in the same tick do not both turn away.
        /// </summary>
        private int OnTheWay(Entity hospital, Entity self, NativeArray<Entity> entities, NativeArray<Ambulance> ambulances)
        {
            int n = 0;
            for (int i = 0; i < entities.Length; i++)
            {
                var state = ambulances[i].m_State;
                var v = entities[i];
                if (v == self || (state & (AmbulanceFlags.Transporting | AmbulanceFlags.FindHospital)) != AmbulanceFlags.Transporting
                    || (state & AmbulanceFlags.Returning) == 0 && !m_Redirected.Contains(v)) continue;
                if (EntityManager.GetComponentData<Target>(v).m_Target == hospital && !EntityManager.HasComponent<Game.Vehicles.Helicopter>(v)) n++;
            }
            return n;
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            ReturnBorrowed();
            using var entities = m_Query.ToEntityArray(Allocator.Temp);
            var ambulances = m_Query.ToComponentDataArray<Ambulance>(Allocator.Temp);
            bool changed = false;
            bool log = Log.Enabled(LogLevel.Debug);
            var seen = log ? new Dictionary<Entity, AmbulanceFlags>(entities.Length) : null;

            for (int i = 0; i < ambulances.Length; i++)
            {
                var a = ambulances[i];
                // ponytail: HospitalAISystem may clear Disabled on its 256-frame tick; we re-set it the same frame,
                // leaving a one-frame window. Patch HospitalAction.SetDisabled if that ever shows up in testing.
                // Handed its patient to the rescue helicopter: unavailable until back at base, whatever the setting says.
                // Medical helicopters (rescue helicopter on): never pick up ordinary calls on the way home either.
                if ((Mod.Setting.AvailableOnlyAtDepot || HelicopterSystem.HandedOver.Contains(entities[i])
                     || EntityManager.HasComponent<Game.Vehicles.Helicopter>(entities[i]))
                    && (a.m_State & Mask) == AmbulanceFlags.Returning)
                {
                    a.m_State |= AmbulanceFlags.Disabled;
                    ambulances[i] = a;
                    changed = true;
                }
                // Heading home without a critical patient: no blue lights (vanilla only re-evaluates them on a new path).
                const AmbulanceFlags urgent = AmbulanceFlags.Transporting | AmbulanceFlags.Critical;
                if ((a.m_State & AmbulanceFlags.Returning) != 0 && (a.m_State & urgent) != urgent
                    && !ResponderDispatchSystem.HeldAt.ContainsKey(entities[i])) // fire standby: lights stay on while held
                    VehicleOps.Lights(EntityManager, entities[i], false);
                // On the way to a call: always with blue lights. Vanilla drops them on a new path once the request is gone.
                else if ((a.m_State & (AmbulanceFlags.Dispatched | AmbulanceFlags.Returning | AmbulanceFlags.Transporting | AmbulanceFlags.AtTarget)) == AmbulanceFlags.Dispatched
                    && EntityManager.HasComponent<Game.Objects.Moving>(entities[i]) && !OnSceneCareSystem.OnScene(EntityManager, entities[i])
                    && !CrewHoldSystem.Held.Contains(entities[i]) && !StationFleetSystem.Alerted(EntityManager, entities[i]))
                    VehicleOps.Lights(EntityManager, entities[i], true);
                // City of the call: read when the transport starts, the ambulance is still there. ponytail: not saved, after loading it is where the ambulance is
                if ((a.m_State & AmbulanceFlags.Transporting) == 0) m_CallCity.Remove(entities[i]);
                else if (!m_CallCity.ContainsKey(entities[i])) m_CallCity[entities[i]] = Cities.At(EntityManager, EntityManager.GetComponentData<Game.Objects.Transform>(entities[i]).m_Position);
                // Wards: a patient on the way to a hospital without the matching ward, or whose ward has used up its ambulance
                // share, goes to the nearest hospital that fits, by borrowing it as owner like attempt 2 below (vanilla delivers
                // there on "return home"). Wherever they end up, the patient is tagged as brought in by ambulance.
                // A failed hospital search sends the ambulance of a hospital back there ("return home"), whatever that hospital treats: checked once too.
                var phase = a.m_State & (AmbulanceFlags.Transporting | AmbulanceFlags.Returning | AmbulanceFlags.FindHospital);
                bool failedHome = phase == (AmbulanceFlags.Transporting | AmbulanceFlags.Returning) && EntityManager.HasBuffer<Game.Buildings.Patient>(EntityManager.GetComponentData<Owner>(entities[i]).m_Owner);
                if ((phase == AmbulanceFlags.Transporting || failedHome)
                    && !m_Borrowed.ContainsKey(entities[i]) && a.m_TargetPatient != Entity.Null && (failedHome ? m_HomeChecked : m_Redirected).Add(entities[i]))
                {
                    var patient = a.m_TargetPatient;
                    var wcode = m_Units.TryGetCode(entities[i], out var c) ? c : null;
                    var (injured, age) = WardSystem.PatientKind(EntityManager, patient);
                    var dest = EntityManager.GetComponentData<Target>(entities[i]).m_Target;
                    var from = EntityManager.GetComponentData<Game.Objects.Transform>(entities[i]).m_Position;
                    var to = Entity.Null; string why = null, need = null; // need: specialist ward this patient goes to
                    // Helicopters and doctor cars ignore cities. A special ward may be in another city, if none closer to the call's city has it.
                    var station = EntityManager.HasComponent<Game.Vehicles.Helicopter>(entities[i]) || NefDispatchSystem.IsNef(EntityManager, entities[i])
                        ? Entity.Null : EntityManager.GetComponentData<Owner>(entities[i]).m_Owner;
                    var callCity = m_CallCity[entities[i]];
                    int rank = Cities.HospitalRank(EntityManager, callCity, station, dest);
                    bool severe = wcode != null && wcode.Level >= AmpdsLevel.Delta;
                    bool wantsUni = severe && !WardSystem.IsUniversity(EntityManager, dest); // a university hospital with the same ward goes first
                    foreach (var ward in WardSystem.WardsFor(wcode, injured, age))
                    {
                        bool fits = WardSystem.WardFree(EntityManager, dest, ward) && !WardSystem.Refuses(EntityManager, dest, wcode, injured, age);
                        if (fits && rank == 0 && !wantsUni) { to = dest; need = ward; break; }
                        to = WardSystem.FindWardHospital(EntityManager, ward, wcode, injured, age, from, callCity, station);
                        int found = to == Entity.Null ? int.MaxValue : Cities.HospitalRank(EntityManager, callCity, station, to);
                        if (fits && (found > rank || found == rank && !(wantsUni && WardSystem.IsUniversity(EntityManager, to)))) to = dest; // nearest by road stays
                        if (to != Entity.Null) { why = need = ward; break; }
                    }
                    if (to == Entity.Null && WardSystem.Refuses(EntityManager, dest, wcode, injured, age))
                    {
                        to = WardSystem.FindWardHospital(EntityManager, null, wcode, injured, age, from, callCity, station); // none: stays with the original
                        why = "room (ambulance share used up)";
                    }
                    if (to == Entity.Null && rank > 0)
                    {
                        to = WardSystem.FindWardHospital(EntityManager, null, wcode, injured, age, from, callCity, station);
                        int better = to == Entity.Null ? rank : Cities.HospitalRank(EntityManager, callCity, station, to);
                        why = better == 0 ? "a hospital in the city of the call" : "a hospital its own city allows";
                        if (better >= rank) to = Entity.Null; // the nearest by road stays
                    }
                    // Every fitting hospital is full or closed: the nearest fitting one all the same, never one without a ward for this patient.
                    if (to == Entity.Null && !WardSystem.Suits(EntityManager, dest, wcode, patient))
                    {
                        to = HospitalSelectionSystem.FindNearestHospital(EntityManager, patient, from, callCity, station, wcode);
                        why = "a hospital that treats this (all of them are full)";
                        if (to != Entity.Null && !WardSystem.Suits(EntityManager, to, wcode, patient)) to = Entity.Null; // the city has none
                    }
                    // Too many ambulances on their way there already: the next one that has room. None: stays.
                    var goal = to != Entity.Null ? to : dest;
                    var self = entities[i];
                    bool Busy(Entity h) => OnTheWay(h, self, entities, ambulances) >= HospitalSelectionSystem.RoadLimit(EntityManager, h);
                    if (station != Entity.Null && Busy(goal)) // no station: helicopter or doctor car
                    {
                        var other = WardSystem.FindWardHospital(EntityManager, need, wcode, injured, age, from, callCity, station, Busy);
                        if (other != Entity.Null && Cities.HospitalRank(EntityManager, callCity, station, other) <= Cities.HospitalRank(EntityManager, callCity, station, goal))
                        { to = other; why = "a shorter queue"; }
                    }
                    if (to != Entity.Null && to != dest)
                    {
                        m_Borrowed[entities[i]] = EntityManager.GetComponentData<Owner>(entities[i]).m_Owner;
                        SetOwner(entities[i], to);
                        a.m_State |= AmbulanceFlags.Returning;
                        ambulances[i] = a; changed = true;
                        Retarget(entities[i], to);
                        Log.Info($"wards: ambulance={entities[i].Index} code {wcode} needs {why}, to hospital={to.Index} instead of {dest.Index}");
                        dest = to;
                    }
                    // Given on the way: nobody dies in a vehicle, so it counts from the first death roll in the hospital.
                    if (severe && WardSystem.IsUniversity(EntityManager, dest) && EntityManager.TryGetComponent(patient, out Game.Citizens.Citizen citizen))
                    {
                        citizen.m_Health = (byte)System.Math.Min(100, citizen.m_Health + WardSystem.UniversityHealth);
                        EntityManager.SetComponentData(patient, citizen);
                    }
                    int receiving = WardSystem.ReceivingWard(EntityManager, dest, wcode, injured, age);
                    if (receiving >= 0)
                    {
                        if (!EntityManager.HasComponent<ByAmbulance>(patient)) EntityManager.AddComponent<ByAmbulance>(patient);
                        EntityManager.SetComponentData(patient, new ByAmbulance { m_Hospital = dest, m_Ward = receiving });
                    }
                }
                if ((a.m_State & AmbulanceFlags.Transporting) == 0) { m_Redirected.Remove(entities[i]); m_HomeChecked.Remove(entities[i]); }
                // Hospital pathfind failed: vanilla brings the patient to the ambulance's own building (the depot,
                // which loops). Attempt 1: search again with the full-hospital filter suspended. Attempt 2: borrow the
                // nearest suitable hospital as owner, so vanilla's return-to-owner trip (with SpecialParking into the
                // ambulance bay, which a plain target does not get) delivers the patient there. Then give up.
                const AmbulanceFlags failed = AmbulanceFlags.Returning | AmbulanceFlags.Transporting;
                var ent = entities[i];
                if ((a.m_State & AmbulanceFlags.Transporting) == 0) m_Attempts.Remove(ent);
                else if ((a.m_State & failed) == failed && !m_Borrowed.ContainsKey(ent)
                         && !EntityManager.HasBuffer<Game.Buildings.Patient>(EntityManager.GetComponentData<Owner>(ent).m_Owner))
                {
                    // No road to any hospital (e.g. island): the rescue helicopter takes the patient, if one can come.
                    // Only queued here: spawning inside this loop would break CopyFromComponentDataArray below.
                    if (m_Heli.TryNoRouteHandover(ent, a.m_TargetPatient)) continue;
                    int attempt = m_Attempts.TryGetValue(ent, out var n) ? n + 1 : 1;
                    m_Attempts[ent] = attempt;
                    if (attempt == 1)
                    {
                        m_Hospitals.Suspend(256);
                        a.m_State = (a.m_State & ~AmbulanceFlags.Returning) | AmbulanceFlags.FindHospital;
                        ambulances[i] = a;
                        changed = true;
                        // Keep the (valid) current target: AmbulanceAISystem aborts on a null target before the new
                        // hospital path arrives. FindHospital makes the next path search a hospital search anyway.
                        Retarget(ent, EntityManager.GetComponentData<Target>(ent).m_Target);
                        Log.Debug($"ambulance={ent.Index} hospital search failed, retrying without full-hospital filter");
                    }
                    else if (attempt == 2)
                    {
                        var from = EntityManager.GetComponentData<Game.Objects.Transform>(ent).m_Position;
                        var hospital = HospitalSelectionSystem.FindNearestHospital(EntityManager, a.m_TargetPatient, from, m_CallCity[ent], EntityManager.GetComponentData<Owner>(ent).m_Owner, m_Units.TryGetCode(ent, out var callCode) ? callCode : null);
                        if (hospital != Entity.Null)
                        {
                            m_Borrowed[ent] = EntityManager.GetComponentData<Owner>(ent).m_Owner;
                            SetOwner(ent, hospital);
                            Retarget(ent, hospital); // stays Returning|Transporting: vanilla "return home" = deliver here
                            Log.Debug($"ambulance={ent.Index} pathfind found no hospital, delivering to hospital={hospital.Index} as temporary home");
                        }
                        else Log.Warn($"ambulance={ent.Index} no hospital in the city can treat patient={a.m_TargetPatient.Index}");
                    }
                    // attempt >= 3: give up, vanilla takes over (logged once above)
                }
                if (log)
                {
                    var e = entities[i];
                    // Held ambulances flicker AtTarget every tick (CrewHoldSystem): leave it out of the log.
                    var state = CrewHoldSystem.Held.Contains(e) ? a.m_State & ~AmbulanceFlags.AtTarget : a.m_State;
                    seen[e] = state;
                    if (!m_LastState.TryGetValue(e, out var prev) || prev != state)
                    {
                        Log.Debug($"ambulance={e.Index} state {prev} -> {state} depot={EntityManager.GetComponentData<Owner>(e).m_Owner.Index}" +
                                     $" target={EntityManager.GetComponentData<Target>(e).m_Target.Index} patient={a.m_TargetPatient.Index}");
                        const AmbulanceFlags busy = AmbulanceFlags.Dispatched | AmbulanceFlags.Transporting;
                        if ((prev & AmbulanceFlags.Dispatched) != 0 && (state & busy) == 0 && m_LastCall.TryGetValue(e, out var call) && !NefDispatchSystem.IsNef(EntityManager, e))
                            LogLostCall(e, call.patient, call.target);
                    }
                    if ((a.m_State & AmbulanceFlags.Dispatched) != 0 && a.m_TargetPatient != Entity.Null)
                        m_LastCall[e] = (a.m_TargetPatient, EntityManager.GetComponentData<Target>(e).m_Target);
                    else if ((a.m_State & AmbulanceFlags.Transporting) != 0) m_LastCall.Remove(e);
                }
            }
            // By entity, not CopyFromComponentDataArray: Lights adds a component, which reorders the query and gave ambulances each other's state.
            if (changed) for (int i = 0; i < ambulances.Length; i++) EntityManager.SetComponentData(entities[i], ambulances[i]);
            if (log)
            {
                foreach (var kv in m_LastState) if (!seen.ContainsKey(kv.Key)) LogVanished(kv.Key, kv.Value);
                m_LastState = seen;
            }
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            m_Attempts.Clear(); m_Borrowed.Clear(); m_Redirected.Clear(); m_HomeChecked.Clear(); m_CallCity.Clear(); m_LastCall.Clear(); m_LastState.Clear();
        }

        private readonly Dictionary<Entity, Entity> m_CallCity = new Dictionary<Entity, Entity>(); // transporting ambulance -> city of its call
        private readonly Dictionary<Entity, (Entity patient, Entity target)> m_LastCall = new Dictionary<Entity, (Entity, Entity)>(); // last call while Dispatched

        private static string OwnerKind(EntityManager em, Entity owner) =>
            em.HasComponent<Game.Buildings.FireStation>(owner) ? "Feuerwache" : em.HasBuffer<Game.Buildings.Patient>(owner) ? "Spital" : "Wache";

        /// <summary>
        /// Diagnostic: an ambulance gave up a call without the patient. Vanilla LoadPatients/ReturnToDepot do that when
        /// the dispatch is gone, the request changed, RequireTransport is cleared, the patient is not in the target
        /// building, the path failed or the vehicle got Disabled. Logs all of them at once.
        /// </summary>
        private void LogLostCall(Entity e, Entity patient, Entity target)
        {
            var em = EntityManager;
            var owner = em.GetComponentData<Owner>(e).m_Owner;
            float dist = em.HasComponent<Game.Objects.Transform>(target) ? Unity.Mathematics.math.distance(
                em.GetComponentData<Game.Objects.Transform>(target).m_Position, em.GetComponentData<Game.Objects.Transform>(e).m_Position) : -1f;
            World.GetExistingSystemManaged<OnSceneCareSystem>().TryGetTimes(patient, out _, out uint arrive, out _, out _, out _);
            int dispatches = em.HasBuffer<ServiceDispatch>(e) ? em.GetBuffer<ServiceDispatch>(e).Length : -1;
            string hp = "kein HealthProblem";
            if (em.HasComponent<Game.Citizens.HealthProblem>(patient))
            {
                var h = em.GetComponentData<Game.Citizens.HealthProblem>(patient);
                hp = $"health={h.m_Flags} request={h.m_HealthcareRequest.Index} request_exists={em.Exists(h.m_HealthcareRequest)}";
            }
            var building = em.HasComponent<Game.Citizens.CurrentBuilding>(patient) ? em.GetComponentData<Game.Citizens.CurrentBuilding>(patient).m_CurrentBuilding : Entity.Null;
            var transport = em.HasComponent<Game.Citizens.CurrentTransport>(patient) ? em.GetComponentData<Game.Citizens.CurrentTransport>(patient).m_CurrentTransport : Entity.Null;
            Log.Warn($"call lost ambulance={e.Index} owner={OwnerKind(em, owner)}:{owner.Index} patient={patient.Index} target={target.Index} distance={dist:0}m " +
                         $"was_on_scene={arrive != 0} dispatches={dispatches} {hp} in_target_building={building == target} building={building.Index} transport={transport.Index} " +
                         $"path={em.GetComponentData<PathOwner>(e).m_State} state={em.GetComponentData<Ambulance>(e).m_State}");
        }

        /// <summary>Diagnostic: an ambulance left the moving-vehicle query (deleted, parked or not spawned yet).</summary>
        private void LogVanished(Entity e, AmbulanceFlags last)
        {
            var em = EntityManager;
            bool hadCall = m_LastCall.TryGetValue(e, out var call);
            m_LastCall.Remove(e);
            if (!hadCall && (last & AmbulanceFlags.Dispatched) == 0) return; // normal return to the depot
            string how = !em.Exists(e) ? "gone" : em.HasComponent<Deleted>(e) ? "deleted" : em.HasComponent<ParkedCar>(e) ? "parked"
                : em.HasComponent<TripSource>(e) || em.HasComponent<Unspawned>(e) ? "not_spawned" : "other";
            string owner = em.Exists(e) && em.HasComponent<Owner>(e) ? $"{OwnerKind(em, em.GetComponentData<Owner>(e).m_Owner)} {em.GetComponentData<Owner>(e).m_Owner.Index}" : "?";
            Log.Warn($"vehicle vanished ambulance={e.Index} owner={owner} last_state={last} patient={call.patient.Index} reason={how}");
        }
    }
}
