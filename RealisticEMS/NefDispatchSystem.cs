using Colossal.Entities;
using Game;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Objects;
using Game.Pathfind;
using Game.Prefabs;
using Game.Rendering;
using Game.Simulation;
using Game.Tools;
using Game.Vehicles;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using Ambulance = Game.Vehicles.Ambulance;
using Hospital = Game.Buildings.Hospital;
using Random = Unity.Mathematics.Random;
using Transform = Game.Objects.Transform;
using Color = UnityEngine.Color;

namespace RealisticEMS
{
    /// <summary>
    /// Experimental: dispatches emergency doctor cars (NEF) from hospitals.
    ///  - Sent with the ambulance when the call's code lists NEF (Einsatzcodes), or called in by the ambulance on
    ///    scene with a level-based chance.
    ///  - Drives with lights (AmbulanceFlags.Critical makes vanilla set CarFlags.Emergency), waits on scene while the
    ///    patient is there (it carries the patient's request as ServiceDispatch, so vanilla LoadPatients waits) and
    ///    leaves on its own once the patient has boarded the ambulance. OnSceneCareSystem holds the ambulance.
    ///  - Escort: when the ambulance leaves for hospital, the NEF follows to the same hospital if the patient is critical or gets a resus bed, else a roll decides.
    ///  - Never parks: on arrival home it is deleted (a parked NEF would be used by HospitalAISystem as an ambulance).
    /// </summary>
    public partial class NefDispatchSystem : GameSystemBase
    {
        private EntityQuery m_Ambulances, m_Hospitals;
        private UnitNamingSystem m_Units;
        private HelicopterSystem m_Heli;
        private ResponderDispatchSystem m_Responders;
        private RoadReachSystem m_Reach;
        private Random m_Random = new Random(0x5EF1);

        private class Mission { public Entity Patient, Location, Hospital; public bool Escorting; public int Frames; public Entity Escorted; public (int own, int lead) Shared; }
        private readonly Dictionary<Entity, Mission> m_Missions = new Dictionary<Entity, Mission>(); // nef -> mission
        private readonly Dictionary<Entity, (Entity location, int frames)> m_Pending = new Dictionary<Entity, (Entity, int)>(); // patient -> wait
        private readonly HashSet<Entity> m_Handled = new HashSet<Entity>(); // patients already decided (sent or rolled)
        private readonly Dictionary<Entity, uint> m_NoStart = new Dictionary<Entity, uint>(); // hospital whose NEF could not leave (no route, jam) -> frame it is tried again
        private const uint NoStartFrames = (uint)(180 * OnSceneCareSystem.FramesPerGameMinute);
        private SimulationSystem m_Sim;

        public override int GetUpdateInterval(SystemUpdatePhase phase) => 16;

        public static bool IsNef(EntityManager em, Entity vehicle) =>
            NefDispatchSystem.Prefab != Entity.Null && em.HasComponent<PrefabRef>(vehicle) && em.GetComponentData<PrefabRef>(vehicle).m_Prefab == Prefab;

