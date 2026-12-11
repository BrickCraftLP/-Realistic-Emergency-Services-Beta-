using Colossal.Entities;
using Game;
using Game.Common;
using Game.Pathfind;
using Game.Simulation;
using Game.Tools;
using Game.Vehicles;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Ambulance = Game.Vehicles.Ambulance;

namespace RealisticEMS
{
    /// <summary>
    /// On-scene care: an ambulance stays with the patient for OnSceneMinutes (game time) after it arrives, before the
    /// patient may board (CrewHoldSystem keeps AtTarget cleared). With an NEF involved, care starts once both are on
    /// scene; if the NEF is not there within NefMaxWaitMinutes, the crew starts alone. The drive never counts.
    /// </summary>
    public partial class OnSceneCareSystem : GameSystemBase
    {
        public const float FramesPerGameMinute = TimeSystem.kTicksPerDay / 1440f;

        private class Care { public uint Dispatch, Arrive, NefArrive, Start, Transport; }
        private readonly Dictionary<Entity, Care> m_Care = new Dictionary<Entity, Care>(); // patient -> on-scene times
        private EntityQuery m_Ambulances;
        private SimulationSystem m_Sim;
        private UnitNamingSystem m_Units;
        private ResponderDispatchSystem m_Responders;

        /// <summary>Game frames of a call's milestones (0 = not yet). Read by CallInfoSection.</summary>
        public bool TryGetTimes(Entity patient, out uint dispatch, out uint arrive, out uint nefArrive, out uint start, out uint transport)
        {
            bool ok = m_Care.TryGetValue(patient, out var c);
            dispatch = c?.Dispatch ?? 0; arrive = c?.Arrive ?? 0; nefArrive = c?.NefArrive ?? 0; start = c?.Start ?? 0; transport = c?.Transport ?? 0;
            return ok;
        }

        public override int GetUpdateInterval(SystemUpdatePhase phase) => 16;

        /// <summary>An ambulance is on its way to or caring for this patient (not yet transporting).</summary>
        public bool Awaited(Entity patient) => m_Care.TryGetValue(patient, out var c) && c.Transport == 0;

        /// <summary>A doctor (NEF or heli) was on scene with this patient. Kept until the patient is delivered.</summary>
        public bool DoctorAttended(Entity patient) => m_Care.TryGetValue(patient, out var c) && c.NefArrive != 0;

        /// <summary>Arrived at the call location, the same test AmbulanceAISystem uses (end of path OR curb parking spot).</summary>
        public static bool OnScene(EntityManager em, Entity vehicle)
        {
            // Helicopter landed at the call itself (closed road at a crash): held there by HelicopterSystem.
            if (em.HasComponent<Helicopter>(vehicle))
            {
                var t = em.HasComponent<Game.Common.Target>(vehicle) ? em.GetComponentData<Game.Common.Target>(vehicle).m_Target : Entity.Null;
                return em.HasComponent<Game.Objects.TripSource>(vehicle) && em.HasComponent<Game.Objects.Transform>(t)
                    && math.distance(em.GetComponentData<Game.Objects.Transform>(t).m_Position.xz, em.GetComponentData<Game.Objects.Transform>(vehicle).m_Position.xz) < 150f;
            }
            if (!em.HasComponent<CarCurrentLane>(vehicle) || !em.HasComponent<PathOwner>(vehicle)) return false;
            var lane = em.GetComponentData<CarCurrentLane>(vehicle);
            var pathOwner = em.GetComponentData<PathOwner>(vehicle);
            // A freshly dispatched vehicle still shows "end reached" from its parking spot at the station until the
            // new path arrives: require a settled path and being near the call location.
            if ((pathOwner.m_State & (PathFlags.Pending | PathFlags.Obsolete | PathFlags.Updated)) != 0) return false;
            if (!VehicleUtils.PathEndReached(lane) && !VehicleUtils.ParkingSpaceReached(lane, pathOwner)) return false;
            var target = em.HasComponent<Game.Common.Target>(vehicle) ? em.GetComponentData<Game.Common.Target>(vehicle).m_Target : Entity.Null;
            if (!em.HasComponent<Game.Objects.Transform>(target)) return false;
            float d = math.distance(em.GetComponentData<Game.Objects.Transform>(target).m_Position.xz, em.GetComponentData<Game.Objects.Transform>(vehicle).m_Position.xz);
            // Vanilla stops an ambulance only once it has arrived (LoadPatients; our own holds have a TripSource). Its path can
            // end far from the building's centre: not counted as on scene, it waited there for an hour and left without the patient.
            return d < SceneRadius(em, target) || d < StoppedRadius && em.HasComponent<Game.Objects.Stopped>(vehicle) && !em.HasComponent<Game.Objects.TripSource>(vehicle);
        }

