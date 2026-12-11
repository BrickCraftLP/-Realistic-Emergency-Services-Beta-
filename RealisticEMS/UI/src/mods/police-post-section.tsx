import { trigger } from "cs2/api";
import { tr, useLang } from "./i18n";
import { PanelSection, PanelSectionRow } from "cs2/ui";

// Rendered for RealisticEMS.PolicePostSection (C#): shop <-> police post toggle.
export const PolicePostSection = (p: { post: boolean; cars: number; status: string }) => {
    const lang = useLang(), t = (de: string, en: string, fr?: string, es?: string) => tr(lang, de, en, fr, es);
    const label = p.post ? (t("Wieder Laden", "Back to shop"))
        : t(`Zur Polizeiwache machen (${p.cars} Streifenwagen)`, `Convert to police post (${p.cars} patrol cars)`, `Transformer en poste de police (${p.cars} patrouilles)`, `Convertir en puesto de policía (${p.cars} patrullas)`);
    const note = p.status === "busy" ? (t("Fahrzeuge unterwegs, später erneut", "Vehicles on the road, try again later"))
        : p.status === "pending" ? (t("Wird umgebaut…", "Converting…")) : "";
    return (
        <PanelSection>
            <PanelSectionRow left={t("Polizeiwache", "Police post")} right={
                <button onClick={() => trigger("PolicePostSection", "toggle")}
                    style={{ padding: "4rem 12rem", borderRadius: "16rem", backgroundColor: "#aac7ff", color: "#0a305f", fontWeight: 600 }}>{label}</button>} />
            {p.post && <PanelSectionRow left={t("Parkplatz vor dem Haus", "Parking out front")} right={t("Nur für Streifenwagen reserviert", "Reserved for police cars")} />}
            {note && <PanelSectionRow left={note} />}
        </PanelSection>
    );
};
