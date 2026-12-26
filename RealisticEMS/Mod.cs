using Colossal.IO.AssetDatabase;
using Game;
using Game.Modding;
using Game.SceneFlow;
using Game.Simulation;

namespace RealisticEMS
{
    public class Mod : IMod
    {
        /// <summary>Police and crime overhaul (dispatch, patrol routes, police posts, crime types, POL app). Off until it is ready.</summary>
        public const bool PoliceOverhaul = true;

        /// <summary>Emergency service area tool (EmsArea). Off for now: cities and the game's districts cover it. Its prefab stays, saves may need it.</summary>
        public static readonly bool EmsAreaTool = false;

        public static Setting Setting;

        /// <summary>Shown in the "what's new" screen; keep in sync with ModVersion in Properties/PublishConfiguration.xml and the newest entry in UI/src/mods/news.tsx.</summary>
        public const string Version = "26.0.9b";

        /// <summary>"de", "en", "fr" or "es": Setting.Language, else the game language (English for languages the mod has no texts for).</summary>
        public static string Lang => I18n.LangFor(GameManager.instance?.localizationManager?.activeLocaleId);
        public static bool German => Lang == "de";
        /// <summary>German or English text; French/Spanish looked up by the English text (I18n).</summary>
        public static string T(string de, string en) => I18n.Tr(Lang, de, en);
        /// <summary>For texts with values in them, which the dictionaries cannot hold.</summary>
        public static string T(string de, string en, string fr, string es) { var l = Lang; return l == "de" ? de : l == "fr" ? fr : l == "es" ? es : I18n.Tr(l, de, en); }