        private const float StoppedRadius = 600f; // ponytail: seen up to 521 m; further away (6 km seen) the unit is useless and gets recalled

        /// <summary>This close to the call's centre a vehicle at the end of its path is on scene: 150 m, more on lots bigger than that.</summary>
        public static float SceneRadius(EntityManager em, Entity target) =>
            em.TryGetComponent(target, out Game.Prefabs.PrefabRef pr) && em.TryGetComponent(pr.m_Prefab, out Game.Prefabs.BuildingData bd)
                ? math.max(150f, math.length((float2)bd.m_LotSize) * 4f + 60f) : 150f; // lot cells are 8 m, half the diagonal plus the road

        private readonly HashSet<Entity> m_Silenced = new HashSet<Entity>();

        /// <summary>
        /// The siren effect needs CarFlags.Emergency, the flashing lights Emergency or Warning (EffectControlData).
        /// Vanilla only sets Emergency again when a new path starts, i.e. on departure.
        /// </summary>
        private void SilenceSirens(HashSet<Entity> quiet)
        {
            var em = EntityManager;
            foreach (var v in quiet)
            {
                if (!em.HasComponent<Car>(v)) continue;
                var car = em.GetComponentData<Car>(v);
                var flags = (car.m_Flags & ~CarFlags.Emergency) | CarFlags.Warning;
                if (flags != car.m_Flags) { car.m_Flags = flags; em.SetComponentData(v, car); }
                if (m_Silenced.Add(v)) Log.Debug($"unit={m_Units.CallsignOf(v)} siren off, lights on");
            }
            foreach (var v in new List<Entity>(m_Silenced))
            {
                if (quiet.Contains(v)) continue;
                m_Silenced.Remove(v);
                if (!em.Exists(v) || !em.HasComponent<Car>(v)) continue;
                var car = em.GetComponentData<Car>(v);
                car.m_Flags &= ~CarFlags.Warning; // departure path sets Emergency again if needed
                em.SetComponentData(v, car);
            }
        }

        private Game.Notifications.IconCommandSystem m_Icons;
        private EntityQuery m_HealthcareParams;

