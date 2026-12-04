import { bindValue, trigger, useValue } from "cs2/api";
import { tr, useLang } from "./i18n";
import { M3, Switch } from "./station-section";
import { duration } from "./patrol-section";

// Panel while a patrol route is drawn on the map (PatrolRouteToolSystem / PatrolToolUISystem, PatrolRouteUI.cs).
interface ToolState { active: boolean; phase: "station" | "start" | "draw"; station: string; message: string; name: string; color: string; points: number; stops: number; lengthM: number; lapMin: number; stopMode: boolean; selected: number; selectedMin: number; selectedRoad: string; selectedCrime: number; }
const state$ = bindValue<ToolState | null>("patrolTool", "state", null);

export const PatrolTool = () => {
    const s = useValue(state$);
    const lang = useLang(), t = (de: string, en: string, fr?: string, es?: string) => tr(lang, de, en, fr, es);
    if (!s || !s.active) return null;
    const btn = (primary: boolean): React.CSSProperties => ({ flex: 1, margin: "0 4rem", height: "36rem", borderRadius: "18rem", fontSize: "14rem", fontWeight: 700,
        border: primary ? "none" : `1rem solid ${M3.outline}`, backgroundColor: primary ? M3.primary : "transparent", color: primary ? M3.onPrimary : M3.primary });
    return (
        <div role="dialog" aria-label={t("Streifenroute zeichnen", "Draw patrol route")}
            style={{ position: "absolute", top: "90rem", left: "50%", transform: "translateX(-50%)", width: "440rem", padding: "14rem 16rem",
                borderRadius: "12rem", backgroundColor: "rgba(30,34,39,0.95)", borderTop: `6rem solid ${s.color}`, color: M3.ink, pointerEvents: "auto" }}>
            <div style={{ fontSize: "18rem", fontWeight: 700 }}>{s.phase === "draw" ? s.name : t("Neue Streifenroute", "New patrol route")}</div>
            {s.station !== "" && <div style={{ fontSize: "13rem", color: M3.ink2 }}>{s.station}</div>}
            {s.phase === "draw" && <div style={{ fontSize: "14rem", color: M3.ink2, margin: "4rem 0 8rem" }}>
                {t(`${s.points} Wegpunkte · ${s.stops} Kontrollpunkte · ${(s.lengthM / 1000).toFixed(1)} km · Runde ≈ ${duration(s.lapMin)}`,
                    `${s.points} waypoints · ${s.stops} check stops · ${(s.lengthM / 1000).toFixed(1)} km · lap ≈ ${duration(s.lapMin)}`,
                    `${s.points} points · ${s.stops} points de contrôle · ${(s.lengthM / 1000).toFixed(1)} km · tour ≈ ${duration(s.lapMin)}`,
                    `${s.points} puntos · ${s.stops} controles · ${(s.lengthM / 1000).toFixed(1)} km · vuelta ≈ ${duration(s.lapMin)}`)}
            </div>}
            <div style={{ fontSize: "13rem", color: M3.ink2, lineHeight: "19rem", marginTop: "6rem" }}>
                {s.phase === "station" && <div>{t("Klicke auf eine Polizeiwache, der die Route gehören soll.", "Click the police station the route belongs to.")}</div>}
                {s.phase === "start" && <div>{t("Klicke auf eine Strasse, um die Route zu beginnen",
                    "Click a road to start the route")}</div>}
                {s.phase === "draw" && <>
                    <div>{t("Linksklick auf eine Strasse: Wegpunkt hinzufügen", "Left click a road: add waypoint")}</div>
                    <div>{t("Klick auf einen Wegpunkt: Haltezeit bearbeiten", "Click a waypoint: edit how long police stays")}</div>
                    <div>{t("Karte zeigt die Kriminalität: rote Gebiete brauchen Streife", "The map shows crime: red areas need patrols")}</div>
                    <div>{t("Rechtsklick: letzten Wegpunkt entfernen · Esc: fertig", "Right click: remove last waypoint · Esc: done")}</div>
                </>}
            </div>
            {s.phase === "draw" && s.selected >= 0 && <div style={{ margin: "10rem 0 4rem", padding: "8rem 10rem", borderRadius: "8rem", backgroundColor: "rgba(255,217,26,0.12)", borderLeft: "4rem solid #ffd91a" }}>
                <div style={{ fontSize: "14rem", fontWeight: 700 }}>
                    {t(`Wegpunkt ${s.selected + 1}`, `Waypoint ${s.selected + 1}`, `Point ${s.selected + 1}`, `Punto ${s.selected + 1}`)}{s.selectedRoad && ` · ${s.selectedRoad}`}</div>
                {s.selectedCrime >= 0 && <div style={{ fontSize: "13rem", color: s.selectedCrime >= 50 ? "#ffb4ab" : M3.ink2 }}>
                    {t(`Kriminalität hier ${s.selectedCrime} %`, `Crime here ${s.selectedCrime}%`, `Criminalité ici ${s.selectedCrime} %`, `Criminalidad aquí ${s.selectedCrime} %`)}</div>}
                <div style={{ display: "flex", alignItems: "center", justifyContent: "space-between", marginTop: "6rem" }}>
                    <span style={{ fontSize: "14rem" }}>{t("Polizei bleibt hier", "Police stays here")}</span>
                    <div style={{ display: "flex", alignItems: "center" }}>
                        <button aria-label="−" onClick={() => trigger("patrolTool", "stopMinutes", -1)} style={{ width: "30rem", height: "30rem", borderRadius: "15rem", border: `1rem solid ${M3.outline}`, backgroundColor: "transparent", color: M3.primary, fontSize: "18rem", fontWeight: 700 }}>−</button>
                        <span style={{ minWidth: "90rem", textAlign: "center", fontSize: "15rem", fontWeight: 700 }}>{s.selectedMin === 0 ? t("durchfahren", "drive through", "passage", "pasar") : `${s.selectedMin} min`}</span>
                        <button aria-label="+" onClick={() => trigger("patrolTool", "stopMinutes", 1)} style={{ width: "30rem", height: "30rem", borderRadius: "15rem", border: `1rem solid ${M3.outline}`, backgroundColor: "transparent", color: M3.primary, fontSize: "18rem", fontWeight: 700 }}>+</button>
                    </div>
                </div>
                <div style={{ fontSize: "12rem", color: M3.ink2, marginTop: "4rem" }}>
                    {t("Je länger die Polizei steht, desto stärker sinkt die Kriminalität hier und an den Nachbarstrassen.",
                        "The longer police stays, the more crime drops here and on the roads next to it.")}</div>
                <div style={{ display: "flex", margin: "6rem -4rem 0" }}>
                    <button style={btn(false)} onClick={() => trigger("patrolTool", "removePoint")}>{t("Wegpunkt entfernen", "Remove waypoint")}</button>
                    <button style={btn(false)} onClick={() => trigger("patrolTool", "deselect")}>{t("Schliessen", "Close")}</button>
                </div>
            </div>}
            {s.message !== "" && <div style={{ fontSize: "13rem", color: "#ffb4ab", marginTop: "6rem" }}>{s.message}</div>}
            <div style={{ display: "flex", alignItems: "center", justifyContent: "space-between", margin: "10rem 0" }}>
                <span style={{ fontSize: "14rem" }}>{t("Neue Wegpunkte als Kontrollpunkt (Halt)", "New waypoints are check stops (car stops)")}</span>
                <Switch on={s.stopMode} label={t("Kontrollpunkt", "Check stop")} onClick={() => trigger("patrolTool", "stopMode", !s.stopMode)} />
            </div>
            <div style={{ display: "flex", margin: "0 -4rem" }}>
                <button style={btn(false)} disabled={s.points === 0} onClick={() => trigger("patrolTool", "undo")}>{t("Rückgängig", "Undo")}</button>
                {s.phase === "draw" && <button style={btn(false)} onClick={() => trigger("patrolTool", "cancel")}>{t("Abbrechen", "Cancel")}</button>}
                <button style={btn(true)} onClick={() => trigger("patrolTool", "done")}>{t("Fertig", "Done")}</button>
            </div>
        </div>
    );
};
