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

        public static Setting Setting;

        /// <summary>Shown in the "what's new" screen; keep in sync with ModVersion in Properties/PublishConfiguration.xml and the newest entry in UI/src/mods/news.tsx.</summary>
        public const string Version = "26.0.7-1b";

        /// <summary>"de", "en", "fr" or "es": Setting.Language, else the game language (English for languages the mod has no texts for).</summary>
        public static string Lang => I18n.LangFor(GameManager.instance?.localizationManager?.activeLocaleId);
        public static bool German => Lang == "de";
        /// <summary>German or English text; French/Spanish looked up by the English text (I18n).</summary>
        public static string T(string de, string en) => I18n.Tr(Lang, de, en);
        /// <summary>For texts with values in them, which the dictionaries cannot hold.</summary>
        public static string T(string de, string en, string fr, string es) { var l = Lang; return l == "de" ? de : l == "fr" ? fr : l == "es" ? es : en; }

        public void OnLoad(UpdateSystem updateSystem)
        {
            Setting = new Setting(this);
            Setting.RegisterKeyBindings();
            Setting.RegisterInOptionsUI();
            foreach (var id in new[] { "en-US", "de-DE", "fr-FR", "es-ES" })
                GameManager.instance.localizationManager.AddSource(id, new Locale(Setting, id));
            // No default object: CS2 then writes every option, not only the ones that differ from the defaults
            // (a diff-only file loses unchanged choices whenever a default changes in a later version).
            AssetDatabase.global.LoadSettings(nameof(RealisticEMS), Setting);

            // Both run after the vanilla systems whose output they correct, every simulation frame.
            updateSystem.UpdateAfter<HospitalSelectionSystem, HospitalAISystem>(SystemUpdatePhase.GameSimulation);
            // Patients inside a hidden (full) hospital must still see it as able to treat them.
            updateSystem.UpdateBefore<HospitalRevealSystem, HealthProblemSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<HospitalRehideSystem, HealthProblemSystem>(SystemUpdatePhase.GameSimulation);
            // Hospital pick by drive time: treatment bonus equalized for the pathfind setup only, real values back before simulation and saving.
            updateSystem.UpdateBefore<HospitalBonusEqualizeSystem, PathfindSetupSystem>(SystemUpdatePhase.MainLoop);
            updateSystem.UpdateAt<HospitalBonusRestoreSystem>(SystemUpdatePhase.PreSimulation);
            updateSystem.UpdateBefore<HospitalBonusRestoreSystem>(SystemUpdatePhase.Serialize);
            updateSystem.UpdateBefore<TramHoldReleaseSystem>(SystemUpdatePhase.Serialize);
            updateSystem.UpdateAfter<AmbulanceReturnSystem, AmbulanceAISystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<DepotOnlyDispatchSystem, HospitalAISystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<OutsideEmsSystem, HospitalAISystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<StationFleetSystem, HospitalAISystem>(SystemUpdatePhase.GameSimulation);
            // updateSystem.UpdateAt<StationModelSystem>(SystemUpdatePhase.Modification1); // swaps new station vehicles to the chosen model before vanilla initializes them // ponytail: source file missing, model picker off until StationModelSystem exists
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
            updateSystem.UpdateAfter<NefDispatchSystem, AmbulanceAISystem>(SystemUpdatePhase.GameSimulation);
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
            updateSystem.UpdateAt<PatrolRouteToolSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<PatrolOverlaySystem>(SystemUpdatePhase.ToolUpdate); // like SpotEditorSystem's overlay
            updateSystem.UpdateAt<PatrolToolUISystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAt<HotspotSystem>(SystemUpdatePhase.GameSimulation);
            }
            updateSystem.UpdateAfter<CrewHoldSystem, OnSceneCareSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<FireAlarmSystem, ResponderDispatchSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<HighwayCrashSystem, ResponderDispatchSystem>(SystemUpdatePhase.GameSimulation);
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
            // depot planner disabled: updateSystem.UpdateAt<DepotPlanSystem>(SystemUpdatePhase.UIUpdate); // definitions it creates are generated next frame by vanilla
            // TODO FirePlanSystem.cs does not exist yet: re-enable once it is added (the build failed and nothing was deployed).
            // updateSystem.UpdateAt<FirePlanSystem>(SystemUpdatePhase.UIUpdate);
            Ampds.Load();
            Ampds.SelfCheck();
            EmergencyLaneSystem.SelfCheck();
            HelicopterSystem.SelfCheck();
            // FirePlanSystem.SelfCheck(); // TODO see above
            // Must add the prefab before PrefabInitializeSystem runs that frame, else it is never LateInitialized (no toolbar group).
            updateSystem.UpdateBefore<DepotPrefabSystem, Game.Prefabs.PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
            if (PoliceOverhaul) updateSystem.UpdateBefore<PatrolLinePrefabSystem, Game.Prefabs.PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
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