        /// <summary>
        /// Vanilla HealthProblemSystem counts HealthProblem.m_Timer up while the patient still needs a vehicle and shows
        /// "ambulance has not arrived" when it runs out; it only clears that once the patient boards. With the on-scene
        /// care hold the patient boards minutes after arrival, so the icon appeared with the crew already there.
        /// The ambulance is on scene: reset the timer and remove the icon.
        /// </summary>
        private void ClearWaitIcon(Entity patient)
        {
            var em = EntityManager;
            if (!em.HasComponent<Game.Citizens.HealthProblem>(patient) || m_HealthcareParams.IsEmptyIgnoreFilter) return;
            var hp = em.GetComponentData<Game.Citizens.HealthProblem>(patient);
            if (hp.m_Timer == 0) return;
            hp.m_Timer = 0;
            em.SetComponentData(patient, hp);
            var prefab = m_HealthcareParams.GetSingleton<Game.Prefabs.HealthcareParameterData>().m_AmbulanceNotificationPrefab;
            m_Icons.CreateCommandBuffer().Remove(patient, prefab);
        }

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Icons = World.GetOrCreateSystemManaged<Game.Notifications.IconCommandSystem>();
            m_HealthcareParams = GetEntityQuery(ComponentType.ReadOnly<Game.Prefabs.HealthcareParameterData>());
            m_Sim = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_Units = World.GetOrCreateSystemManaged<UnitNamingSystem>();
            m_Responders = World.GetOrCreateSystemManaged<ResponderDispatchSystem>();
            m_Search = World.GetOrCreateSystemManaged<Game.Objects.SearchSystem>();
            m_Stats = World.GetOrCreateSystemManaged<CityStatisticsSystem>();
            m_Triggers = World.GetOrCreateSystemManaged<Game.Triggers.TriggerSystem>();
            m_Citizens = GetEntityQuery(ComponentType.ReadWrite<Game.Citizens.Citizen>(), ComponentType.ReadOnly<UpdateFrame>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
            m_Ambulances = GetEntityQuery(ComponentType.ReadOnly<Ambulance>(), ComponentType.ReadOnly<PathOwner>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>());
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            m_Care.Clear();
            m_Silenced.Clear();
            m_CityScore = 0; m_CityNext = 0;
            CrewHoldSystem.Held.Clear();
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            var em = EntityManager;
            uint now = m_Sim.frameIndex;
            uint care = (uint)(Mod.Setting.OnSceneMinutes * FramesPerGameMinute);
            uint maxWait = Mod.Setting.EnableNef ? (uint)(Mod.Setting.NefMaxWaitMinutes * FramesPerGameMinute) : 0;
            uint cap = care + maxWait + (uint)(10 * FramesPerGameMinute);
            var held = new HashSet<Entity>();
            var quiet = new HashSet<Entity>(); // on scene during care: lights on, siren off
            var seen = new HashSet<Entity>();
            using var vehicles = m_Ambulances.ToEntityArray(Allocator.Temp);

            foreach (var rtw in vehicles)
            {
                if (NefDispatchSystem.IsNef(em, rtw)) continue;
                var a = em.GetComponentData<Ambulance>(rtw);
                var p = a.m_TargetPatient;
                if (p != Entity.Null && (a.m_State & AmbulanceFlags.Transporting) != 0 && m_Care.TryGetValue(p, out var tc))
                {
                    seen.Add(p); // keep the times for the info panel until the patient is delivered
                    if (tc.Transport == 0) tc.Transport = now;
                    continue;
                }
                if (p == Entity.Null || (a.m_State & AmbulanceFlags.Dispatched) == 0
                    || (a.m_State & (AmbulanceFlags.Transporting | AmbulanceFlags.Returning)) != 0) continue;
                // Doctor by road (NEF) or by helicopter (police car shuttling the doctor from the landing site).
                bool nefInvolved = NefDispatchSystem.NefByPatient.TryGetValue(p, out var nef) || HelicopterSystem.DoctorByPatient.TryGetValue(p, out nef);
                seen.Add(p);
                if (!m_Care.TryGetValue(p, out var c)) m_Care[p] = c = new Care { Dispatch = now };
                if (nefInvolved && c.NefArrive == 0 && nef != Entity.Null && em.Exists(nef) && OnScene(em, nef)) c.NefArrive = now;
                if (c.Arrive == 0 && now - c.Dispatch > EnRouteCap && em.HasComponent<Car>(rtw) && !OnScene(em, rtw)) { Recall(rtw, a); continue; }
                bool doorShut = !m_Responders.DoorOpen(p, a.m_TargetLocation); // locked door: no care until police and fire are there
                if (care == 0 && !nefInvolved && !doorShut) continue;
                // Held already on the way: the patient boards in the first frame AtTarget is visible.
                if (!OnScene(em, rtw)) { held.Add(rtw); continue; }

                string unit = m_Units.CallsignOf(rtw);
                if (c.Arrive == 0)
                {
                    c.Arrive = now;
                    Outcome(p, rtw, now - c.Dispatch);
                    if (!nefInvolved && !doorShut) c.Start = now;
                    Log.Debug($"unit={unit} on scene, {(doorShut ? "door locked, waiting for police and fire" : nefInvolved ? "waiting for doctor car" : $"treating patient minutes={Mod.Setting.OnSceneMinutes}")}");
                }
                else if (c.Start == 0 && !nefInvolved && !doorShut) c.Start = now; // NEF mission ended: start alone
                ClearWaitIcon(p);
                if (c.Start == 0 && nefInvolved && !doorShut)
                {
                    bool nefOnScene = nef != Entity.Null && em.Exists(nef) && OnScene(em, nef)
                        && (!em.HasComponent<Ambulance>(nef) || (em.GetComponentData<Ambulance>(nef).m_State & (AmbulanceFlags.Transporting | AmbulanceFlags.Returning)) == 0);
                    if (nefOnScene) { c.Start = now; Log.Debug($"unit={unit} treating with doctor car minutes={Mod.Setting.OnSceneMinutes}"); }
                    else if (now - c.Arrive >= maxWait) { c.Start = now; Log.Debug($"unit={unit} doctor car late, treating alone"); }
                }

                bool hold = c.Start == 0 || now - c.Start < care;
                // ponytail: fixed +30 min wait for police/fire at a locked door, then the ambulance goes on without them.
                if (hold && now - c.Arrive > cap + (doorShut ? (uint)(30 * FramesPerGameMinute) : 0)) { hold = false; if (CrewHoldSystem.Held.Contains(rtw)) Log.Warn($"unit={unit} exceeded max on-scene time, loading patient"); } // once, on release
                if (hold)
                {
                    held.Add(rtw);
                    quiet.Add(rtw);
                    if (nefInvolved && nef != Entity.Null && em.Exists(nef) && OnScene(em, nef)) quiet.Add(nef);
                }
                else if (CrewHoldSystem.Held.Contains(rtw))
                    Log.Debug($"unit={unit} loading patient on_scene_minutes={(now - c.Arrive) / FramesPerGameMinute:0}");
            }

            CrewHoldSystem.Held.Clear();
            CrewHoldSystem.Held.UnionWith(held);
            SilenceSirens(quiet);
            foreach (var p in new List<Entity>(m_Care.Keys)) if (!seen.Contains(p)) m_Care.Remove(p);
            CityWellbeing(now);
        }