        public void OnLoad(UpdateSystem updateSystem)
        {
            Setting = new Setting(this);
            Setting.RegisterKeyBindings();
            Setting.RegisterInOptionsUI();
            foreach (var id in new[] { "en-US", "de-DE", "fr-FR", "es-ES" })
                GameManager.instance.localizationManager.AddSource(id, new Locale(Setting, id));
            // No default object: CS2 then writes every option, not only the ones that differ from the defaults
            // (a diff-only file loses unchanged choices whenever a default changes in a later version).
            try { AssetDatabase.global.LoadSettings(nameof(RealisticEMS), Setting); }
            catch (System.Exception e) { UnityEngine.Debug.LogWarning($"[RealisticEMS] settings load failed: {e.Message}"); }
            SettingsRescue.Apply(Setting); // one bad value must not reset everything

            // Runs after the vanilla system whose output it corrects.
            updateSystem.UpdateAfter<HospitalSelectionSystem, HospitalAISystem>(SystemUpdatePhase.GameSimulation);
            // Patients inside a hidden (full) hospital must still see it as able to treat them.
            updateSystem.UpdateBefore<HospitalRevealSystem, HealthProblemSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<HospitalRehideSystem, HealthProblemSystem>(SystemUpdatePhase.GameSimulation);
            // Hospital pick by drive time: treatment bonus equalized for the pathfind setup only, real values back before simulation and saving.
            updateSystem.UpdateBefore<WalkInSystem, TripNeededSystem>(SystemUpdatePhase.GameSimulation); // before vanilla looks for a hospital
            updateSystem.UpdateBefore<HospitalBonusEqualizeSystem, PathfindSetupSystem>(SystemUpdatePhase.MainLoop);
            updateSystem.UpdateAt<HospitalBonusRestoreSystem>(SystemUpdatePhase.PreSimulation);
            updateSystem.UpdateBefore<HospitalBonusRestoreSystem>(SystemUpdatePhase.Serialize);
            updateSystem.UpdateBefore<TramHoldReleaseSystem>(SystemUpdatePhase.Serialize);
            updateSystem.UpdateAfter<AmbulanceReturnSystem, AmbulanceAISystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<DepotOnlyDispatchSystem, HospitalAISystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<OutsideEmsSystem, HospitalAISystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<StationFleetSystem, HospitalAISystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<UnitNamingSystem, AmbulanceAISystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateBefore<AmbulanceStuckGuardSystem, AmbulanceAISystem>(SystemUpdatePhase.GameSimulation); // before it deletes stuck ambulances
            updateSystem.UpdateBefore<AmbulanceStuckGuardSystem, TransportTrainAISystem>(SystemUpdatePhase.GameSimulation); // and stuck trams
            updateSystem.UpdateBefore<AmbulanceKeepOnCallSystem, AmbulanceAISystem>(SystemUpdatePhase.GameSimulation); // before it aborts calls of vehicles vanilla disabled
            updateSystem.UpdateAfter<EmergencyLaneSystem, CarNavigationSystem.Actions>(SystemUpdatePhase.GameSimulation); // after lane object updates
            updateSystem.UpdateBefore<CorridorPreNavSystem, CarNavigationSystem>(SystemUpdatePhase.GameSimulation); // hidden cars stay out of the lane lists
            updateSystem.UpdateBefore<TramYieldSystem, TrainNavigationSystem>(SystemUpdatePhase.GameSimulation); // trams stopped for an emergency vehicle
            updateSystem.UpdateAfter<SignalOverrideSystem, TrafficLightSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<PedestrianHoldSystem, HumanNavigationSystem>(SystemUpdatePhase.GameSimulation); // before HumanMoveSystem reads the speed
            // SirenOnlyWhenNeeded: hide CarFlags.Emergency from the effect check only, never from the simulation.
            updateSystem.UpdateBefore<SirenMuteSystem, Game.Effects.EffectControlSystem>(SystemUpdatePhase.PreCulling);
            updateSystem.UpdateAfter<SirenRestoreSystem, Game.Effects.EffectControlSystem>(SystemUpdatePhase.PreCulling);
            // TODO NefLetteringSystem.cs is missing (never committed): re-enable its UpdateAt (Rendering) once it is added.
            // NefPrefabSystem must stay: saves with NEFs crash natively on load without the prefab.
            updateSystem.UpdateBefore<NefPrefabSystem, Game.Prefabs.PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
            updateSystem.UpdateAfter<NefDispatchSystem, AmbulanceReturnSystem>(SystemUpdatePhase.GameSimulation); // after the ward redirect: the doctor follows to the final hospital
            updateSystem.UpdateAfter<OnSceneCareSystem, NefDispatchSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateBefore<HelicopterSystem, AmbulanceAISystem>(SystemUpdatePhase.GameSimulation); // holds handover ambulances before vanilla unloads at the field
            updateSystem.UpdateAfter<ResponderDispatchSystem, PoliceCarAISystem>(SystemUpdatePhase.GameSimulation); // re-sets lights after vanilla ResetPath
            if (PoliceOverhaul)
            {
            updateSystem.UpdateBefore<PoliceDispatchSystem, PoliceEmergencyDispatchSystem>(SystemUpdatePhase.GameSimulation); // claims police calls before vanilla picks a car
            updateSystem.UpdateAfter<PoliceLightsSystem, PoliceCarAISystem>(SystemUpdatePhase.GameSimulation); // P4 without blue lights, after vanilla sets them
            updateSystem.UpdateBefore<PatrolRouteSystem, PoliceCarAISystem>(SystemUpdatePhase.GameSimulation); // next waypoint before vanilla sends the car home
            updateSystem.UpdateAfter<CrimePressureSystem, CrimeAccumulationSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAt<ManhuntSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<PatrolSlowSystem, CarNavigationSystem.Actions>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<PatrolLightsSystem, Game.Rendering.ObjectInterpolateSystem>(SystemUpdatePhase.Rendering); // before the lights are uploaded
            updateSystem.UpdateAt<PatrolRouteToolSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<PatrolOverlaySystem>(SystemUpdatePhase.ToolUpdate); // like SpotEditorSystem's overlay
            updateSystem.UpdateAt<CorridorDebugOverlaySystem>(SystemUpdatePhase.ToolUpdate); // Debug tab: selected vehicle's corridor
            updateSystem.UpdateAt<PatrolToolUISystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAt<HotspotSystem>(SystemUpdatePhase.GameSimulation);
            }
            updateSystem.UpdateAfter<CrewHoldSystem, OnSceneCareSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<FireAlarmSystem, ResponderDispatchSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateBefore<BusClosureSystem, TransportCarAISystem>(SystemUpdatePhase.GameSimulation); // skips closed stops before the bus acts
            updateSystem.UpdateAt<BusClosureOverlaySystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateBefore<TramClosureSystem, TransportTrainAISystem>(SystemUpdatePhase.GameSimulation); // turns trams at a closure before vanilla uses their path
            updateSystem.UpdateBefore<FireDamageGuardSystem, FireSimulationSystem>(SystemUpdatePhase.GameSimulation); // building cannot burn down while engines work
            updateSystem.UpdateBefore<FireSpreadBlockSystem, Game.Events.IgniteSystem>(SystemUpdatePhase.Modification4); // no spread once engines work
            updateSystem.UpdateAfter<PatientKeepSystem, DeathCheckSystem>(SystemUpdatePhase.GameSimulation); // undo vanilla recovery the same frame
            updateSystem.UpdateAfter<SidewalkParkingSystem, OnSceneCareSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAt<ParkedClickSystem>(SystemUpdatePhase.ModificationEnd); // parked-aside units stay clickable
            updateSystem.UpdateAt<SpotEditorSystem>(SystemUpdatePhase.ToolUpdate); // drag box for teaching scene spots
            updateSystem.UpdateBefore<CrewHoldLateSystem, ResidentAISystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAt<BedCapacitySystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateBefore<CallVolumeSystem, Game.Events.AddHealthProblemSystem>(SystemUpdatePhase.GameSimulation); // sees new health events before they are applied
            updateSystem.UpdateBefore<AccidentVictimSystem, CallVolumeSystem>(SystemUpdatePhase.GameSimulation); // every occupant of a crashed car is a patient
            updateSystem.UpdateAt<DispatchUISystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAt<WardSystem>(SystemUpdatePhase.UIUpdate);
            Ampds.Load();
            Ampds.SelfCheck();
            WardSystem.SelfCheck();
            NefDispatchSystem.SelfCheck();
            SidewalkParkingSystem.SelfCheck();
            BedCapacitySystem.SelfCheck();
            BusClosureSystem.SelfCheck();
            BusClosureOverlaySystem.SelfCheck();
            TramClosureSystem.SelfCheck();
            FirstresponderSystem.SelfCheck();
            EmergencyLaneSystem.SelfCheck();
            HelicopterSystem.SelfCheck();
            OnSceneCareSystem.SelfCheck();
            // Must add the prefab before PrefabInitializeSystem runs that frame, else it is never LateInitialized (no toolbar group).
            updateSystem.UpdateBefore<DepotPrefabSystem, Game.Prefabs.PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
            if (PoliceOverhaul) updateSystem.UpdateBefore<PatrolLinePrefabSystem, Game.Prefabs.PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
            updateSystem.UpdateBefore<FirstresponderSystem, Game.Prefabs.PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
            updateSystem.UpdateBefore<ServiceAreaPrefabSystem, Game.Prefabs.PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
            updateSystem.UpdateBefore<AreaOverlapSystem, Game.Tools.ValidationSystem>(SystemUpdatePhase.ModificationEnd); // cities and service areas may cross parks
            updateSystem.UpdateAfter<AreaOverlapRestoreSystem, Game.Tools.ValidationSystem>(SystemUpdatePhase.ModificationEnd);
            updateSystem.UpdateBefore<AreaPickSystem, Game.Tools.AreaToolSystem>(SystemUpdatePhase.ToolUpdate); // before the tool looks for corners to grab
            updateSystem.UpdateAt<CityAreaSystem>(SystemUpdatePhase.UIUpdate); // names cities: NameSystem may not be used in ToolUpdate
            updateSystem.UpdateBefore<CityDispatchSystem, HealthcareDispatchSystem>(SystemUpdatePhase.GameSimulation); // corrects the station before it is alerted
            updateSystem.UpdateAt<ServiceAreaOverlaySystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateBefore<AmbulanceStationPrefabSystem, Game.Prefabs.PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
            if (PoliceOverhaul)
            {
            updateSystem.UpdateBefore<PolicePostPrefabSystem, Game.Prefabs.PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
            updateSystem.UpdateAt<PolicePostSystem>(SystemUpdatePhase.GameSimulation);
            PolicePostPrefabSystem.SelfCheck();
            PatrolRoutes.SelfCheck();
            CrimePressureSystem.SelfCheck();
            HotspotSystem.SelfCheck();
            CrimeTypes.SelfCheck();
            }
            SceneSpots.SelfCheck();
            EmsAreas.SelfCheck();
            Cities.SelfCheck();
            CityColors.SelfCheck();
            Log.SelfCheck();
            Guard.SelfCheck();
            DispatchUISystem.SelfCheck();
            LogExport.SelfCheck();
            I18n.SelfCheck();
            Log.Info($"loaded version={Version} log_level={Log.MaxLevel}");
        }

        public void OnDispose()
        {
            Setting?.UnregisterInOptionsUI();
            Setting = null;
        }
    }
}
