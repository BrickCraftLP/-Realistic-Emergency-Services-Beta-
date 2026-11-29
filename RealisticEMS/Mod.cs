using Colossal.IO.AssetDatabase;
using Game;
using Game.Modding;
using Game.SceneFlow;
using Game.Simulation;

namespace RealisticEMS
{
    public class Mod : IMod
    {
        public static Setting Setting;

        /// <summary>Shown in the "what's new" screen; keep in sync with ModVersion in Properties/PublishConfiguration.xml and the newest entry in UI/src/mods/news.tsx.</summary>
        public const string Version = "26.0.4b";

        /// <summary>German texts when the game runs in German, English otherwise.</summary>
        public static bool German => GameManager.instance?.localizationManager?.activeLocaleId?.StartsWith("de") == true;
        public static string T(string de, string en) => German ? de : en;

        public void OnLoad(UpdateSystem updateSystem)
        {
            Setting = new Setting(this);
            Setting.RegisterKeyBindings();
            Setting.RegisterInOptionsUI();
            GameManager.instance.localizationManager.AddSource("en-US", new Locale(Setting, false));
            GameManager.instance.localizationManager.AddSource("de-DE", new Locale(Setting, true));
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
            updateSystem.UpdateAfter<AmbulanceReturnSystem, AmbulanceAISystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<DepotOnlyDispatchSystem, HospitalAISystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<OutsideEmsSystem, HospitalAISystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<StationFleetSystem, HospitalAISystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<UnitNamingSystem, AmbulanceAISystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateBefore<AmbulanceStuckGuardSystem, AmbulanceAISystem>(SystemUpdatePhase.GameSimulation); // before it deletes stuck ambulances
            updateSystem.UpdateBefore<AmbulanceKeepOnCallSystem, AmbulanceAISystem>(SystemUpdatePhase.GameSimulation); // before it aborts calls of vehicles vanilla disabled
            updateSystem.UpdateAfter<EmergencyLaneSystem, CarNavigationSystem.Actions>(SystemUpdatePhase.GameSimulation); // after lane object updates
            updateSystem.UpdateBefore<CorridorPreNavSystem, CarNavigationSystem>(SystemUpdatePhase.GameSimulation); // hidden cars stay out of the lane lists
            updateSystem.UpdateAfter<SignalOverrideSystem, TrafficLightSystem>(SystemUpdatePhase.GameSimulation);
            // SirenOnlyWhenNeeded: hide CarFlags.Emergency from the effect check only, never from the simulation.
            updateSystem.UpdateBefore<SirenMuteSystem, Game.Effects.EffectControlSystem>(SystemUpdatePhase.PreCulling);
            updateSystem.UpdateAfter<SirenRestoreSystem, Game.Effects.EffectControlSystem>(SystemUpdatePhase.PreCulling);
            updateSystem.UpdateAt<NefLetteringSystem>(SystemUpdatePhase.Rendering); // after PreCulling interpolation, else the plates trail a frame behind
            updateSystem.UpdateBefore<NefPrefabSystem, Game.Prefabs.PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
            updateSystem.UpdateAfter<NefDispatchSystem, AmbulanceAISystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<OnSceneCareSystem, NefDispatchSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateBefore<HelicopterSystem, AmbulanceAISystem>(SystemUpdatePhase.GameSimulation); // holds handover ambulances before vanilla unloads at the field
            updateSystem.UpdateAfter<ResponderDispatchSystem, PoliceCarAISystem>(SystemUpdatePhase.GameSimulation); // re-sets lights after vanilla ResetPath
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
            updateSystem.UpdateAt<DispatchUISystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAt<Map3dProSystem>(SystemUpdatePhase.UIUpdate);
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
            updateSystem.UpdateBefore<AmbulanceStationPrefabSystem, Game.Prefabs.PrefabInitializeSystem>(SystemUpdatePhase.PrefabUpdate);
            SceneSpots.SelfCheck();
            Log.SelfCheck();
            Guard.SelfCheck();
            LogExport.SelfCheck();
            Log.Info($"loaded version={Version} log_level={Log.MaxLevel}");
        }

        public void OnDispose()
        {
            Setting?.UnregisterInOptionsUI();
            Setting = null;
        }
    }
}