        private int m_NudgeSlice = 16, m_NudgeDelta; // slice 16 = done

        /// <summary>
        /// Once per game hour: the hour's response balance nudges every citizen's wellbeing by up to +-3.
        /// One of the 16 vanilla update groups per tick, so a big city causes no hitch.
        /// </summary>
        private void CityWellbeing(uint now)
        {
            if (m_NudgeSlice < 16)
            {
                m_Citizens.SetSharedComponentFilter(new UpdateFrame((uint)m_NudgeSlice++));
                var part = m_Citizens.ToComponentDataArray<Game.Citizens.Citizen>(Allocator.Temp);
                for (int i = 0; i < part.Length; i++) { var c = part[i]; c.m_WellBeing = (byte)math.clamp(c.m_WellBeing + m_NudgeDelta, 0, 100); part[i] = c; }
                m_Citizens.CopyFromComponentDataArray(part);
                part.Dispose();
            }
            if (m_CityNext == 0) m_CityNext = now + (uint)(60 * FramesPerGameMinute);
            if (now < m_CityNext) return;
            m_CityNext = now + (uint)(60 * FramesPerGameMinute);
            int delta = (int)math.clamp(math.round(m_CityScore / 10f), -3f, 3f);
            m_CityScore = 0;
            if (delta == 0 || !Mod.Setting.ResponseWellbeing) return;
            m_NudgeDelta = delta; m_NudgeSlice = 0;
            Log.Debug($"city wellbeing {delta:+0;-0} from response times");
        }