        private static Entity Prefab => NefPrefabSystem.NefPrefab;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Sim = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_Units = World.GetOrCreateSystemManaged<UnitNamingSystem>();
            m_Heli = World.GetOrCreateSystemManaged<HelicopterSystem>();
            m_Responders = World.GetOrCreateSystemManaged<ResponderDispatchSystem>();
            m_Reach = World.GetOrCreateSystemManaged<RoadReachSystem>();
            m_Ambulances = GetEntityQuery(ComponentType.ReadOnly<Ambulance>(), ComponentType.ReadOnly<Owner>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Hospitals = GetEntityQuery(ComponentType.ReadOnly<Hospital>(), ComponentType.ReadOnly<Transform>(), // hospitals, and fire stations in NEF mode

                ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            m_Missions.Clear(); m_Pending.Clear(); m_Handled.Clear(); m_NoStart.Clear(); NefByPatient.Clear(); Partner.Clear();
            m_Restore = true;
        }

        private bool m_Restore;

        /// <summary>
        /// After a load: missions are not saved, but each NEF still carries its patient and call location, so the
        /// mission is rebuilt from it (instead of a second NEF being requested for the same call).
        /// </summary>
        private void RestoreMissions(NativeArray<Entity> vehicles)
        {
            var em = EntityManager;
            foreach (var v in vehicles)
            {
                if (!IsNef(em, v) || em.HasComponent<ParkedCar>(v)) continue;
                var a = em.GetComponentData<Ambulance>(v);
                if (a.m_TargetPatient == Entity.Null || !em.Exists(a.m_TargetPatient)) continue;
                m_Missions[v] = new Mission { Patient = a.m_TargetPatient, Location = a.m_TargetLocation, Hospital = em.GetComponentData<Owner>(v).m_Owner };
                m_Handled.Add(a.m_TargetPatient);
                Log.Debug($"nef={v.Index} mission restored after load patient={a.m_TargetPatient.Index}");
            }
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            if (!Mod.Setting.EnableNef || Prefab == Entity.Null) { NefByPatient.Clear(); Partner.Clear(); m_Pending.Clear(); RetireNefs(); return; }
            var em = EntityManager;
            using var vehicles = m_Ambulances.ToEntityArray(Allocator.Temp);
            if (m_Restore) { m_Restore = false; RestoreMissions(vehicles); }

            var rtwByPatient = new Dictionary<Entity, Entity>();
            var nefs = new List<Entity>();
            foreach (var v in vehicles)
            {
                if (IsNef(em, v)) { nefs.Add(v); continue; }
                var a = em.GetComponentData<Ambulance>(v);
                if (a.m_TargetPatient == Entity.Null) continue;
                rtwByPatient[a.m_TargetPatient] = v;
                if (m_Handled.Contains(a.m_TargetPatient) || HelicopterSystem.HeliPatients.Contains(a.m_TargetPatient)
                    || StationFleetSystem.IsNaw(em, v) // doctor already on board
                    || !m_Units.TryGetCode(v, out var code) || code == null) continue;

                if (code.Nef > 0)
                {
                    // The rescue helicopter goes instead when it is faster (HelicopterSystem decides).
                    // Rural (heli faster): the heli instead of the NEF. Otherwise the NEF, and for critical patients the heli as backup.
                    if (m_Heli.TryDispatchDoctor(a.m_TargetPatient, a.m_TargetLocation, code, $"Code {code} verlangt Notarzt, RTH schneller")) m_Handled.Add(a.m_TargetPatient);
                    else { Request(a.m_TargetPatient, a.m_TargetLocation, $"code {code} requires doctor car"); m_Heli.TryDispatchStandby(a.m_TargetPatient, a.m_TargetLocation, code); }
                }
                else if (OnSceneCareSystem.OnScene(em, v)) // not AtTarget: the on-scene hold clears it
                {
                    m_Handled.Add(a.m_TargetPatient); // one roll per patient
                    bool resus = WardSystem.ResusAwaits(em, code, a.m_TargetPatient, em.GetComponentData<Transform>(v).m_Position, em.GetComponentData<Owner>(v).m_Owner);
                    if ((resus || m_Random.NextFloat() < CallInChance(code.Level) * (WardSystem.HasSkill("tele") ? 0.9f : 1f)) // resus bed: always; telemedicine skill: -10% doctor call-ins
                        && !m_Heli.TryDispatchDoctor(a.m_TargetPatient, a.m_TargetLocation, code, $"{m_Units.CallsignOf(v)} requested doctor, heli faster"))
                        { Request(a.m_TargetPatient, a.m_TargetLocation, $"{m_Units.CallsignOf(v)} requested doctor car (code {code})"); m_Heli.TryDispatchStandby(a.m_TargetPatient, a.m_TargetLocation, code); }
                }
            }

            foreach (var nef in nefs) UpdateNef(nef, rtwByPatient);

            foreach (var kv in m_Missions)
                if (!kv.Value.Escorting && rtwByPatient.TryGetValue(kv.Value.Patient, out var rtw)) MaybeEscort(kv.Key, kv.Value, rtw);

            Partner.Clear();
            foreach (var kv in m_Missions) if (kv.Value.Escorted != Entity.Null) Follow(kv.Key, kv.Value);

            AssignPending();
            m_Handled.RemoveWhere(p => !rtwByPatient.ContainsKey(p) && !em.HasComponent<HealthProblem>(p)); // cured: the next emergency is a new case
            foreach (var gone in new List<Entity>(m_Missions.Keys)) if (!em.Exists(gone) || em.HasComponent<Deleted>(gone)) m_Missions.Remove(gone);

            NefByPatient.Clear();
            foreach (var p in m_Pending.Keys) NefByPatient[p] = Entity.Null;
            foreach (var kv in m_Missions) NefByPatient[kv.Value.Patient] = kv.Key;
        }

        /// <summary>Setting switched off with NEFs still out: they finish their call, but never serve as ordinary ambulances (see class summary).</summary>
        private void RetireNefs()
        {
            if (Prefab == Entity.Null) return;
            var em = EntityManager;
            using var vehicles = m_Ambulances.ToEntityArray(Allocator.Temp);
            foreach (var v in vehicles)
            {
                if (!IsNef(em, v)) continue;
                if (em.HasComponent<ParkedCar>(v)) { em.AddComponent<Deleted>(v); m_Missions.Remove(v); continue; }
                var a = em.GetComponentData<Ambulance>(v);
                if ((a.m_State & (AmbulanceFlags.Returning | AmbulanceFlags.Disabled)) != AmbulanceFlags.Returning) continue;
                a.m_State |= AmbulanceFlags.Disabled;
                em.SetComponentData(v, a);
            }
        }

        /// <summary>Patients with an NEF (Entity.Null = requested, not yet on the way). Read by OnSceneCareSystem.</summary>
        public static readonly Dictionary<Entity, Entity> NefByPatient = new Dictionary<Entity, Entity>();

        // ponytail: fixed chances; move to settings if players want to tune them.
        public static float CallInChance(AmpdsLevel l) => l == AmpdsLevel.Echo ? 1f : l == AmpdsLevel.Delta ? 0.3f : l == AmpdsLevel.Charlie ? 0.1f : 0.02f;
        private static float EscortChance(AmpdsLevel l) => l == AmpdsLevel.Echo ? 0.8f : l == AmpdsLevel.Delta ? 0.5f : l == AmpdsLevel.Charlie ? 0.15f : 0f;

        private void Request(Entity patient, Entity location, string why)
        {
            m_Handled.Add(patient);
            if (location == Entity.Null || m_Pending.ContainsKey(patient)) return;
            m_Pending[patient] = (location, 0);
            Log.Debug($"doctor car requested patient={patient.Index}: {why}");
        }

        private void AssignPending()
        {
            var em = EntityManager;
            foreach (var patient in new List<Entity>(m_Pending.Keys))
            {
                var (location, frames) = m_Pending[patient];
                bool stillNeeded = em.Exists(patient) && em.HasComponent<HealthProblem>(patient)
                    && (em.GetComponentData<HealthProblem>(patient).m_Flags & HealthProblemFlags.Dead) == 0 && em.Exists(location);
                if (!stillNeeded || frames > 3600) { m_Pending.Remove(patient); continue; }
                // Burning building with an NEF on standby: that one comes, none from a hospital.
                if (FireAlarmSystem.Scenes.ContainsKey(location) && m_Responders.ReserveStandby(location, patient, true)) { m_Pending.Remove(patient); continue; }
                var hospital = FindHospitalWithFreeNef(location);
                if (hospital == Entity.Null) { m_Pending[patient] = (location, frames + 16); continue; } // stays open
                m_Pending.Remove(patient);
                Spawn(hospital, patient, location);
            }
        }

        private Entity FindHospitalWithFreeNef(Entity location)
        {
            var em = EntityManager;
            if (!em.HasComponent<Transform>(location)) return Entity.Null;
            float3 at = em.GetComponentData<Transform>(location).m_Position;
            var busy = new Dictionary<Entity, int>();
            foreach (var m in m_Missions.Values) busy[m.Hospital] = (busy.TryGetValue(m.Hospital, out var n) ? n : 0) + 1;
            using var hospitals = m_Hospitals.ToEntityArray(Allocator.Temp);
            Entity best = Entity.Null; float bestDist = float.MaxValue;
            foreach (var h in hospitals)
            {
                var prefab = em.GetComponentData<PrefabRef>(h).m_Prefab;
                // Map-edge outside connections have a Hospital too, but an NEF spawned on their node never finds a route.
                if (m_NoStart.TryGetValue(h, out uint until) && m_Sim.frameIndex < until || HospitalSelectionSystem.IsOutside(em, h) || !em.HasComponent<HospitalData>(prefab)) continue;
                if (!m_Reach.Connected(h, location)) continue; // across the water: never by road
                var data = em.GetComponentData<HospitalData>(prefab);
                bool fireNef = em.HasComponent<Game.Buildings.FireStation>(h) && StationFleetSystem.Mode(em, h) == 2;
                if (!fireNef && (!em.HasComponent<Patient>(h) || data.m_PatientCapacity <= 0 || data.m_AmbulanceCapacity <= 0)) continue; // only hospitals that send vehicles out
                if ((busy.TryGetValue(h, out var used) ? used : 0) >= (fireNef ? 1 : StationFleetSystem.NefLimit(em, h))) continue;
                // ponytail: straight-line distance; the route itself is vanilla pathfinding.
                float d = math.distance(at, em.GetComponentData<Transform>(h).m_Position);
                if (d < bestDist) { bestDist = d; best = h; }
            }
            return best;
        }

        /// <summary>A fire standby NEF (ResponderDispatchSystem.HandOver) becomes a normal mission for <paramref name="patient"/>.</summary>
        public void AdoptStandby(Entity nef, Entity patient, Entity location, bool held)
        {
            var em = EntityManager;
            var a = em.GetComponentData<Ambulance>(nef);
            a.m_TargetPatient = patient; a.m_TargetLocation = location;
            a.m_State = (a.m_State & ~(AmbulanceFlags.Returning | AmbulanceFlags.AtTarget | AmbulanceFlags.Disabled | AmbulanceFlags.Transporting)) | AmbulanceFlags.Dispatched | AmbulanceFlags.Critical;
            em.SetComponentData(nef, a);
            var dispatches = em.GetBuffer<ServiceDispatch>(nef);
            dispatches.Clear();
            var request = em.GetComponentData<HealthProblem>(patient).m_HealthcareRequest;
            if (request != Entity.Null) dispatches.Add(new ServiceDispatch(request)); // see Spawn: vanilla then waits on scene
            Retarget(nef, location);
            if (held) ResponderDispatchSystem.ReleaseVehicle(em, nef);
            m_Missions[nef] = new Mission { Patient = patient, Location = location, Hospital = em.GetComponentData<Owner>(nef).m_Owner };
            Log.Info($"nef={nef.Index} on standby takes patient={patient.Index} at fire={location.Index}");
        }

        /// <summary>Fire standby NEF (no patient) to <paramref name="location"/>, from the nearest hospital with a free one. Null if none.</summary>
        public Entity SpawnStandby(Entity location)
        {
            if (!Mod.Setting.EnableNef || Prefab == Entity.Null) return Entity.Null;
            var hospital = FindHospitalWithFreeNef(location);
            return hospital == Entity.Null ? Entity.Null : Spawn(hospital, Entity.Null, location);
        }

        private Entity Spawn(Entity hospital, Entity patient, Entity location)
        {
            var em = EntityManager;
            var e = VehicleOps.Spawn(em, Prefab, hospital, location, ref m_Random);
            em.SetComponentData(e, new Ambulance(patient, location, AmbulanceFlags.Dispatched | AmbulanceFlags.Critical));
            // The patient's own request: vanilla LoadPatients then waits on scene while the patient is there and has not
            // boarded another vehicle (without a dispatch it returns home on arrival). Residents only walk to the
            // vehicle that handles their request, so they never board the NEF.
            if (patient == Entity.Null) { ApplyColors(e); Log.Debug($"nef={e.Index} standby hospital={hospital.Index} to={location.Index}"); return e; }
            var request = em.GetComponentData<HealthProblem>(patient).m_HealthcareRequest;
            if (request != Entity.Null) em.GetBuffer<ServiceDispatch>(e).Add(new ServiceDispatch(request));
            m_Missions[e] = new Mission { Patient = patient, Location = location, Hospital = hospital };
            Log.Debug($"nef={e.Index} dispatched hospital={hospital.Index} patient={patient.Index}");
            return e;
        }

        private void UpdateNef(Entity nef, Dictionary<Entity, Entity> rtwByPatient)
        {
            var em = EntityManager;
            if (em.HasComponent<ParkedCar>(nef)) { em.AddComponent<Deleted>(nef); return; } // never parks, see class summary
            if (ResponderDispatchSystem.Standby.Contains(nef)) { ApplyColors(nef); return; } // fire standby: ResponderDispatchSystem owns it
            var a = em.GetComponentData<Ambulance>(nef);
            var before = a.m_State;
            m_Missions.TryGetValue(nef, out var mission);
            if (mission != null) mission.Frames += 16;

            bool noRoute = (a.m_State & AmbulanceFlags.Returning) != 0 && mission != null && mission.Frames <= 64
                && rtwByPatient.TryGetValue(mission.Patient, out var waitingRtw) && em.Exists(waitingRtw)
                && (em.GetComponentData<Ambulance>(waitingRtw).m_State & (AmbulanceFlags.Transporting | AmbulanceFlags.Returning)) == 0;
            if (noRoute || (mission != null && (a.m_State & AmbulanceFlags.Dispatched) != 0 && StuckAtStart(nef, mission)))
            {
                // Sent home right after spawning (vanilla found no route), or frozen in its bay at the hospital
                // (still on the parking lane, no navigation lanes): use another hospital.
                m_NoStart[mission.Hospital] = m_Sim.frameIndex + NoStartFrames;
                m_Missions.Remove(nef);
                if (!m_Pending.ContainsKey(mission.Patient)) m_Pending[mission.Patient] = (mission.Location, 0);
                if (em.HasComponent<ParkedCar>(nef)) em.AddComponent<Deleted>(nef);
                else { SendHome(nef, ref a, "cannot start"); a.m_State |= AmbulanceFlags.Disabled; em.SetComponentData(nef, a); } // parks, then line 1 of UpdateNef deletes it
                Log.Warn($"nef={nef.Index} cannot leave hospital={mission.Hospital.Index} ({(noRoute ? "no route" : "stuck in bay")}), trying another hospital");
                return;
            }
            if ((a.m_State & AmbulanceFlags.Returning) != 0)
            {
                // Home without lights, and never usable as a regular ambulance on the way.
                a.m_State = (a.m_State & ~AmbulanceFlags.Critical) | AmbulanceFlags.Disabled;
                // Vanilla sends the NEF home in the tick the patient boards; the ambulance gets its hospital a tick
                // later. Keep the mission until MaybeEscort has decided.
                if (mission == null || mission.Escorting || !rtwByPatient.ContainsKey(mission.Patient)) m_Missions.Remove(nef);
            }
            else
            {
                a.m_State &= ~AmbulanceFlags.Disabled; // HospitalAISystem may disable it when the hospital is "over capacity"
                bool dead = mission != null && em.HasComponent<HealthProblem>(mission.Patient)
                    && (em.GetComponentData<HealthProblem>(mission.Patient).m_Flags & HealthProblemFlags.Dead) != 0;
                bool busy = (a.m_State & (AmbulanceFlags.Dispatched | AmbulanceFlags.Transporting)) != 0;
                // No mission (e.g. NEF from a save; missions are not saved): vanilla would keep dispatching it and we
                // would keep sending it home every tick. It is never a regular ambulance, so remove it.
                if (mission == null) { SendHome(nef, ref a, "no mission (from save)"); a.m_State |= AmbulanceFlags.Disabled; em.SetComponentData(nef, a); return; } // deleted once parked
                // Safety net for a stuck NEF; the normal end is vanilla's "patient gone".
                int timeout = (int)((Mod.Setting.NefMaxWaitMinutes + Mod.Setting.OnSceneMinutes * Ampds.MaxCareFactor + 120) * OnSceneCareSystem.FramesPerGameMinute);
                if (mission == null || dead || mission.Frames > timeout) SendHome(nef, ref a, dead ? "patient died" : mission == null ? "mission over" : "timeout");
            }
            if (a.m_State != before) em.SetComponentData(nef, a);
            ApplyColors(nef);
        }

        /// <summary>
        /// Seen in logs: an NEF sometimes never leaves its hospital bay. It stays on the parking lane with no navigation
        /// lanes and no blocker. Counts after ~20 s, only near its own hospital (an NEF waiting on scene looks the same).
        /// </summary>
        private bool StuckAtStart(Entity nef, Mission m)
        {
            var em = EntityManager;
            if (m.Frames < 1200 || !em.HasComponent<CarCurrentLane>(nef) || !em.HasComponent<Transform>(m.Hospital)) return false;
            if ((em.GetComponentData<CarCurrentLane>(nef).m_LaneFlags & Game.Vehicles.CarLaneFlags.ParkingSpace) == 0) return false;
            if (em.HasBuffer<CarNavigationLane>(nef) && em.GetBuffer<CarNavigationLane>(nef).Length > 0) return false;
            if (em.HasComponent<Moving>(nef) && math.length(em.GetComponentData<Moving>(nef).m_Velocity) > 0.5f) return false;
            return math.distance(em.GetComponentData<Transform>(nef).m_Position, em.GetComponentData<Transform>(m.Hospital).m_Position) < 200f;
        }

        /// <summary>When the ambulance leaves for hospital: the doctor follows to the same hospital if the patient is critical or gets a resus bed, else a roll decides.</summary>
        private void MaybeEscort(Entity nef, Mission m, Entity rtw)
        {
            var em = EntityManager;
            // Either vehicle can be destroyed between the lookup and here (despawned, deleted by the player).
            if (!em.Exists(nef) || !em.Exists(rtw) || !em.HasComponent<Ambulance>(nef) || !em.HasComponent<Ambulance>(rtw) || !em.HasComponent<Target>(rtw)) return;
            var a = em.GetComponentData<Ambulance>(rtw);
            if ((a.m_State & AmbulanceFlags.Transporting) == 0 || (a.m_State & AmbulanceFlags.FindHospital) != 0) return;
            var hospital = em.GetComponentData<Target>(rtw).m_Target;
            if (hospital == Entity.Null) return;
            m.Escorting = true; // decided once
            if (m_Heli.IsHandingOver(rtw)) { Log.Debug($"nef={nef.Index} free, patient flies with heli"); return; }
            bool critical = (a.m_State & AmbulanceFlags.Critical) != 0;
            var level = m_Units.TryGetCode(rtw, out var code) && code != null ? code.Level : AmpdsLevel.Alpha;
            bool resus = WardSystem.ResusAt(em, hospital, code, a.m_TargetPatient);
            if (!critical && !resus && m_Random.NextFloat() >= EscortChance(level))
            {
                Log.Debug($"nef={nef.Index} doctor not needed, free once ambulance leaves"); // vanilla sends it home once the patient is gone
                return;
            }
            m.Escorted = rtw;
            var n = em.GetComponentData<Ambulance>(nef);
            // Transporting with no passengers: at the hospital UnloadPatients succeeds at once, then it returns home.
            n.m_State = (n.m_State & ~(AmbulanceFlags.Dispatched | AmbulanceFlags.AtTarget | AmbulanceFlags.Disabled | AmbulanceFlags.Returning)) | AmbulanceFlags.Transporting | (critical ? AmbulanceFlags.Critical : 0);
            if (!critical) n.m_State &= ~AmbulanceFlags.Critical;
            n.m_TargetPatient = Entity.Null;
            em.SetComponentData(nef, n);
            Retarget(nef, hospital);
            Log.Debug($"nef={nef.Index} escorting unit={m_Units.CallsignOf(rtw)} to hospital={hospital.Index} lights={critical} resus={resus}");
        }

        /// <summary>Doctor car and the ambulance it escorts, both ways: the one behind drives in the other's corridor (EmergencyLaneSystem.Leader).</summary>
        public static readonly Dictionary<Entity, Entity> Partner = new Dictionary<Entity, Entity>();

        /// <summary>Same hospital and same route as the ambulance, as long as it has the patient on board.</summary>
        private void Follow(Entity nef, Mission m)
        {
            var em = EntityManager;
            var rtw = m.Escorted;
            if (!em.Exists(nef) || !em.Exists(rtw) || em.HasComponent<Deleted>(nef) || em.HasComponent<Deleted>(rtw) || !em.HasComponent<PathOwner>(nef) || !em.HasComponent<PathOwner>(rtw)
                || (em.GetComponentData<Ambulance>(nef).m_State & AmbulanceFlags.Transporting) == 0) { m.Escorted = Entity.Null; return; }
            var state = em.GetComponentData<Ambulance>(rtw).m_State;
            if ((state & AmbulanceFlags.Transporting) == 0) { m.Escorted = Entity.Null; return; } // delivered: the doctor car finishes its own way
            Partner[nef] = rtw; Partner[rtw] = nef;
            if ((state & AmbulanceFlags.FindHospital) != 0) return;
            var hospital = em.GetComponentData<Target>(rtw).m_Target;
            if (hospital != Entity.Null && hospital != em.GetComponentData<Target>(nef).m_Target) { Retarget(nef, hospital); return; } // sent to another one on the way
            const PathFlags unsettled = PathFlags.Pending | PathFlags.Obsolete | PathFlags.Updated | PathFlags.Failed;
            var po = em.GetComponentData<PathOwner>(nef);
            if (((po.m_State | em.GetComponentData<PathOwner>(rtw).m_State) & unsettled) != 0 || !em.HasBuffer<PathElement>(nef) || !em.HasBuffer<PathElement>(rtw)) return;
            // ponytail: a new path with exactly the old length is missed; the doctor car then drives its own way
            var own = em.GetBuffer<PathElement>(nef); var lead = em.GetBuffer<PathElement>(rtw, true);
            if (m.Shared == (own.Length, lead.Length)) return;
            using var mine = own.ToNativeArray(Allocator.Temp); using var theirs = lead.ToNativeArray(Allocator.Temp);
            m.Shared = (mine.Length, theirs.Length);
            if (!CommonStretch(mine, po.m_ElementIndex, theirs, out int first, out int last, out int from, out int to)) return;
            bool same = last - first == to - from;
            for (int i = 1; i < to - from; i++)
            {
                var lane = theirs[from + i];
                if (lane.m_Flags != 0 || !em.Exists(lane.m_Target) || em.HasComponent<Deleted>(lane.m_Target)) return;
                same = same && mine[first + i].m_Target == lane.m_Target;
            }
            if (same) return;
            own.Clear();
            for (int i = 0; i <= first; i++) own.Add(mine[i]);
            for (int i = from + 1; i < to; i++) own.Add(theirs[i]);
            for (int i = last; i < mine.Length; i++) own.Add(mine[i]);
            m.Shared = (own.Length, theirs.Length);
            Log.Debug($"nef={nef.Index} takes the route of ambulance={rtw.Index} lanes={to - from - 1} instead of {last - first - 1}");
        }

        /// <summary>
        /// First and last lane both paths use, in the same order and joined at the same points: what lies between them can be
        /// swapped. The ends stay: each vehicle's own start and its own parking place at the hospital.
        /// </summary>
        private static bool CommonStretch(NativeArray<PathElement> own, int start, NativeArray<PathElement> lead, out int first, out int last, out int from, out int to)
        {
            first = last = from = to = -1;
            var index = new Dictionary<Entity, int>(lead.Length);
            for (int i = 0; i < lead.Length; i++) index[lead[i].m_Target] = i;
            for (int i = math.max(0, start); i < own.Length && first < 0; i++)
                if (index.TryGetValue(own[i].m_Target, out int k) && own[i].m_TargetDelta.y == lead[k].m_TargetDelta.y) { first = i; from = k; }
            if (first < 0) return false;
            for (int i = own.Length - 1; i > first && last < 0; i--)
                if (index.TryGetValue(own[i].m_Target, out int k) && k > from && own[i].m_TargetDelta.x == lead[k].m_TargetDelta.x) { last = i; to = k; }
            return last > 0;
        }

        public static void SelfCheck()
        {
            NativeArray<PathElement> Path(params int[] lanes)
            {
                var a = new NativeArray<PathElement>(lanes.Length, Allocator.Temp);
                for (int i = 0; i < lanes.Length; i++) a[i] = new PathElement { m_Target = new Entity { Index = lanes[i], Version = 1 }, m_TargetDelta = new float2(0f, 1f) };
                return a;
            }
            using var own = Path(1, 2, 3, 4, 5, 9); using var lead = Path(7, 2, 6, 8, 5, 10); using var other = Path(20, 21); using var back = Path(5, 2);
            if (!CommonStretch(own, 0, lead, out int first, out int last, out int from, out int to) || first != 1 || last != 4 || from != 1 || to != 4
                || CommonStretch(own, 2, lead, out _, out _, out _, out _) || CommonStretch(own, 0, other, out _, out _, out _, out _) || CommonStretch(own, 0, back, out _, out _, out _, out _))
                Log.Error("doctor car SelfCheck: shared route");
        }

        private void SendHome(Entity nef, ref Ambulance a, string why)
        {
            var owner = EntityManager.GetComponentData<Owner>(nef).m_Owner;
            a.m_State = (a.m_State & ~(AmbulanceFlags.Dispatched | AmbulanceFlags.AtTarget | AmbulanceFlags.Critical | AmbulanceFlags.Transporting)) | AmbulanceFlags.Returning;
            a.m_TargetPatient = Entity.Null;
            a.m_TargetLocation = Entity.Null;
            Retarget(nef, owner);
            m_Missions.Remove(nef);
            Log.Debug($"nef={nef.Index} returning: {why}");
        }

        private void Retarget(Entity e, Entity target) => VehicleOps.Retarget(EntityManager, e, target);

        // NEF colours (white body, red stripe channel). Per vehicle, so the shared police mesh is untouched.
        // ponytail: channel meaning depends on the police mesh; adjust here if the colours land on the wrong parts.
        private static readonly ColorSet NefColors = new ColorSet { m_Channel0 = new Color(0.95f, 0.95f, 0.95f), m_Channel1 = new Color(0.85f, 0.08f, 0.08f), m_Channel2 = new Color(0.95f, 0.75f, 0.1f) };

        /// <summary>
        /// Vanilla custom colours: MeshColorSystem uses an enabled CustomMeshColor buffer instead of the random
        /// variation (and it is saved with the vehicle). Writing MeshColor directly gets overwritten.
        /// </summary>
        private void ApplyColors(Entity nef)
        {
            var em = EntityManager;
            if (!em.HasBuffer<CustomMeshColor>(nef))
            {
                if (m_NoTintLogged.Add(nef)) Log.Warn($"nef={nef.Index} body supports no custom colours");
                return;
            }
            // Fire station with fire livery: same red as its ambulances (StationFleetSystem.Livery paints them too).
            var owner = em.HasComponent<Owner>(nef) ? em.GetComponentData<Owner>(nef).m_Owner : Entity.Null;
            byte livery = owner != Entity.Null && em.TryGetComponent(owner, out FireLivery fl) ? fl.m_On : (byte)0;
            var colors = StationFleetSystem.Scheme(livery)
                ?? (NefPrefabSystem.OwnLivery ? NefPrefabSystem.AmbulanceColors : NefColors);
            var custom = em.GetBuffer<CustomMeshColor>(nef);
            bool enabled = em.IsComponentEnabled<CustomMeshColor>(nef);
            if (enabled && custom.Length == 1 && custom[0].m_ColorSet.m_Channel0.Equals(colors.m_Channel0) && custom[0].m_ColorSet.m_Channel2.Equals(colors.m_Channel2)) return;
            custom.Clear();
            custom.Add(new CustomMeshColor { m_ColorSet = colors });
            em.SetComponentEnabled<CustomMeshColor>(nef, true);
            if (!em.HasComponent<BatchesUpdated>(nef)) em.AddComponent<BatchesUpdated>(nef);
        }

        private readonly HashSet<Entity> m_NoTintLogged = new HashSet<Entity>();
    }
}
