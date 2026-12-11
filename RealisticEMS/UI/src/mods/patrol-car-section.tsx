import { PanelSection, PanelSectionRow } from "cs2/ui";
import { tr, useLang } from "./i18n";

// Rendered for RealisticEMS.PatrolCarSection (C#, PatrolRouteUI.cs).
export const PatrolCarSection = (p: { route: string }) => { const lang = useLang(); return (
    <PanelSection><PanelSectionRow left={tr(lang, "Streifenroute", "Patrol route")} right={p.route} /></PanelSection>
); };