        // ponytail: fixed 60 game min en route (4x the 15 min Hilfsfrist); make it a setting if players want it tunable.
        private const uint EnRouteCap = (uint)(60 * FramesPerGameMinute);
        private readonly Dictionary<Entity, int> m_Recalls = new Dictionary<Entity, int>(); // diagnostics: recalls per unit this session

        /// <summary>
        /// Stuck in traffic and never arrived: send it home (never delete a driving car) and drop its dispatch so vanilla
        /// hands the patient's request to another unit. Disabled keeps vanilla from giving this one the same call again.
        /// Same recall as HelicopterSystem's ordinary-call recall.
        /// </summary>
        private void Recall(Entity rtw, Ambulance a)
        {
            var em = EntityManager;
            var owner = em.GetComponentData<Owner>(rtw).m_Owner;
            if (!em.Exists(owner)) return;
            // Diagnostics: why it never arrived (unreachable target? never left the depot? same unit again and again?).
            float speed = em.HasComponent<Game.Objects.Moving>(rtw) ? Unity.Mathematics.math.length(em.GetComponentData<Game.Objects.Moving>(rtw).m_Velocity) : 0f;
            float dist = em.HasComponent<Game.Objects.Transform>(a.m_TargetLocation)
                ? Unity.Mathematics.math.distance(em.GetComponentData<Game.Objects.Transform>(rtw).m_Position, em.GetComponentData<Game.Objects.Transform>(a.m_TargetLocation).m_Position) : -1f;
            var po0 = em.GetComponentData<PathOwner>(rtw);
            m_Recalls[rtw] = m_Recalls.TryGetValue(rtw, out var nRecalls) ? nRecalls + 1 : 1;
            Log.Warn($"unit={m_Units.CallsignOf(rtw)} en route minutes={(m_Sim.frameIndex - m_Care[a.m_TargetPatient].Dispatch) / FramesPerGameMinute:0} without arriving, sending home " +
                     $"state={a.m_State} dist={dist:0}m speed={speed:0.0} path={po0.m_State} tripsource={em.HasComponent<Game.Objects.TripSource>(rtw)} recalls={m_Recalls[rtw]}");
            a.m_State = (a.m_State & ~(AmbulanceFlags.Dispatched | AmbulanceFlags.AtTarget | AmbulanceFlags.Critical)) | AmbulanceFlags.Returning | AmbulanceFlags.Disabled;
            a.m_TargetPatient = Entity.Null;
            a.m_TargetLocation = Entity.Null;
            em.SetComponentData(rtw, a);
            if (em.HasBuffer<ServiceDispatch>(rtw)) em.GetBuffer<ServiceDispatch>(rtw).Clear();
            if (em.HasComponent<Game.Objects.TripSource>(rtw)) ResponderDispatchSystem.ReleaseVehicle(em, rtw);
            var po = em.GetComponentData<PathOwner>(rtw);
            var t = em.GetComponentData<Game.Common.Target>(rtw);
            VehicleUtils.SetTarget(ref po, ref t, owner);
            em.SetComponentData(rtw, po);
            em.SetComponentData(rtw, t);
        }

        public IEnumerable<Entity> Patients => m_Care.Keys;

        private Game.Objects.SearchSystem m_Search;
        private EntityQuery m_Citizens;
        private CityStatisticsSystem m_Stats;
        private Game.Triggers.TriggerSystem m_Triggers;
        private float m_CityScore; // sum of this hour's per-call wellbeing deltas
        private uint m_CityNext;

