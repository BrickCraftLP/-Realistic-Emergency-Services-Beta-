using Colossal;
using Colossal.IO.AssetDatabase;
using Game.Input;
using Game.Modding;
using Game.SceneFlow;
using Game.Settings;
using System.Collections.Generic;

namespace RealisticEMS
{
    /// <summary>Options: tabs and groups below; within a group, options appear in declaration order.</summary>
    [FileLocation(nameof(RealisticEMS))]
    [SettingsUIKeyboardAction(TeachSpotAction, ActionType.Button, Usages.kDefaultUsage, Usages.kToolUsage)]
    [SettingsUIKeyboardAction(RotateSpotAction, ActionType.Button, Usages.kDefaultUsage, Usages.kToolUsage)]
    [SettingsUIKeyboardAction(ForgetSpotAction, ActionType.Button, Usages.kDefaultUsage, Usages.kToolUsage)]
    [SettingsUIKeyboardAction(UndoRouteAction, ActionType.Button, Usages.kDefaultUsage, Usages.kToolUsage)]
    [SettingsUIKeyboardAction(RedoRouteAction, ActionType.Button, Usages.kDefaultUsage, Usages.kToolUsage)]
    [SettingsUITabOrder(Dispatch, Scene, Driving, General, Logs)]
    [SettingsUIGroupOrder(Hospitals, Depots, Calls, Volunteer, Police, Care, Doctor, Parking, WayAhead, Lanes, Corridor, Siren, About, Sharing, Logging)]
    [SettingsUIShowGroupName(Hospitals, Depots, Calls, Volunteer, Police, Care, Doctor, Parking, WayAhead, Lanes, Corridor, Siren, About, Sharing, Logging)]
    public class Setting : ModSetting
    {
        public const string Dispatch = "Dispatch", Scene = "Scene", Driving = "Driving", General = "General";
        public const string Hospitals = "Hospitals", Depots = "Depots", Calls = "Calls", Volunteer = "Volunteer", Police = "Police";
        public const string Care = "Care", Doctor = "Doctor", Parking = "Parking";
        public const string WayAhead = "WayAhead", Lanes = "Lanes", Corridor = "Corridor", Siren = "Siren";
        public const string About = "About";
        /// <summary>Tab id is "&lt;page id&gt;.Logs" = "RealisticEMS.RealisticEMS.Setting.Logs"; crash.tsx selects it by that id.</summary>
        public const string Logs = "Logs", Sharing = "Sharing", Logging = "Logging";

        public Setting(IMod mod) : base(mod) { SetDefaults(); } // ModSetting does not call it

        // ---- Dispatch ----

        /// <summary>Full hospitals are not offered as transport targets.</summary>
        [SettingsUISection(Dispatch, Hospitals)]
        public bool RejectFullHospitals { get; set; }

        /// <summary>Ward plans and skill tree (Wards.cs). Off by default while in beta; the setup and "what's new" screens offer it.</summary>
        [SettingsUISection(Dispatch, Hospitals)]
        public bool WardPlanning { get; set; }

        [SettingsUISection(Dispatch, Hospitals)]
        [SettingsUISlider(min = 25, max = 200, step = 25, unit = "percentage")]
        public int HospitalBedPercent { get; set; }

        /// <summary>Hospitals stop sending ambulances while at least one depot exists.</summary>
        [SettingsUISection(Dispatch, Depots)]
        public bool OnlyDepotsDispatch { get; set; }

        /// <summary>Returning ambulances are not available until parked at their home depot.</summary>
        [SettingsUISection(Dispatch, Depots)]
        public bool AvailableOnlyAtDepot { get; set; }

        [SettingsUISection(Dispatch, Depots)]
        [SettingsUISlider(min = 1, max = 40, step = 1)]
        public int DepotAmbulances { get; set; }

        /// <summary>Fire stations also house ambulances (StationFleetSystem); they respond wherever they are closest.</summary>
        [SettingsUISection(Dispatch, Depots)]
        public bool FireStationAmbulances { get; set; }

        /// <summary>Ambulances per fire station unless set by its building-panel slider; taken from the fire engine slots.</summary>
        [SettingsUISection(Dispatch, Depots)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(FireStationAmbulances), true)]
        [SettingsUISlider(min = 0, max = 10, step = 1)]
        public int FireStationAmbulanceDefault { get; set; }

        /// <summary>Callsign + AMPDS code as ambulance name.</summary>
        [SettingsUISection(Dispatch, Calls)]
        public bool ShowUnitNames { get; set; }

        /// <summary>How severe calls are coded (share of Delta/Echo).</summary>
        [SettingsUISection(Dispatch, Calls)]
        public CallMix CallMix { get; set; }

        /// <summary>How many sick/injured calls happen compared to vanilla (CallVolumeSystem).</summary>
        [SettingsUISection(Dispatch, Calls)]
        public CallVolume CallVolume { get; set; }

        /// <summary>Calls follow the clock: per AMPDS protocol, weekday/weekend and hour (CallCurves, CallVolumeSystem).</summary>
        [SettingsUISection(Dispatch, Calls)]
        public bool TimeOfDayCalls { get; set; }

        /// <summary>Burning buildings get an alarm level: more engines and police by building type and street (FireAlarmSystem).</summary>
        [SettingsUISection(Dispatch, Calls)]
        public bool EnableFireAlarms { get; set; }

        /// <summary>Close the burning building's street to through traffic (FireAlarmSystem cordon).</summary>
        [SettingsUISection(Dispatch, Calls)]
        public bool CloseStreetAtFire { get; set; }

        /// <summary>Response minutes a call waits for an ambulance of its own city before any other may come, per level (Cities.WaitMinutes).</summary>
        [SettingsUISection(Dispatch, Calls)]
        [SettingsUISlider(min = 0, max = 20, step = 1)]
        public int CityWaitEcho { get; set; }

        [SettingsUISection(Dispatch, Calls)]
        [SettingsUISlider(min = 0, max = 20, step = 1)]
        public int CityWaitDelta { get; set; }

        [SettingsUISection(Dispatch, Calls)]
        [SettingsUISlider(min = 0, max = 20, step = 1)]
        public int CityWaitCharlie { get; set; }

        [SettingsUISection(Dispatch, Calls)]
        [SettingsUISlider(min = 0, max = 20, step = 1)]
        public int CityWaitBravo { get; set; }

        [SettingsUISection(Dispatch, Calls)]
        [SettingsUISlider(min = 0, max = 20, step = 1)]
        public int CityWaitAlpha { get; set; }

        /// <summary>Fire stations ignore their district assignment: the closest station responds (UnitNamingSystem.ClearFireDistricts).</summary>
        [SettingsUISection(Dispatch, Calls)]
        public bool FireIgnoreDistricts { get; set; }

        /// <summary>Game minutes the first engine needs on scene (size-up, water supply, hose lines) before the attack starts.</summary>
        [SettingsUISlider(min = 0, max = 15, step = 1)]
        [SettingsUISection(Dispatch, Calls)]
        public int FireSetupMinutes { get; set; }

        /// <summary>Fire helicopters only for wildfires (FireAlarmSystem.FireHelisOnlyForWildfires).</summary>
        [SettingsUISection(Dispatch, Calls)]
        public bool FireHelisWildfireOnly { get; set; }


        /// <summary>Game minutes a volunteer fire station needs before its vehicles leave (StationFleetSystem.Turnout), +-30%.</summary>
        [SettingsUISection(Dispatch, Volunteer)]
        [SettingsUISlider(min = 1, max = 15, step = 1)]
        public int VolunteerTurnoutMinutes { get; set; }

        /// <summary>Upkeep of a volunteer fire station in percent of the normal one (StationFleetSystem.Refund).</summary>
        [SettingsUISection(Dispatch, Volunteer)]
        [SettingsUISlider(min = 0, max = 100, step = 5, unit = "percentage")]
        public int VolunteerUpkeepPercent { get; set; }

        /// <summary>Volunteer fire stations sound the disaster warning siren on an alarm (StationSiren).</summary>
        [SettingsUISection(Dispatch, Volunteer)]
        public bool VolunteerSiren { get; set; }

        // ---- Police (PoliceDispatchSystem) ----

        /// <summary>Police and crime overhaul switched off (Mod.PoliceOverhaul): its options are hidden callers check Mod.PoliceOverhaul.</summary>
        [SettingsUIHidden] public bool PoliceOff => !Mod.PoliceOverhaul;

        /// <summary>Police calls get priorities P0-P4 and the mod picks the cars: P1/P2 patrol + free, P3/P4 free only (P4 without blue lights), P0 pulls from P2-P4 calls.</summary>
        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        public bool PoliceDispatch { get; set; }

