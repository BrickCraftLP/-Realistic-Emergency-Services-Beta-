import { ModRegistrar } from "cs2/modding";
import { EmsButton, EmsPanel } from "mods/ems-panel";
import { EmsIntro } from "mods/intro";
import { EmsTour } from "mods/tour";
import { EmsNews } from "mods/news";
import { EmsCrash } from "mods/crash";
import { CallSection, HospitalSection } from "mods/detail-sections";
import { StationSection } from "mods/station-section";
import { CitySection } from "mods/city-section";
import { PolicePostSection } from "mods/police-post-section";
import { PatrolSection } from "mods/patrol-section";
import { PatrolCarSection } from "mods/patrol-car-section";
import { PatrolTool } from "mods/patrol-tool";
import { LineClosureCanvas, stripedStop } from "mods/line-closure";

const register: ModRegistrar = (moduleRegistry) => {
    moduleRegistry.append("GameTopLeft", EmsButton);
    moduleRegistry.append("Game", EmsPanel);
    moduleRegistry.append("Game", EmsTour); // before intro/news so those dialogs draw above it
    moduleRegistry.append("Game", EmsIntro);
    moduleRegistry.append("Game", EmsNews);
    moduleRegistry.append("Game", PatrolTool);
    moduleRegistry.append("Game", EmsCrash); // last: drawn above the other popups
    // Line overview: black/yellow stripes on the part police closed.
    const lineOverview = "game-ui/game/components/selected-info-panel/selected-info-sections/route-sections/line-visualizer-section/";
    moduleRegistry.extend(lineOverview + "line-visualizer-canvas.tsx", "LineVisualizerCanvas", LineClosureCanvas);
    moduleRegistry.extend(lineOverview + "canvas-items.ts", "drawStop", stripedStop as any);
    // Sections are picked by C# type name: render VehicleStateSection (replaces VehiclesSection) with the vanilla component.
    moduleRegistry.extend("game-ui/game/components/selected-info-panel/selected-info-sections/selected-info-sections.tsx",
        "selectedInfoSectionComponents", (components: any) => {
            components["RealisticEMS.VehicleStateSection"] = components["Game.UI.InGame.VehiclesSection"];
            components["RealisticEMS.AmbulanceStateSection"] = components["Game.UI.InGame.HealthcareVehicleSection"];
            components["RealisticEMS.BedDisplaySection"] = components["Game.UI.InGame.HealthcareSection"];
            components["RealisticEMS.CallInfoSection"] = CallSection;
            components["RealisticEMS.HospitalSection"] = HospitalSection;
            components["RealisticEMS.StationCallsignSection"] = StationSection;
            components["RealisticEMS.CityAreaSection"] = CitySection;
            components["RealisticEMS.PolicePostSection"] = PolicePostSection;
            components["RealisticEMS.PatrolRouteSection"] = PatrolSection;
            components["RealisticEMS.PatrolCarSection"] = PatrolCarSection;
            return components;
        });
};

export default register;