        /// <summary>
        /// First ambulance on scene. Response time vs target (15 min town, 20 min rural): the patient's household gains
        /// wellbeing when on time and loses it per minute late. Cardiac arrest (09 D/E): survival drops 10 %/min,
        /// 5 %/min with bystander CPR; a failed roll kills the patient the way vanilla DeathCheckSystem does.
        /// </summary>
        private void Outcome(Entity p, Entity rtw, uint frames)
        {
            var em = EntityManager;
            float minutes = frames / FramesPerGameMinute;
            bool urban = Urban(em.GetComponentData<Game.Objects.Transform>(rtw).m_Position);
            float late = minutes - Ampds.TargetMinutes(urban);
            int delta = !Mod.Setting.ResponseWellbeing ? 0 : late <= 0 ? 5 : -(int)math.min(20f, 2f + late);
            m_CityScore += delta;
            if (delta != 0 && em.TryGetComponent<Game.Citizens.HouseholdMember>(p, out var hm) && em.HasBuffer<Game.Citizens.HouseholdCitizen>(hm.m_Household))
            {
                using var members = em.GetBuffer<Game.Citizens.HouseholdCitizen>(hm.m_Household, true).ToNativeArray(Allocator.Temp);
                foreach (var m in members) AddWellBeing(m.m_Citizen, delta);
            }
            else AddWellBeing(p, delta);
            string unit = m_Units.CallsignOf(rtw);
            Log.Debug($"unit={unit} response minutes={minutes:0.0} target={Ampds.TargetMinutes(urban):0} {(urban ? "urban" : "rural")} wellbeing={delta:+0;-0}");

            if (!Mod.Setting.ArrestSurvival || !m_Units.TryGetCode(rtw, out var code) || code == null || code.Protocol != 9 || code.Level < AmpdsLevel.Delta) return;
            if (!em.TryGetComponent<Game.Citizens.HealthProblem>(p, out var hp) || (hp.m_Flags & Game.Citizens.HealthProblemFlags.Dead) != 0) return;
            var rnd = new Unity.Mathematics.Random((uint)(p.Index * 7919) ^ frames | 1u);
            bool cpr = rnd.NextFloat() * 100f < Mod.Setting.BystanderCprPercent;
            float chance = Ampds.ArrestSurvival(minutes, cpr);
            bool lives = rnd.NextFloat() < chance;
            Log.Info($"unit={unit} cardiac arrest minutes={minutes:0.0} bystander_cpr={cpr} survival={chance:P0} {(lives ? "resuscitated" : "died")}");
            if (lives) return;
            Die(p, hp);
        }

        /// <summary>Same as vanilla DeathCheckSystem.Die: flags, death triggers and statistics, leaves school.</summary>
        private void Die(Entity p, Game.Citizens.HealthProblem hp)
        {
            var em = EntityManager;
            hp.m_Timer = 0;
            hp.m_Flags = (hp.m_Flags & ~(Game.Citizens.HealthProblemFlags.Sick | Game.Citizens.HealthProblemFlags.Injured))
                | Game.Citizens.HealthProblemFlags.Dead | Game.Citizens.HealthProblemFlags.RequireTransport;
            em.SetComponentData(p, hp);
            var household = em.TryGetComponent<Game.Citizens.HouseholdMember>(p, out var hm) ? hm.m_Household : Entity.Null;
            var stats = m_Stats.GetStatisticsEventQueue(out var deps);
            deps.Complete();
            var triggers = m_Triggers.CreateActionBuffer();
            var members = GetBufferLookup<Game.Citizens.HouseholdCitizen>(true);
            DeathCheckSystem.PerformAfterDeathActions(p, household, triggers.AsParallelWriter(), stats.AsParallelWriter(), ref members);
            m_Stats.AddWriter(default);
            m_Triggers.AddActionBufferWriter(default);
            if (em.TryGetComponent<Game.Citizens.Student>(p, out var st))
            {
                if (em.HasBuffer<Game.Buildings.Student>(st.m_School)) em.AddComponent<Game.Buildings.StudentsRemoved>(st.m_School);
                em.RemoveComponent<Game.Citizens.Student>(p);
            }
        }

