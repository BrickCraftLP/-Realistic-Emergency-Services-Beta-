import { ModRegistrar } from "cs2/modding";
import { EmsButton, EmsPanel } from "mods/ems-panel";
import { EmsIntro } from "mods/intro";
import { EmsTour } from "mods/tour";
import { EmsNews } from "mods/news";
import { EmsCrash } from "mods/crash";
import { CallSection } from "mods/call-section";
import { StationSection } from "mods/station-section";
import { PolicePostSection } from "mods/police-post-section";
import { PatrolSection } from "mods/patrol-section";
import { PatrolCarSection } from "mods/patrol-car-section";
import { PatrolTool } from "mods/patrol-tool";

const register: ModRegistrar = (moduleRegistry) => {
    moduleRegistry.append("GameTopLeft", EmsButton);
    moduleRegistry.append("Game", EmsPanel);
    moduleRegistry.append("Game", EmsTour); // before intro/news so those dialogs draw above it
    moduleRegistry.append("Game", EmsIntro);
    moduleRegistry.append("Game", EmsNews);
    moduleRegistry.append("Game", PatrolTool);
    moduleRegistry.append("Game", EmsCrash); // last: drawn above the other popups
    // Sections are picked by C# type name: render VehicleStateSection (replaces VehiclesSection) with the vanilla component.
    moduleRegistry.extend("game-ui/game/components/selected-info-panel/selected-info-sections/selected-info-sections.tsx",
        "selectedInfoSectionComponents", (components: any) => {
            components["RealisticEMS.VehicleStateSection"] = components["Game.UI.InGame.VehiclesSection"];
            components["RealisticEMS.BedDisplaySection"] = components["Game.UI.InGame.HealthcareSection"];
            components["RealisticEMS.CallInfoSection"] = CallSection;
            components["RealisticEMS.StationCallsignSection"] = StationSection;
            components["RealisticEMS.PolicePostSection"] = PolicePostSection;
            components["RealisticEMS.PatrolRouteSection"] = PatrolSection;
            components["RealisticEMS.PatrolCarSection"] = PatrolCarSection;
            return components;
        });
};

export default register;