        /// <summary>12 hour shifts: an injured crew is back after 12 instead of 24 game hours, but each car needs 8 instead of 6 officers.</summary>
        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(PoliceDispatch), true)]
        public bool PoliceShift12h { get; set; }

        /// <summary>Chance per car and P0/P1 call that an officer gets hurt, in per mille.</summary>
        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        [SettingsUISlider(min = 0, max = 50, step = 1)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(PoliceDispatch), true)]
        public int PoliceInjuryPermille { get; set; }

        /// <summary>An arrest on scene calls a prison van (EU/US by city theme) from the nearest prison: it takes the prisoner to the station and the patrol car is free.</summary>
        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(PoliceDispatch), true)]
        public bool PoliceTransporter { get; set; }

        /// <summary>Crime scenes become shoplifting, burglary, assault, vandalism... by building and hour (CrimeTypes), with victims and damage.</summary>
        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(PoliceDispatch), true)]
        public bool CrimeTypes { get; set; }

        /// <summary>Manhunt for escaped criminals (ManhuntSystem): chance in percent that the search finds them.</summary>
        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        [SettingsUISlider(min = 0, max = 100, step = 5)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(PoliceDispatch), true)]
        public int ManhuntCatchPercent { get; set; }

        /// <summary>Average search time in game minutes before a found criminal is arrested at their location.</summary>
        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        [SettingsUISlider(min = 10, max = 120, step = 5)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(PoliceDispatch), true)]
        public int ManhuntMinutes { get; set; }

        /// <summary>Cars sent to the scene when the search finds the criminal.</summary>
        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        [SettingsUISlider(min = 1, max = 6, step = 1)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(PoliceDispatch), true)]
        public int ManhuntCars { get; set; }

        /// <summary>Police personnel costs, charged every game hour: base upkeep per station plus a cost per officer (both per game day).</summary>
        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        public bool PolicePersonnelCosts { get; set; }

        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        [SettingsUISlider(min = 0, max = 10000, step = 250)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(PolicePersonnelCosts), true)]
        public int PoliceStationUpkeep { get; set; }

        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        [SettingsUISlider(min = 0, max = 1000, step = 10)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(PolicePersonnelCosts), true)]
        public int PoliceOfficerCost { get; set; }

        /// <summary>Patrol routes per police station (PatrolRouteSystem); only route cars patrol.</summary>
        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        public bool PatrolRoutes { get; set; }

        /// <summary>Extra crime on top of vanilla (CrimePressureSystem).</summary>
        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        public CrimeDifficulty CrimeDifficulty { get; set; }

        /// <summary>Upkeep per patrol route and game day.</summary>
        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        [SettingsUISlider(min = 0, max = 5000, step = 100)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(PatrolRoutes), true)]
        public int PatrolRouteUpkeep { get; set; }

        /// <summary>Cost per route car and game hour on the road (fuel, overtime).</summary>
        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        [SettingsUISlider(min = 0, max = 500, step = 10)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(PatrolRoutes), true)]
        public int PatrolCarHourCost { get; set; }

        // ---- On scene ----

        /// <summary>Game minutes an ambulance cares for the patient on scene before loading. 0 = vanilla.</summary>
        [SettingsUISection(Scene, Care)]
        [SettingsUISlider(min = 0, max = 180, step = 5)]
        public int OnSceneMinutes { get; set; }

        /// <summary>Response time (15 min town / 20 min rural) affects household and city wellbeing.</summary>
        [SettingsUISection(Scene, Care)]
        public bool ResponseWellbeing { get; set; }

        /// <summary>Cardiac arrest calls: survival drops per minute until the first ambulance arrives.</summary>
        [SettingsUISection(Scene, Care)]
        public bool ArrestSurvival { get; set; }

        [SettingsUISection(Scene, Care)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(ArrestSurvival), true)]
        [SettingsUISlider(min = 0, max = 100, step = 5, unit = Game.UI.Unit.kPercentage)]
        public int BystanderCprPercent { get; set; }

        /// <summary>Experimental emergency doctor cars from hospitals.</summary>
        [SettingsUISection(Scene, Doctor)]
        public bool EnableNef { get; set; }

        [SettingsUISection(Scene, Doctor)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(EnableNef), true)]
        [SettingsUISlider(min = 1, max = 5, step = 1)]
        public int NefPerHospital { get; set; }

        /// <summary>Game minutes.</summary>
        [SettingsUISection(Scene, Doctor)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(EnableNef), true)]
        [SettingsUISlider(min = 0, max = 120, step = 5)]
        public int NefMaxWaitMinutes { get; set; }

        /// <summary>Experimental rescue helicopter from hospitals with a medical helicopter.</summary>
        [SettingsUISection(Scene, Doctor)]
        public bool EnableHelicopter { get; set; }

        [SettingsUISection(Scene, Parking)]
        public bool ParkOnSidewalk { get; set; }

        [SettingsUISection(Scene, Parking)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(ParkOnSidewalk), true)]
        public bool ParkAtCrossing { get; set; }

        // Teaching scene spots (SidewalkParkingSystem.Teach): selected on-scene vehicle -> cursor / rotate / forget.
        public const string TeachSpotAction = "TeachSpot", RotateSpotAction = "RotateSpot", ForgetSpotAction = "ForgetSpot";

        [SettingsUISection(Scene, Parking)]
        [SettingsUIKeyboardBinding(BindingKeyboard.D, TeachSpotAction, ctrl: true)]
        public ProxyBinding TeachSpotBinding { get; set; }

        [SettingsUISection(Scene, Parking)]
        [SettingsUIKeyboardBinding(BindingKeyboard.R, RotateSpotAction, ctrl: true)]
        public ProxyBinding RotateSpotBinding { get; set; }

        [SettingsUISection(Scene, Parking)]
        [SettingsUIKeyboardBinding(BindingKeyboard.Delete, ForgetSpotAction, ctrl: true)]
        public ProxyBinding ForgetSpotBinding { get; set; }

        // Patrol route drawing tool (PatrolRouteToolSystem).
        public const string UndoRouteAction = "UndoRoute", RedoRouteAction = "RedoRoute";

        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        [SettingsUIKeyboardBinding(BindingKeyboard.Z, UndoRouteAction, ctrl: true)]
        public ProxyBinding UndoRouteBinding { get; set; }

        [SettingsUISection(Dispatch, Police)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(PoliceOff))]
        [SettingsUIKeyboardBinding(BindingKeyboard.Y, RedoRouteAction, ctrl: true)]
        public ProxyBinding RedoRouteBinding { get; set; }

        // ---- Emergency driving ----

        [SettingsUISection(Driving, WayAhead)]
        public bool PushBlockers { get; set; }

        [SettingsUISection(Driving, WayAhead)]
        public bool ClearRedLight { get; set; }

        [SettingsUISection(Driving, WayAhead)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(ClearRedLight), true)]
        [SettingsUISlider(min = 1, max = 5, step = 1)]
        public int ClearRedLightMaxCars { get; set; }

        [SettingsUISection(Driving, Corridor)]
        public bool EmergencyCorridor { get; set; }

        [SettingsUISection(Driving, Corridor)]
        public bool CorridorV2 { get; set; }

        /// <summary>Pass a queue on the dedicated tram track beside the lane; trams stop (Driving/TramTrack.cs).</summary>
        [SettingsUISection(Driving, Corridor)]
        public bool TramTrackOvertake { get; set; }

        /// <summary>Corridor v2: buses pass a queue on the dedicated tram track beside their lane, taxis never (Driving/BusTrack.cs).</summary>
        [SettingsUISection(Driving, Corridor)]
        public bool BusTramTrack { get; set; }

        /// <summary>Cars stopped for an emergency vehicle pull into a free parking space beside them (Driving/ParkAside.cs).</summary>
        [SettingsUISection(Driving, Corridor)]
        public bool CarsPullIntoParking { get; set; }

        /// <summary>Siren only in a jam/corridor, on the oncoming lane and at a red light; lights stay on (Driving/Siren.cs).</summary>
        [SettingsUISection(Driving, Siren)]
        public bool SirenOnlyWhenNeeded { get; set; }

        /// <summary>Set when the setup screen (UI/src/mods/intro.tsx) was closed; until then it opens on every game load.</summary>
        [SettingsUIHidden]
        public bool IntroSeen { get; set; }

        /// <summary>Set when the tutorial (UI/src/mods/tour.tsx) was finished or skipped; restart clears it. Not localStorage: the game does not keep that.</summary>
        [SettingsUIHidden]
        public bool TourDone { get; set; }

        /// <summary>Panel look and layout (dark mode, theme, home layout, map filters) as one JSON object, written by UI/src/mods/store.ts.</summary>
        [SettingsUIHidden]
        public string UiStore { get; set; } = "{}";

        /// <summary>Ambulances/helicopters based at map-edge outside connections may respond (OutsideEmsSystem). Default = vanilla.</summary>
        [SettingsUIHidden]
        public bool OutsideEms { get; set; }

        /// <summary>Outside-connection hospitals may receive patients from ambulances and helicopters (HospitalSelectionSystem). Default = vanilla.</summary>
        [SettingsUIHidden]
        public bool OutsideHospitals { get; set; }

        /// <summary>Version whose "what's new" screen (UI/src/mods/news.tsx) was closed; empty = never.</summary>
        [SettingsUIHidden]
        public string LastSeenVersion { get; set; }

        // ---- General ----

        /// <summary>Read-only; shown as text in Options.</summary>
        /// <summary>Text language of the mod; Game follows the game language. Also picked on the setup screen (intro.tsx).</summary>
        [SettingsUISection(General, About)]
        public ModLanguage Language
        {
            get => m_Language;
            set { if (m_Language == value) return; m_Language = value; GameManager.instance?.localizationManager?.ReloadActiveLocale(); }
        }
        private ModLanguage m_Language;

        /// <summary>Side of the app rail in the dispatch panel (home.tsx); false = left.</summary>
        [SettingsUISection(General, About)]
        public bool RailRight { get; set; }

        /// <summary>Keeps finished calls (last 500, saved with the city) so the dispatch search can find them (CallLog.cs).</summary>
        [SettingsUISection(General, About)]
        public bool KeepCallHistory { get; set; }

        [SettingsUISection(General, About)]
        public string Version => typeof(Setting).Assembly.GetName().Version.ToString();

        // ---- Errors & logs (the crash notification, crash.tsx, opens this tab) ----

        /// <summary>Button: opens the bug report / Discord page (news.tsx); in the main menu it opens the invite directly.</summary>
        [SettingsUISection(Logs, Sharing)]
        [SettingsUIButton]
        public bool ReportBugs { set { if (DispatchUISystem.OpenBugReportHook != null) DispatchUISystem.OpenBugReportHook(); else UnityEngine.Application.OpenURL("https://discord.gg/w4QpAV9GT4"); } }

        /// <summary>Button: writes a filtered JSON report (LogExport.RunQuick).</summary>
        [SettingsUISection(Logs, Sharing)]
        [SettingsUIButton]
        public bool ExportQuickReport { set => LogExport.RunQuick(); }

        /// <summary>Button: copies the log into an export folder (LogExport).</summary>
        [SettingsUISection(Logs, Sharing)]
        [SettingsUIButton]
        public bool ExportLog { set => LogExport.Run(); }

        /// <summary>Station naming rules (UnitNamingSystem.Apply), edited with the block builder on the dispatch window's Callsigns page.</summary>
        [SettingsUISection(Dispatch, Calls)][SettingsUIHidden] public string NameRulePolice { get; set; }
        [SettingsUISection(Dispatch, Calls)][SettingsUIHidden] public string NameRuleAmbulance { get; set; }
        [SettingsUISection(Dispatch, Calls)][SettingsUIHidden] public string NameRuleFire { get; set; }
        /// <summary>Fire AAO table, see FireAao; empty = defaults.</summary>
        [SettingsUIHidden] public string FireAao { get; set; }
        /// <summary>Call time curves, see CallCurves; empty = defaults.</summary>
        [SettingsUIHidden] public string CallCurves { get; set; }

        /// <summary>Button: generates a callsign for every station from its place name, replacing existing ones (UnitNamingSystem.RenameAll).</summary>
        [SettingsUISection(Dispatch, Calls)]
        [SettingsUIButton]
        [SettingsUIConfirmation]
        public bool RenameAllStations { set => Unity.Entities.World.DefaultGameObjectInjectionWorld?.GetOrCreateSystemManaged<UnitNamingSystem>().RenameAll(); }

        /// <summary>Most verbose level written to Logs/RealisticEMS.log (see Log).</summary>
        [SettingsUISection(Logs, Logging)]
        public LogLevel LogLevel
        {
            get => Log.MaxLevel;
            set => Log.MaxLevel = value;
        }

        /// <summary>RUST_LOG-style per-module overrides, e.g. "helicopter=trace,driving=debug" (see Log.Filter).</summary>
        [SettingsUISection(Logs, Logging)]
        [SettingsUITextInput]
        public string LogFilter
        {
            get => Log.Filter;
            set => Log.Filter = value;
        }

        /// <summary>Unlocks the Debug page in the dispatch window (DispatchUISystem.DebugUnlocked).</summary>
        [SettingsUISection(General, About)]
        [SettingsUITextInput]
        public string DebugPassword { get; set; }
        public const string DebugPasswordValue = "ems-debug";

        public override void SetDefaults()
        {
            RejectFullHospitals = true;
            WardPlanning = false;
            OutsideEms = false;
            OutsideHospitals = false;
            AvailableOnlyAtDepot = true;
            OnlyDepotsDispatch = true;
            ShowUnitNames = true;
            NameRulePolice = NameRuleAmbulance = NameRuleFire = UnitNamingSystem.DefaultRule;
            CallMix = CallMix.Realistic;
            CallVolume = CallVolume.Balanced;
            TimeOfDayCalls = true;
            CallCurves = "";
            EnableNef = true;
            NefPerHospital = 2;
            NefMaxWaitMinutes = 30;
            EnableHelicopter = false;
            EnableFireAlarms = true;
            PoliceDispatch = true;
            PoliceShift12h = false;
            PoliceTransporter = false;
            CrimeTypes = true;
            PoliceInjuryPermille = 5;
            ManhuntCatchPercent = 70;
            ManhuntMinutes = 40;
            ManhuntCars = 3;
            PolicePersonnelCosts = true;
            PoliceStationUpkeep = 1500;
            PoliceOfficerCost = 100;
            PatrolRoutes = true;
            CrimeDifficulty = CrimeDifficulty.Medium;
            PatrolRouteUpkeep = 800;
            PatrolCarHourCost = 40;
            CloseStreetAtFire = true;
            FireSetupMinutes = 5;
            CityWaitEcho = 0; CityWaitDelta = 1; CityWaitCharlie = 3; CityWaitBravo = 6; CityWaitAlpha = 10;
            FireHelisWildfireOnly = true;
            OnSceneMinutes = 60;
            ResponseWellbeing = true;
            ArrestSurvival = true;
            BystanderCprPercent = 40;
            ParkOnSidewalk = true;
            ParkAtCrossing = true;
            PushBlockers = true;
            EmergencyCorridor = true;
            CorridorV2 = false;
            TramTrackOvertake = true;
            BusTramTrack = true;
            CarsPullIntoParking = true;
            ClearRedLight = true;
            ClearRedLightMaxCars = 2;
            SirenOnlyWhenNeeded = false;
            LogLevel = LogLevel.Info;
            LogFilter = "";
            DebugPassword = "";
            DepotAmbulances = 10;
            FireStationAmbulances = false;
            FireStationAmbulanceDefault = 1;
            VolunteerTurnoutMinutes = 5;
            VolunteerUpkeepPercent = 25;
            VolunteerSiren = true;
            HospitalBedPercent = 100;
        }
    }

    /// <summary>Options and asset texts. Registered for en-US, de-DE, fr-FR and es-ES; other game languages fall back to en-US.
    /// Setting.Language overrides the language of every source (it reloads the locale when changed).</summary>
    public class Locale : IDictionarySource
    {
        private readonly Setting m_Setting;
        private readonly string m_LocaleId;
        public Locale(Setting setting, string localeId) { m_Setting = setting; m_LocaleId = localeId; }

        private string T(string de, string en) => I18n.Tr(I18n.LangFor(m_LocaleId), de, en);

        public IEnumerable<KeyValuePair<string, string>> ReadEntries(IList<IDictionaryEntryError> errors, Dictionary<string, int> indexCounts)
        {
            var d = new Dictionary<string, string>
            {
                { m_Setting.GetSettingsLocaleID(), T("Realistic Emergency Services", "Realistic Emergency Services") },
                { "RealisticEMS.Lang", I18n.LangFor(m_LocaleId) }, // read by the UI (i18n.ts) to pick its language
                { "SelectedInfoPanel.VEHICLE_STATES[OnScene]", T("Am Einsatzort", "On scene") }, // VehicleStateSection
                { "Assets.NAME[" + DepotPrefabSystem.DepotName + "]", T("Rettungswache", "Ambulance Depot") },
                { "Assets.DESCRIPTION[" + DepotPrefabSystem.DepotName + "]", T(
                    "Rettungswache ohne Betten. Beherbergt viele RTW, die Patienten ins nächste Spital mit freien Betten bringen.",
                    "Ambulance station without beds. Houses many ambulances that bring patients to the nearest hospital with free capacity.") },
                { "Assets.NAME[" + AmbulanceStationPrefabSystem.StationName + "]", T("Rettungswache (klein)", "Small Ambulance Station") },
                { "Assets.DESCRIPTION[" + AmbulanceStationPrefabSystem.StationName + "]", T(
                    "Kleine Rettungswache mit einem Fahrzeug: RTW oder (nur Deutsch) NAW, ein RTW mit Notarzt, der vor allem zu D- und Echo-Einsätzen fährt.",
                    "Small ambulance station with one vehicle: an ambulance or (German only) a NAW, an ambulance with emergency doctor that mainly takes D and Echo calls.") },
                { "Assets.NAME[" + AmbulanceStationPrefabSystem.UpgradeName + "]", T("Fahrzeughalle", "Vehicle Garage") },
                { "Assets.DESCRIPTION[" + AmbulanceStationPrefabSystem.UpgradeName + "]", T(
                    "Platz für 3 weitere RTW (4 insgesamt).", "Room for 3 more ambulances (4 in total).") },
                { "Policy.TITLE[" + FirstresponderSystem.Name + "]", "Firstresponder App" },
                { "Policy.DESCRIPTION[" + FirstresponderSystem.Name + "]", T(
                    "Freiwillige (17 bis 65 Jahre), die in diesem Distrikt wohnen, werden bei einem Notfall im Umkreis von 300 m Luftlinie alarmiert und beginnen bei Herzstillstand nach rund 4 Minuten mit der Reanimation.",
                    "Volunteers aged 17 to 65 who live in this district are alerted to emergencies within 300 m as the crow flies and start CPR on a cardiac arrest after about 4 minutes.") },
                { "Assets.NAME[" + ServiceAreaPrefabSystem.CityName + "]", T("Stadt", "City") },
                { "Assets.DESCRIPTION[" + ServiceAreaPrefabSystem.CityName + "]", T(
                    "Zeichne eine Stadt um mehrere Bezirke. RTW bleiben in ihrer Stadt, außer eine Spezialklinik wird gebraucht oder die Städte teilen. Patienten kommen möglichst in ein Spital in der Stadt des Einsatzes. Klicke auf den Namen, um das einzustellen. Darf Bezirke und Parks überdecken, aber keine andere Stadt.",
                    "Draw a city around several districts. Ambulances stay in their city unless a special clinic is needed or the cities share. Patients go to a hospital in the city of the call if possible. Click its name to set this up. It may cross districts and parks, but not another city.") },
                { "Assets.NAME[" + ServiceAreaPrefabSystem.EmsName + "]", T("Einsatzgebiet", "Emergency Service Area") },
                { "Assets.DESCRIPTION[" + ServiceAreaPrefabSystem.EmsName + "]", T(
                    "Zeichne das Gebiet, zu dem Rettungs-, Polizei- und Feuerwachen gehören. Es darf Bezirke, Parks und Städte überdecken, aber kein anderes Einsatzgebiet.",
                    "Draw the area that ambulances, police and fire stations belong to. It may cross districts, parks and cities, but not another emergency service area.") },
                { "Assets.NAME[" + PatrolLinePrefabSystem.Name + "]", T("Streifenroute", "Patrol Route") },
                { "Assets.DESCRIPTION[" + PatrolLinePrefabSystem.Name + "]", T(
                    "Zeichne eine Streifenroute wie eine Buslinie: Polizeiwache anklicken, dann Strassen als Wegpunkte. Ein Klick auf den ersten Wegpunkt schliesst die Route. Fahrzeuge, Zeiten und Fahrplan stellst du im Panel der Wache ein.",
                    "Draw a patrol route like a bus line: click a police station, then roads as waypoints. Clicking the first waypoint closes the route. Set cars, hours and timetable in the station panel.") },
            };
            void Opt(string name, string labelDe, string labelEn, string descDe, string descEn)
            {
                d[m_Setting.GetOptionLabelLocaleID(name)] = T(labelDe, labelEn);
                d[m_Setting.GetOptionDescLocaleID(name)] = T(descDe, descEn);
            }

            void Tab(string tab, string de, string en) => d[m_Setting.GetOptionTabLocaleID(tab)] = T(de, en);
            void Group(string group, string de, string en) => d[m_Setting.GetOptionGroupLocaleID(group)] = T(de, en);
            Tab(Setting.Dispatch, "Alarmierung", "Dispatch");
            Tab(Setting.Scene, "Am Einsatzort", "On scene");
            Tab(Setting.Driving, "Einsatzfahrt", "Emergency driving");
            Tab(Setting.General, "Allgemein", "General");
            Tab(Setting.Logs, "Fehler & Protokoll", "Errors & logs");
            Group(Setting.Sharing, "Fehler melden und Feedback", "Report bugs and feedback");
            Group(Setting.Logging, "Protokollierung", "Logging");
            Group(Setting.Hospitals, "Spitäler", "Hospitals");
            Group(Setting.Depots, "Rettungswachen", "Ambulance depots");
            Group(Setting.Calls, "Einsätze", "Calls");
            Group(Setting.Volunteer, "Freiwillige Feuerwehr", "Volunteer fire brigade");
            Group(Setting.Police, "Polizei", "Police");
            Opt(nameof(Setting.PoliceDispatch), "Polizei-Prioritäten P0–P4", "Police priorities P0–P4",
                "Polizeieinsätze bekommen eine Priorität und die Mod wählt die Streifen: P0 (Herzstillstand, Schuss- und Stichverletzung, akuter Angriff) holt die 3 nächsten Wagen, auch von P2–P4-Einsätzen. P1/P2 nehmen Streifen und freie Wagen, nie von anderen Einsätzen. P3/P4 nur freie Wagen von der Wache, P4 ohne Sondersignal. Jeder Einsatz dauert je nach Art unterschiedlich lange.",
                "Police calls get a priority and the mod picks the cars: P0 (cardiac arrest, shooting or stabbing, acute attack) takes the 3 nearest cars, even from P2–P4 calls. P1/P2 take patrol and free cars, never from other calls. P3/P4 only free cars from the station, P4 without blue lights. Each call takes a time that depends on its type.");
            Opt(nameof(Setting.PoliceShift12h), "12-Stunden-Schichten", "12 hour shifts",
                "Verletzte Beamte fallen nur 12 statt 24 Spielstunden aus. Dafür braucht jeder Streifenwagen 8 statt 6 Beamte (4 statt 3 Besatzungen) – teurer.",
                "Injured officers are out for 12 instead of 24 game hours. In return every patrol car needs 8 instead of 6 officers (4 instead of 3 crews), which costs more.");
            Opt(nameof(Setting.PoliceTransporter), "Gefangenentransport", "Prisoner transport",
                "Bei einer Festnahme am Einsatzort wird ein Gefangenentransporter vom nächsten Gefängnis gerufen (europäisches oder US-Modell je nach Stadtregion). Er holt den Festgenommenen am Streifenwagen ab und bringt ihn zur Wache; der Streifenwagen ist danach sofort frei. Ohne Gefängnis oder freien Transporter fährt der Streifenwagen den Festgenommenen wie im Spiel selbst.",
                "When someone is arrested on scene, a prison van is called from the nearest prison (European or US model, depending on the city's region). It picks the arrestee up at the patrol car and takes them to the station; the patrol car is free right after. Without a prison or a free van the patrol car drives the arrestee itself like in vanilla.");
            Opt(nameof(Setting.CrimeTypes), "Deliktarten", "Crime types",
                "Tatorte werden je nach Gebäude und Uhrzeit zu Ladendiebstahl, Raub, Einbruch, häuslicher Gewalt, Körperverletzung, Diebstahl oder Sachbeschädigung, jeweils mit eigener Priorität und Dauer. Bei Gewaltdelikten wird manchmal jemand im Gebäude verletzt und der Rettungsdienst alarmiert. Einbruch und Sachbeschädigung kosten die Bewohner oder den Betrieb Geld.",
                "Crime scenes become shoplifting, robbery, burglary, domestic violence, assault, theft or vandalism depending on the building and the time of day, each with its own priority and duration. Violent crimes sometimes hurt someone in the building, and an ambulance is called. Break-ins and vandalism cost the residents or the business money.");
            Opt(nameof(Setting.ManhuntCatchPercent), "Fahndung: Erfolgsquote (%)", "Manhunt: success rate (%)",
                "Entkommt ein Täter, sucht die Polizei nach ihm. Mit dieser Wahrscheinlichkeit wird er gefunden und dort festgenommen, wo er sich gerade aufhält (Gebäude); sonst bleibt er frei.",
                "When a criminal escapes, the police search for them. With this chance they are found and arrested where they are (in a building); otherwise they stay free.");
            Opt(nameof(Setting.ManhuntMinutes), "Fahndung: Suchdauer (Min.)", "Manhunt: search time (min)",
                "Durchschnittliche Spielminuten, bis ein gesuchter Täter gefunden wird (zwischen der Hälfte und dem 1,5-Fachen).",
                "Average game minutes until a wanted criminal is found (between half and one and a half times this).");
            Opt(nameof(Setting.ManhuntCars), "Fahndung: Streifenwagen", "Manhunt: patrol cars",
                "Anzahl Streifenwagen, die zum Fundort fahren, sobald ein gesuchter Täter gefunden wurde.",
                "Number of patrol cars that drive to the spot once a wanted criminal is found.");
            Opt(nameof(Setting.PoliceInjuryPermille), "Verletzungsrisiko (‰)", "Injury risk (‰)",
                "Wahrscheinlichkeit pro Streifenwagen und P0/P1-Einsatz, dass ein Beamter verletzt wird. Der Wagen fällt dann eine Schicht lang aus. 5 ‰ = 1 von 200.",
                "Chance per car and P0/P1 call that an officer gets hurt. The car is then out for one shift. 5 ‰ = 1 in 200.");
            Opt(nameof(Setting.PolicePersonnelCosts), "Personalkosten Polizei", "Police personnel costs",
                "Jede Spielstunde werden Grundkosten pro Wache und Kosten pro Beamten abgebucht (zusätzlich zum Unterhalt des Spiels).",
                "Every game hour a base cost per station and a cost per officer are charged (on top of the game's own upkeep).");
            Opt(nameof(Setting.PoliceStationUpkeep), "Grundkosten pro Wache und Tag", "Base cost per station and day",
                "Fixkosten jeder Polizeiwache pro Spieltag.", "Fixed cost of every police station per game day.");
            Opt(nameof(Setting.PoliceOfficerCost), "Kosten pro Beamten und Tag", "Cost per officer and day",
                "Lohnkosten pro Beamten und Spieltag. 6 Beamte pro Streifenwagen bei 24-h-Schichten, 8 bei 12-h-Schichten.",
                "Wage per officer and game day. 6 officers per patrol car with 24 h shifts, 8 with 12 h shifts.");
            Opt(nameof(Setting.UndoRouteBinding), "Route zeichnen: rückgängig", "Route drawing: undo",
                "Nimmt beim Zeichnen einer Streifenroute die letzte Änderung zurück.", "Takes back the last change while drawing a patrol route.");
            Opt(nameof(Setting.RedoRouteBinding), "Route zeichnen: wiederholen", "Route drawing: redo",
                "Stellt die zurückgenommene Änderung wieder her.", "Restores the change that was taken back.");
            Opt(nameof(Setting.PatrolRoutes), "Streifenrouten", "Patrol routes",
                "Polizeiwachen bekommen Streifenrouten wie ÖV-Linien: im Gebäudemenü 'Neue Route', dann Strassen auf der Karte anklicken. Je Route Fahrzeuge, Betriebszeiten, Dauerstreife oder Fahrplan (alle X Stunden) und Kontrollpunkte. Nur Routenwagen fahren Streife: alle anderen Wagen warten auf der Wache auf Einsätze.",
                "Police stations get patrol routes like transit lines: 'New route' in the building panel, then click roads on the map. Per route: cars, operating hours, continuous patrol or timetable (every X hours) and check stops. Only route cars patrol: every other car waits at its station for calls.");
            Opt(nameof(Setting.CrimeDifficulty), "Kriminalität", "Crime difficulty",
                "Wie schwer Kriminalität niedrig zu halten ist. Mittel: Polizeiabdeckung allein wirkt nur halb so stark, Strassen ohne Streife seit 6 Stunden und die Nacht bringen mehr Kriminalität, und sie weicht in Nachbarstrassen aus, die nicht bestreift werden. Vanilla: wie im Spiel.",
                "How hard it is to keep crime low. Medium: police coverage alone is only half as effective, roads without a patrol for 6 hours and the night bring more crime, and it moves to neighbouring roads that are not patrolled. Vanilla: as in the game.");
            d[m_Setting.GetEnumValueLocaleID(CrimeDifficulty.Vanilla)] = "Vanilla";
            d[m_Setting.GetEnumValueLocaleID(CrimeDifficulty.Easy)] = T("Leicht", "Easy");
            d[m_Setting.GetEnumValueLocaleID(CrimeDifficulty.Medium)] = T("Mittel", "Medium");
            d[m_Setting.GetEnumValueLocaleID(CrimeDifficulty.Hard)] = T("Schwer", "Hard");
            Opt(nameof(Setting.PatrolRouteUpkeep), "Unterhalt pro Route und Tag", "Upkeep per route and day",
                "Fixkosten jeder aktiven Streifenroute pro Spieltag.", "Fixed cost of every active patrol route per game day.");
            Opt(nameof(Setting.PatrolCarHourCost), "Kosten pro Routenwagen und Stunde", "Cost per route car and hour",
                "Treibstoff und Überstunden je Streifenwagen auf einer Route, pro Spielstunde unterwegs.", "Fuel and overtime per patrol car on a route, per game hour on the road.");
            Group(Setting.Care, "Versorgung", "Care");
            Group(Setting.Doctor, "Notarzt (NEF)", "Emergency doctor");
            Group(Setting.Parking, "Parken", "Parking");
            Group(Setting.WayAhead, "Weg freimachen", "Clearing the way");
            Group(Setting.Lanes, "Spuren", "Lanes");
            Group(Setting.Corridor, "Rettungsgasse und Überholen", "Emergency corridor and overtaking");
            Group(Setting.Siren, "Sirene", "Siren");
            Group(Setting.About, "Info", "About");

            Opt(nameof(Setting.Version), "Version", "Version", "Installierte Mod-Version.", "Installed mod version.");
            Opt(nameof(Setting.Language), "Sprache", "Language", "Sprache der Mod-Texte. \"Spiel\" folgt der Spielsprache (Deutsch, Französisch, Spanisch, sonst Englisch).",
                "Language of the mod texts. \"Game\" follows the game language (German, French, Spanish, Russian, otherwise English).");
            Opt(nameof(Setting.KeepCallHistory), "Einsatzverlauf speichern", "Keep call history", "Speichert die letzten 500 abgeschlossenen Einsätze (Rettungsdienst, Polizei, Feuerwehr), damit die Suche der Leitstelle sie findet.", "Keeps the last 500 finished calls (ambulance, police, fire) so the dispatch search can find them.");
            Opt(nameof(Setting.RailRight), "App-Leiste rechts", "App rail on the right", "Zeigt die App-Leiste der Leitstelle rechts statt links.", "Shows the dispatch app rail on the right instead of the left.");
            d[m_Setting.GetEnumValueLocaleID(ModLanguage.Game)] = T("Spiel", "Game");
            d[m_Setting.GetEnumValueLocaleID(ModLanguage.English)] = "English";
            d[m_Setting.GetEnumValueLocaleID(ModLanguage.German)] = "Deutsch";
            d[m_Setting.GetEnumValueLocaleID(ModLanguage.French)] = "Français";
            d[m_Setting.GetEnumValueLocaleID(ModLanguage.Spanish)] = "Español";
            d[m_Setting.GetEnumValueLocaleID(ModLanguage.Russian)] = "Русский";
            Opt(nameof(Setting.RejectFullHospitals), "Volle Spitäler ablehnen", "Reject full hospitals",
                "RTW bringen Patienten nur in Spitäler mit freiem Bett.",
                "Ambulances only transport to hospitals with a free bed.");
            Opt(nameof(Setting.AvailableOnlyAtDepot), "Erst nach Rückkehr verfügbar", "Available only after returning",
                "Zurückfahrende RTW übernehmen keine neuen Einsätze, bis sie wieder an ihrer Wache sind.",
                "Returning ambulances cannot take new calls until they are back at their home station.");
            Opt(nameof(Setting.OnlyDepotsDispatch), "Nur Wachen schicken RTW", "Only depots send ambulances",
                "Spitäler nehmen nur Patienten auf, solange mindestens eine Rettungswache existiert. Ohne Wache schicken die Spitäler wie in Vanilla.",
                "Hospitals only receive patients while at least one Ambulance Depot exists. Without a depot, hospitals dispatch as in vanilla.");
            Opt(nameof(Setting.ShowUnitNames), "Funkrufnamen und Einsatzcodes", "Unit callsigns and call codes",
                "Benennt RTW 'RTW <Wache>-<Nr>' und zeigt AMPDS-Code und Status des laufenden Einsatzes.",
                "Names ambulances 'AMB <station>-<nr>' and shows the AMPDS code and status of their current call.");
            Opt(nameof(Setting.RenameAllStations), "Alle Wachen automatisch benennen", "Rename all stations automatically",
                "Vergibt jeder Wache, jedem Spital und jedem Polizeirevier eine Kennung aus dem Ortsnamen (PD-, RTW-, HLF-). Überschreibt eigene Kennungen.",
                "Gives every station, hospital and police station a callsign from its place name (PD-, AMB-, FIRE-). Overwrites callsigns you set yourself.");
            Opt(nameof(Setting.CallMix),"Schweregrad der Einsätze", "Call severity mix",
                "Wie oft Einsätze als Delta/Echo (mit NEF, Polizei, Feuerwehr) codiert werden. Realistisch: meist Alpha-Charlie wie im echten Leitstellenalltag. Ausgewogen: mehr Charlie/Delta. Dramatisch: überwiegend Delta. Gilt für neue Einsätze.",
                "How often calls are coded Delta/Echo (with doctor, police, fire). Realistic: mostly Alpha-Charlie like a real dispatch centre. Balanced: more Charlie/Delta. Dramatic: mostly Delta. Applies to new calls.");
            d[m_Setting.GetEnumValueLocaleID(CallMix.Realistic)] = T("Realistisch", "Realistic");
            d[m_Setting.GetEnumValueLocaleID(CallMix.Balanced)] = T("Ausgewogen", "Balanced");
            d[m_Setting.GetEnumValueLocaleID(CallMix.Dramatic)] = T("Dramatisch", "Dramatic");
            Opt(nameof(Setting.CallVolume), "Anzahl der Einsätze", "Number of calls",
                "Wie viele Kranken- und Verletztenmeldungen es gibt. Wenige: etwa ein Viertel von Vanilla. Ausgewogen: etwa halb so viele wie Vanilla. Viele: wie Vanilla. Todesfälle sind nicht betroffen.",
                "How many sick and injured calls happen. Few: about a quarter of vanilla. Balanced: about half of vanilla. Many: as vanilla. Deaths are not affected.");
            d[m_Setting.GetEnumValueLocaleID(CallVolume.Few)] = T("Wenige", "Few");
            d[m_Setting.GetEnumValueLocaleID(CallVolume.Balanced)] = T("Ausgewogen", "Balanced");
            d[m_Setting.GetEnumValueLocaleID(CallVolume.Many)] = T("Viele", "Many");
            Opt(nameof(Setting.TimeOfDayCalls), "Einsätze nach Tageszeit", "Calls by time of day",
                "Einsätze folgen Uhrzeit und Wochentag: mehr Verkehrsunfälle im Berufsverkehr, mehr Kranke am Morgen und Abend. Die Kurven pro Einsatzart lassen sich in der Leitstelle unter Einstellungen › Einsatzzeiten ändern. Über 100% entstehen zusätzliche Einsätze.",
                "Calls follow the clock and the weekday: more traffic accidents in rush hour, more sick people in the morning and evening. Edit the curve of each call type in the dispatch panel under Settings › Call times. Above 100% extra calls are created.");
            Opt(nameof(Setting.WardPlanning), "Stationsplanung und Skill-Baum (Beta)", "Ward planning and skill tree (beta)",
                "Zeichne die Stationen jedes Spitals Stockwerk für Stockwerk und schalte Spezialstationen mit Forschungspunkten aus abgeschlossenen Einsätzen frei. Bau und Betrieb der Stationen kosten Geld. Aus: Spitäler haben nur eine Bettenzahl. Gezeichnete Pläne bleiben erhalten.",
                "Draw each hospital's wards floor by floor and unlock specialist wards with research points from completed calls. Building and running wards costs money. Off: hospitals only have a number of beds. Drawn plans are kept.");
            Opt(nameof(Setting.HospitalBedPercent), "Bettenkapazität der Spitäler", "Hospital bed capacity",
                "100% ist ausgewogen: etwa 60 Betten für ein Spital und 20 für eine Klinik (im Basisspiel 500 und 100). Wirkt sofort.",
                "100% is balanced: about 60 beds for a hospital and 20 for a clinic (the base game has 500 and 100). Applies immediately.");
            Opt(nameof(Setting.EnableNef), "Notarzt (NEF) aus Spitälern (experimentell)", "Emergency doctor cars from hospitals (experimental)",
                "Spitäler schicken Notarzt-Einsatzfahrzeuge bei Codes mit NEF, oder wenn der RTW vor Ort nachfordert. Der NEF begleitet je nach Lage den RTW ins Spital oder ist nach dessen Abfahrt frei.",
                "Hospitals send emergency doctor cars for codes that need a doctor, or when the ambulance on scene requests one. Depending on the case, the doctor escorts the ambulance to hospital or is free once it leaves.");
            Opt(nameof(Setting.NefPerHospital), "NEF pro Spital", "Doctor cars per hospital",
                "Wie viele Notärzte ein Spital gleichzeitig im Einsatz haben kann.",
                "How many emergency doctors a hospital can have out at the same time.");
            Opt(nameof(Setting.NefMaxWaitMinutes), "RTW wartet max. auf NEF (Spielminuten)", "Max. ambulance wait for doctor (game minutes)",
                "Ist der RTW zuerst vor Ort, wartet er so lange auf den Notarzt, bevor er die Versorgung allein beginnt. Zählt ab Ankunft, nicht ab Alarmierung.",
                "If the ambulance arrives first, it waits this long for the doctor before starting care alone. Counted from arrival, not from dispatch.");
            Opt(nameof(Setting.EnableFireAlarms), "Brandalarm-Stufen", "Fire alarm levels",
                "Brennende Gebäude bekommen je nach Gebäudetyp und Strasse mehr Löschfahrzeuge und Polizei. Brennt es nach 20 Spielminuten noch, wird nachalarmiert.",
                "Burning buildings get more engines and police depending on building type and street. Still burning after 20 game minutes: next alarm.");
            Opt(nameof(Setting.CloseStreetAtFire), "Strasse bei Brand sperren", "Close street at fires",
                "Die Polizei sperrt die Strasse des brennenden Gebäudes an beiden Enden. Durchgangsverkehr fährt eine Umleitung, Einsatzfahrzeuge und Anwohner kommen weiter durch. Busse lassen nicht erreichbare Haltestellen aus; ohne erreichbare Haltestelle warten sie vor der Sperre.",
                "Police close the burning building's street at both ends. Through traffic takes a detour; emergency vehicles and residents still get through. Buses skip stops they cannot reach; with no stop left they wait before the closure.");
            foreach (var (name, level) in new[] { (nameof(Setting.CityWaitEcho), "Echo"), (nameof(Setting.CityWaitDelta), "Delta"), (nameof(Setting.CityWaitCharlie), "Charlie"), (nameof(Setting.CityWaitBravo), "Bravo"), (nameof(Setting.CityWaitAlpha), "Alpha") })
                Opt(name, "Warten auf eigenen RTW: " + level + " (Minuten)", "Wait for own ambulance: " + level + " (minutes)",
                    "So lange wartet ein Einsatz auf einen RTW der eigenen Stadt. Danach kommt der nächste freie RTW, auch wenn die Städte nicht teilen. Alpha gilt auch für Omega.",
                    "How long a call waits for an ambulance of its own city. After that the nearest free ambulance comes, even if the cities do not share. Alpha also applies to Omega.");
            Opt(nameof(Setting.FireIgnoreDistricts), "Nächste Wache rückt aus", "Closest station responds",
                "Feuerwachen ignorieren ihre Bezirkszuweisung, es fährt immer die nächste Wache. Achtung: bestehende Bezirkszuweisungen von Feuerwachen werden dabei gelöscht.",
                "Fire stations ignore their district assignment, the closest station always responds. Note: existing district assignments of fire stations are removed.");
            Opt(nameof(Setting.FireSetupMinutes), "Aufbauzeit (Minuten)", "Setup time (minutes)",
                "So lange erkundet die erste Einheit, baut die Wasserversorgung auf und verlegt Schläuche, bevor der Löschangriff beginnt. Bis dahin brennt das Feuer unverändert weiter.",
                "How long the first unit sizes up, sets up water supply and lays hose lines before the attack starts. Until then the fire keeps burning.");
            Opt(nameof(Setting.FireHelisWildfireOnly), "Löschhubschrauber nur bei Waldbrand", "Fire helicopters only for wildfires",
                "Löschhubschrauber bleiben in der Basis, solange kein Wald- oder Flächenbrand brennt.",
                "Fire helicopters stay at base while no wildfire is burning.");
            Opt(nameof(Setting.EnableHelicopter), "Rettungshelikopter (experimentell)", "Rescue helicopter (experimental)",
                "Nur für kritische Patienten (Delta/Echo): der Helikopter fliegt zusätzlich zum NEF als Reserve mit und wartet am Landeplatz, bis über den Transport entschieden ist. Ist er schneller als der NEF (ländlich), fliegt er allein. Er landet auf Sportplätzen und freien Parks ohne Bäume; die Polizei fährt den Notarzt zum Patienten. Bei einem Unfall mit gesperrter Strasse landet er direkt auf der Strasse hinter der Unfallstelle. Geflogen wird ein kritischer Patient, wenn kein geeignetes Spital schnell per Strasse erreichbar ist, oder jeder Patient, wenn der Notarzt vor Ort war und die Fahrt über 10 km lang ist. Der RTW ist erst nach Rückkehr zur Wache wieder frei. Kliniken auf Inseln verlegen kritische Patienten per Helikopter.",
                "Critical patients only (Delta/Echo): the helicopter flies alongside the doctor car as backup and waits at its landing site until the transport is decided. If it is faster than the doctor car (rural areas), it goes alone. It lands on sports fields and open parks without trees; police drive the doctor to the patient. At a crash with a closed road it lands on the road behind the crash. A critical patient is flown when no suitable hospital is quick to reach by road, and any patient when a doctor was on scene and the drive is over 10 km. The ambulance is free again only back at its base. Clinics on islands fly out critical patients.");
            Opt(nameof(Setting.OnSceneMinutes), "Versorgung vor Ort (Spielminuten)", "On-scene care (game minutes)",
                "So lange versorgt der RTW den Patienten vor Ort, bevor er ihn einlädt. Startet bei Ankunft des RTW, mit Notarzt erst wenn beide vor Ort sind. Die Anfahrt zählt nicht. 0 = sofort einladen (Vanilla).",
                "How long the ambulance treats the patient on scene before loading. Starts when the ambulance arrives, with a doctor only once both are on scene. Travel time does not count. 0 = load immediately (vanilla).");
            Opt(nameof(Setting.ResponseWellbeing), "Hilfsfrist beeinflusst Wohlbefinden", "Response time affects wellbeing",
                "Zeit von der Alarmierung bis zum ersten RTW vor Ort. Ziel: 15 Minuten in der Stadt, 20 Minuten ländlich. Pünktlich: der Haushalt des Patienten gewinnt Wohlbefinden, zu spät: er verliert pro Minute Verspätung. Jede Spielstunde wirkt die Bilanz aller Einsätze leicht auf die ganze Stadt.",
                "Time from dispatch until the first ambulance is on scene. Target: 15 minutes in town, 20 minutes rural. On time: the patient's household gains wellbeing; late: it loses some per minute late. Every game hour the balance of all calls nudges the wellbeing of the whole city.");
            Opt(nameof(Setting.ArrestSurvival), "Überleben bei Herzstillstand", "Cardiac arrest survival",
                "Bei Herz-Kreislauf-Stillstand (09 D/E) sinkt die Überlebenschance pro Minute bis zum Eintreffen des ersten RTW um 10 %, mit Laienreanimation um 5 %.",
                "For cardiac arrest calls (09 D/E) the chance of survival drops by 10 % per minute until the first ambulance arrives, 5 % with bystander CPR.");
            Opt(nameof(Setting.BystanderCprPercent), "Laienreanimation", "Bystander CPR",
                "Anteil der Herzstillstände, bei denen Passanten bis zum Eintreffen des RTW reanimieren.",
                "Share of cardiac arrests where bystanders do CPR until the ambulance arrives.");
            Opt(nameof(Setting.ParkOnSidewalk), "RTW/NEF parken vor Ort neben der Fahrbahn", "Park off the road on scene",
                "Während der Versorgung fahren RTW und NEF von der Fahrbahn, damit der Verkehr vorbeikommt: in eine freie Parkspur, sonst auf einen breiten Gehsteig, und hat die Straße keine Parkmöglichkeit, auf den normalen Gehsteig. Alle Fahrzeuge eines Einsatzorts bilden eine Gruppe, auch Polizei und Feuerwehr, die bis zur Abfahrt des RTW vor Ort bleiben: das erste vor Ort parkt, die anderen stellen sich dahinter.",
                "During care, ambulances and doctor cars leave the roadway so traffic can pass: into a free parking lane, otherwise onto a wide sidewalk, and if the road has no parking, onto the normal sidewalk. All vehicles at one scene form a group, including police and fire brigade, who stay until the ambulance leaves: the first one parks, the others line up behind it.");
            Opt(nameof(Setting.ParkAtCrossing), "An Kreuzungen an den Ecken parken", "Park at corners at intersections",
                "Liegt der Einsatzort an einer Kreuzung, parkt das erste Fahrzeug an einer Ecke, die anderen dahinter: in einer freien Parkspur (ist die Lücke zu kurz, schräg mit der Nase auf dem Gehsteig), auf breitem Gehsteig oder auf dem Grünstreifen, kurz nach dem Zebrastreifen. Passt die ganze Gruppe dort nicht hin, parkt sie weiter weg von der Kreuzung. Benötigt 'RTW/NEF parken vor Ort neben der Fahrbahn'.",
                "If the scene is at an intersection, the first vehicle parks at a corner and the others behind it: in a free parking lane (angled with the nose on the sidewalk if the gap is too short), on a wide sidewalk or on the green strip, just past the crosswalk. If the whole group does not fit there, it parks further from the intersection. Requires 'Park off the road on scene'.");
            Opt(nameof(Setting.TeachSpotBinding), "Parkplatz beibringen", "Teach parking spot",
                "Nur mit dem Parkplatz-Editor (Debug-Tab). Taste halten: ein leuchtender Rahmen in Fahrzeuggröße folgt der Maus (ausgewähltes Fahrzeug vor Ort, sonst das nächste zur Maus), 'Drehen' dreht ihn; loslassen: das Fahrzeug steht dort, und künftig parkt dieser Fahrzeugtyp an jedem Gebäude dieses Typs dort.",
                "Spot editor only (Debug tab). Hold the key: a glowing box the size of the vehicle follows the mouse (selected vehicle on scene, else the one nearest the mouse), 'Rotate' turns it; release: the vehicle moves there, and from now on this vehicle type parks there at every building of this type.");
            Opt(nameof(Setting.RotateSpotBinding), "Beigebrachten Parkplatz drehen", "Rotate taught spot",
                "Dreht das ausgewählte Fahrzeug auf seinem beigebrachten Platz um 15°.", "Turns the selected vehicle on its taught spot by 15°.");
            Opt(nameof(Setting.ForgetSpotBinding), "Beigebrachten Parkplatz vergessen", "Forget taught spot",
                "Löscht den Platz, auf dem das ausgewählte Fahrzeug steht.", "Deletes the taught spot the selected vehicle stands on.");
            foreach (var (a, de, en) in new[] { (Setting.TeachSpotAction, "Parkplatz beibringen", "Teach parking spot"), (Setting.RotateSpotAction, "Parkplatz drehen", "Rotate parking spot"), (Setting.ForgetSpotAction, "Parkplatz vergessen", "Forget parking spot"), (Setting.UndoRouteAction, "Route: rückgängig", "Route: undo"), (Setting.RedoRouteAction, "Route: wiederholen", "Route: redo") })
                d[m_Setting.GetBindingKeyLocaleID(a)] = T(de, en);
            d[m_Setting.GetBindingMapLocaleID()] = T("Realistic Emergency Services", "Realistic Emergency Services");
            Opt(nameof(Setting.PushBlockers), "Einsatzfahrzeug drängt Vordermann", "Emergency vehicles push vehicles ahead",
                "Fahrzeuge vor einem Einsatzfahrzeug mit Blaulicht werden sofort weitergeschoben (Vanilla macht das erst nach 5 s). Gilt für alle Einsatzfahrzeuge mit Blaulicht: RTW, NEF, Polizei und Feuerwehr.",
                "Vehicles in front of an emergency vehicle with lights are pushed on immediately (vanilla waits 5 s). Applies to every emergency vehicle with lights: ambulance, emergency doctor, police and fire brigade.");
            Opt(nameof(Setting.ClearRedLight), "Wartende vor Einsatzfahrzeugen dürfen bei Rot fahren", "Cars ahead of emergency vehicles may run red lights",
                "Stehen vor einem Einsatzfahrzeug mit Blaulicht nur wenige Autos an einer roten Ampel, bekommen sie kurz Grün und machen den Weg frei. Gilt für alle Einsatzfahrzeuge mit Blaulicht: RTW, NEF, Polizei und Feuerwehr.",
                "If only a few cars wait at a red light in front of an emergency vehicle with lights, they briefly get green and clear the way. Applies to every emergency vehicle with lights: ambulance, emergency doctor, police and fire brigade.");
            Opt(nameof(Setting.ClearRedLightMaxCars), "Maximal wartende Autos", "Max. waiting cars",
                "Nur wenn höchstens so viele Autos vor dem Einsatzfahrzeug stehen, wird die Ampel umgeschaltet.",
                "The light is only switched if at most this many cars are in front of the emergency vehicle.");
            Opt(nameof(Setting.EmergencyCorridor), "Rettungsgasse", "Emergency corridor",
                "Autobahn (1 bis 4 Spuren): Sobald der Verkehr stockt, bilden die Autos die Rettungsgasse, auch ohne Einsatzfahrzeug. Alle anderen Straßen: sobald der Verkehr stockt und ein Einsatzfahrzeug auf der Route kommt, nach denselben Regeln. Bei einer Spur je Richtung fahren beide Richtungen an ihren rechten Rand, das Einsatzfahrzeug fährt auf der Mittellinie, und der Gegenverkehr hält, während es vorbeifährt. Für die Feuerwehr fahren auf diesen Straßen alle Spuren beider Richtungen an den rechten Rand, und sie fährt über die Mittellinie. Jede Spur rückt als Ganzes zur Seite, Lkw und Anhänger inklusive, damit die Reihen gerade bleiben: die linke Spur nach links, alle anderen nach rechts, auf der Autobahn bis auf den Pannenstreifen. Bei nur einer Spur fahren alle nach rechts. Die Autos lenken noch im Rollen hinüber, stehende gleiten sanft. Die Gasse ist breit genug für die Feuerwehr. Vor Ausfahrten und an Auffahrten bleibt der Pannenstreifen frei und niemand hält an, damit die Rampen frei bleiben. Das Einsatzfahrzeug fährt mit etwa 50 km/h durch die Gasse (etwa 30 km/h, solange sie sich noch bildet) ohne die Spur zu wechseln, bis zum Ende der Gasse, und biegt von dort in jede Richtung ab, während der übrige Verkehr der Kreuzung wartet. Mehrere Einsatzfahrzeuge hintereinander fahren gemeinsam durch: Die Autos warten, bis das letzte vorbei ist. Kreisverkehre bleiben Vanilla. Danach lenken die Autos sanft zurück und fahren weiter. Sehr schmale Straßen (Spuren unter 2,7 m): Die Autos davor fahren an den rechten Rand und halten, der Gegenverkehr ebenso, und es überholt über die Mittellinie. Ist die Straße dafür zu eng, biegt die Kolonne an der nächsten Kreuzung anders ab. Im Linksverkehr gespiegelt. Gilt für alle Einsatzfahrzeuge mit Blaulicht: RTW, NEF, Polizei und Feuerwehr.",
                "Highways (1 to 4 lanes): as soon as traffic slows down, cars form the corridor, even with no emergency vehicle around. All other roads: as soon as traffic slows and an emergency vehicle is coming along the route, by the same rules. With one lane each way both directions pull to their right edge, the emergency vehicle drives on the centre line, and oncoming traffic stops while it passes. For fire engines on these roads all lanes of both directions pull to the right edge and the fire engine drives over the centre line. Every lane moves aside as a whole, trucks and trailers included, so the rows stay straight: the left lane moves left, all others move right, on highways onto the shoulders. With a single lane everyone moves right. Cars steer over while still rolling, standing ones glide smoothly. The corridor is wide enough for fire engines. Near exits and entries the shoulder stays clear and nobody stops, so the ramps stay free. The emergency vehicle drives through at about 50 km/h (about 30 km/h while the corridor is still forming) without changing lanes, to the end of the corridor, and turns from there in any direction while the other junction traffic waits. Several emergency vehicles in a row pass together: cars wait until the last one has passed. Roundabouts stay vanilla. Afterwards cars steer back smoothly and drive on. Very narrow roads (lanes under 2.7 m): cars ahead pull to the right edge and stop, oncoming traffic too, and it passes over the centre line. If the road is too narrow, the queue turns off at the next junction instead. Mirrored in left-hand traffic. Applies to every emergency vehicle with lights: ambulance, emergency doctor, police and fire brigade.");
            Opt(nameof(Setting.CorridorV2), "Rettungsgasse V2 (Beta)", "Emergency corridor V2 (beta)",
                "Neue Rettungsgasse, noch im Test. Deutlich besser, vor allem in der Stadt.",
                "The new emergency corridor, still in testing. A big improvement, especially in city scenarios.");
            Opt(nameof(Setting.TramTrackOvertake), "Auf Tramgleisen fahren", "Drive on tram tracks",
                "Auf Straßen mit eigenem Tramgleis neben der Spur überholen Einsatzfahrzeuge langsamen Verkehr darauf, nur in ihrer eigenen Richtung. Trams hinter ihnen halten mit Warnblinker an. Steht eine Tram davor und ist die Spur daneben frei, hält auch sie und das Einsatzfahrzeug fährt um sie herum. Sonst fährt die Tram weiter und das Fahrzeug folgt ihr. Liegt im selben Straßenabschnitt eine Tramhaltestelle voraus, bleiben sie vom Gleis weg. Gleise, die sich eine Spur mit Autos teilen, sind nicht betroffen. Gilt für alle Einsatzfahrzeuge mit Blaulicht: RTW, NEF, Polizei und Feuerwehr.",
                "On roads with a separate tram track beside the lane, emergency vehicles pass slow traffic on it, in their own direction only. Trams behind them stop with hazard lights on. If a tram is ahead and the lane beside it is free, it stops too and the emergency vehicle swerves around it. Otherwise the tram drives on and the vehicle follows. With a tram stop ahead on the same road segment they stay off the track. Tracks that share a lane with cars are not affected. Applies to every emergency vehicle with lights: ambulance, emergency doctor, police and fire brigade.");
            Opt(nameof(Setting.BusTramTrack), "Busse auf Tramgleisen", "Buses on tram tracks",
                "Nur mit der neuen Rettungsgasse (V2): Busse, die im Stau stehen, überholen die Kolonne auf dem eigenen Tramgleis neben ihrer Spur und ordnen sich vor der Kreuzung wieder ein. Nur wenn keine Tram und kein Einsatzfahrzeug in der Nähe ist und der Bus im selben Straßenabschnitt nicht hält. An roten Ampeln halten sie. Taxis dürfen das nicht.",
                "Only with the new emergency corridor (V2): buses stuck in traffic pass the queue on the separate tram track beside their lane and pull back in at the junction. Only when no tram and no emergency vehicle is near and the bus does not stop on the same road segment. They stop at red lights. Taxis may not do this.");
            Opt(nameof(Setting.CarsPullIntoParking), "Autos weichen in Parkplätze aus", "Cars pull into parking spaces",
                "Autos, die für ein Einsatzfahrzeug mit Blaulicht anhalten, fahren in einen freien Parkplatz neben sich, wenn es dort einen gibt, und fahren danach weiter. Auch im fließenden Verkehr: Autos bis ~60 m vor dem Einsatzfahrzeug mit freiem Parkplatz halten dort an, alle anderen fahren weiter. Bei Schräg- und Querparkplätzen stellen sie sich längs in den straßenseitigen Teil. Bushaltestellen und Bäume bleiben frei. Ohne freien Parkplatz bleibt es beim Ausweichen an den Rand. Lkw, Busse und Anhänger bleiben auf der Spur.",
                "Cars that stop for an emergency vehicle with lights pull into a free parking space beside them, if there is one, and drive on afterwards. In moving traffic too: cars up to ~60 m ahead of the emergency vehicle that have a free space stop there, all others drive on. In angled and perpendicular parking they stand lengthwise in the road-side part. Bus stops and trees are kept clear. Without a free space they just move to the kerb as before. Trucks, buses and trailers stay in their lane.");
            Opt(nameof(Setting.SirenOnlyWhenNeeded), "Sirene nur bei Bedarf", "Siren only when needed",
                "Einsatzfahrzeuge fahren mit Blaulicht, aber ohne Sirene. Die Sirene ertönt nur, wenn sie gebraucht wird: im Stau oder in der Rettungsgasse, beim Überholen auf der Gegenfahrbahn und vor einer roten Ampel. Danach läuft sie noch ~3 s weiter. Das Fahrverhalten ändert sich nicht. Gilt für alle Einsatzfahrzeuge mit Blaulicht: RTW, NEF, Polizei und Feuerwehr.",
                "Emergency vehicles drive with lights but without the siren. The siren only sounds when it is needed: in a traffic jam or emergency corridor, while overtaking on the oncoming lane, and in front of a red light. It keeps sounding for ~3 s afterwards. Driving behaviour does not change. Applies to every emergency vehicle with lights: ambulance, emergency doctor, police and fire brigade.");
            Opt(nameof(Setting.LogLevel), "Protokoll-Stufe", "Log level",
                "Wie viel nach Logs/RealisticEMS.log geschrieben wird. Info: Start und Prefabs. Debug: jede Entscheidung pro Fahrzeug (für Fehlerberichte). Trace: zusätzlich Diagnose pro Frame, sehr viel.",
                "How much is written to Logs/RealisticEMS.log. Info: startup and prefabs. Debug: every per-vehicle decision (for bug reports). Trace: also per-frame diagnostics, very verbose.");
            Opt(nameof(Setting.LogFilter), "Protokoll-Filter je Modul", "Per-module log filter",
                "Wie RUST_LOG: Modul=Stufe, durch Kommas getrennt, z.B. \"helicopter=trace,driving=debug,driving::siren=off\". Gilt auch für Untermodule; die längste Übereinstimmung gewinnt. Ein Wert ohne Modul (z.B. \"warn\") ersetzt die Protokoll-Stufe. Die Modulnamen stehen in jeder Zeile im Protokoll (realistic_ems::...).",
                "Like RUST_LOG: module=level, comma separated, e.g. \"helicopter=trace,driving=debug,driving::siren=off\". Applies to submodules too; the longest match wins. A value without a module (e.g. \"warn\") replaces the log level. Module names appear on every line in the log (realistic_ems::...).");
            d[m_Setting.GetEnumValueLocaleID(LogLevel.Error)] = "Error";
            d[m_Setting.GetEnumValueLocaleID(LogLevel.Warn)] = "Warn";
            d[m_Setting.GetEnumValueLocaleID(LogLevel.Info)] = "Info";
            d[m_Setting.GetEnumValueLocaleID(LogLevel.Debug)] = "Debug";
            d[m_Setting.GetEnumValueLocaleID(LogLevel.Trace)] = "Trace";
            Opt(nameof(Setting.ExportLog), "Vollständiges Protokoll exportieren", "Export full log",
                "Kopiert das ganze Protokoll mit SHA-256-Hash in einen Ordner unter Logs/, damit es sich leicht an einen Fehlerbericht anhängen lässt.",
                "Copies the whole log with a SHA-256 hash into a folder under Logs/, ready to attach to a bug report.");
            Opt(nameof(Setting.ExportQuickReport), "Kurzbericht exportieren", "Export quick report",
                "Schreibt eine kleine JSON-Datei nach Logs/: nur Warnungen und Fehler, gleiche Meldungen zusammengefasst (Anzahl, erstes/letztes Auftreten, Beispiele), dazu die letzten 20 Zeilen und die Anzahl der anderen Code-Mods und Mods, die in den Fehlern auftauchen (Name, Version, Ladestatus).",
                "Writes a small JSON file to Logs/: only warnings and errors, repeated messages grouped (count, first/last time, samples), plus the last 20 lines and the number of other code mods and the mods that show up in the errors (name, version, load state).");
            Opt(nameof(Setting.ReportBugs), "Fehler melden / Discord", "Report bugs / Discord",
                "Öffnet die Seite zum Discord-Server: Fehler melden und Vorschläge per Ticket, Abstimmungen über neue Funktionen, erste Einblicke.",
                "Opens the page for the Discord server: report bugs and send suggestions through a ticket, vote on new features, get sneak peeks.");
            Opt(nameof(Setting.DebugPassword), "Debug-Passwort", "Debug password",
                "Schaltet die Debug-Seite in der Leitstelle frei.", "Unlocks the Debug page in the dispatch window.");
            Opt(nameof(Setting.DepotAmbulances), "RTW pro Wache", "Ambulances per depot",
                "Fahrzeuganzahl der Rettungswache. Erfordert Neustart.",
                "Vehicle count of the Ambulance Depot. Requires restart.");
            Opt(nameof(Setting.FireStationAmbulances), "RTW auch von Feuerwachen", "Ambulances from fire stations too",
                "Feuerwachen beherbergen zusätzlich RTW. Es fährt immer das nächste freie Fahrzeug, so übernimmt auf dem Land die Feuerwache, in der Stadt die Rettungswache. Die RTW belegen Plätze der Löschfahrzeuge: Im Gebäudemenü der Feuerwache stellst du mit dem Regler ein, wie viele RTW statt Löschfahrzeuge dort stehen. Zählt für 'Nur Wachen schicken RTW' als Wache.",
                "Fire stations also house ambulances. The closest free vehicle always responds, so in rural areas the fire station covers calls and in town the depot does. Ambulances take fire engine slots: the slider in the fire station's building panel sets how many ambulances instead of fire engines it has. Counts as a station for 'Only depots send ambulances'.");
            Opt(nameof(Setting.FireStationAmbulanceDefault), "RTW pro Feuerwache (Standard)", "Ambulances per fire station (default)",
                "Für Feuerwachen, deren Regler nicht verstellt wurde. Höchstens so viele, wie die Wache Löschfahrzeuge hat.",
                "For fire stations whose slider was not changed. At most as many as the station has fire engine slots.");
            Opt(nameof(Setting.VolunteerTurnoutMinutes), "Ausrückzeit (Spielminuten)", "Turnout time (game minutes)",
                "Im Gebäudemenü einer Feuerwache machst du sie zur Freiwilligen Feuerwehr. Bei einem Alarm kommen die Freiwilligen erst zur Wache: Die Löschfahrzeuge rücken nach etwa dieser Zeit aus (±30%). RTW der Wache sind hauptamtlich besetzt und rücken sofort aus.",
                "In a fire station's building panel you can make it a volunteer station. On an alarm the volunteers first come to the station: its fire engines leave after about this time (±30%). The station's ambulances have paid crews and leave at once.");
            Opt(nameof(Setting.VolunteerUpkeepPercent), "Unterhalt Freiwillige Feuerwehr", "Volunteer station upkeep",
                "Kosten einer Freiwilligen Feuerwehr im Vergleich zu einer Berufsfeuerwehr (Unterhalt und Löhne). RTW sind hauptamtlich: Ihr Anteil an den Fahrzeugplätzen kostet den vollen Preis. Der Rest wird laufend gutgeschrieben; das Budget-Fenster zeigt weiter die vollen Kosten.",
                "Cost of a volunteer station compared with a professional one (upkeep and wages). Ambulances have paid crews: their share of the vehicle slots costs full price. The rest is paid back continuously; the budget panel still shows the full cost.");
            Opt(nameof(Setting.VolunteerSiren), "Sirene bei Alarm", "Siren on alarm",
                "Die Freiwillige Feuerwehr wird mit der Sirene auf dem Dach alarmiert (Klang der Katastrophen-Frühwarnung).",
                "Volunteer stations sound the siren on the roof on an alarm (the disaster warning sound).");
            return d;
        }

        public void Unload() { }
    }
}