        private void AddWellBeing(Entity citizen, int delta)
        {
            if (!EntityManager.TryGetComponent<Game.Citizens.Citizen>(citizen, out var c)) return;
            c.m_WellBeing = (byte)math.clamp(c.m_WellBeing + delta, 0, 100);
            EntityManager.SetComponentData(citizen, c);
        }

        private struct Buildings : Colossal.Collections.INativeQuadTreeIterator<Entity, Game.Common.QuadTreeBoundsXZ>
        {
            public Colossal.Mathematics.Bounds2 Box; public EntityManager Em; public int Count;
            public bool Intersect(Game.Common.QuadTreeBoundsXZ b) => Colossal.Mathematics.MathUtils.Intersect(b.m_Bounds.xz, Box);
            public void Iterate(Game.Common.QuadTreeBoundsXZ b, Entity e) { if (Intersect(b) && Em.HasComponent<Game.Buildings.Building>(e)) Count++; }
        }

        // ponytail: urban = 30+ buildings within 300 m; a district/zone check if this misjudges suburbs.
        private bool Urban(float3 pos)
        {
            var it = new Buildings { Box = new Colossal.Mathematics.Bounds2(pos.xz - 300f, pos.xz + 300f), Em = EntityManager };
            var tree = m_Search.GetStaticSearchTree(readOnly: true, out var deps);
            deps.Complete();
            tree.Iterate(ref it);
            return it.Count >= 30;
        }
    }

    /// <summary>
    /// Vanilla DeathCheckSystem rolls a recovery for every sick/injured citizen several times a game day and clears
    /// Sick/Injured/RequireTransport on success; HealthProblemSystem then drops the HealthProblem and the ambulance
    /// (LoadPatients) drives home empty. Vanilla patients board within seconds, so it rarely shows there; with the
    /// drive and the on-scene care hold most patients "recovered" before boarding (seen in logs: 51 of 54 lost calls).
    /// Runs right after DeathCheckSystem and gives a patient with an ambulance assigned the flags back. Death still happens.
    /// </summary>
    public partial class PatientKeepSystem : GameSystemBase
    {
        private const Game.Citizens.HealthProblemFlags Need = Game.Citizens.HealthProblemFlags.Sick | Game.Citizens.HealthProblemFlags.Injured | Game.Citizens.HealthProblemFlags.RequireTransport;
        private Dictionary<Entity, Game.Citizens.HealthProblemFlags> m_Flags = new Dictionary<Entity, Game.Citizens.HealthProblemFlags>();
        private OnSceneCareSystem m_Care;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Care = World.GetOrCreateSystemManaged<OnSceneCareSystem>();
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            m_Flags.Clear();
        }

        private Guard m_Guard;
        protected override void OnUpdate() => (m_Guard ??= new Guard(this, Tick)).Run();
        private void Tick()
        {
            var em = EntityManager;
            var now = m_Next;
            now.Clear();
            foreach (var p in m_Care.Patients)
            {
                if (!m_Care.Awaited(p) || !em.HasComponent<Game.Citizens.HealthProblem>(p)) continue;
                var hp = em.GetComponentData<Game.Citizens.HealthProblem>(p);
                if ((hp.m_Flags & Game.Citizens.HealthProblemFlags.Dead) != 0) continue;
                if ((hp.m_Flags & Need) == 0 && m_Flags.TryGetValue(p, out var was))
                {
                    hp.m_Flags |= was & Need;
                    em.SetComponentData(p, hp);
                    Log.Debug($"patient={p.Index} recovery blocked, EMS en route or on scene");
                }
                if ((hp.m_Flags & Game.Citizens.HealthProblemFlags.RequireTransport) != 0) now[p] = hp.m_Flags;
            }
            m_Next = m_Flags; // swap: no new dictionary every frame
            m_Flags = now;
        }

        private Dictionary<Entity, Game.Citizens.HealthProblemFlags> m_Next = new Dictionary<Entity, Game.Citizens.HealthProblemFlags>();
    }
}
