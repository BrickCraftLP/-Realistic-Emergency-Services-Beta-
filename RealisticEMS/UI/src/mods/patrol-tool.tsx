import { bindValue, trigger, useValue } from "cs2/api";
import { useState } from "react";
import { tr, useLang } from "./i18n";
import { M3, Switch } from "./station-section";
import { duration } from "./patrol-section";

// Panel while a patrol route is drawn on the map (PatrolRouteToolSystem / PatrolToolUISystem, PatrolRouteUI.cs).
interface ToolState { shape: number; canUndo: boolean; canRedo: boolean; noWay: string[]; active: boolean; phase: "station" | "start" | "draw"; station: string; message: string; name: string; color: string; points: number; stops: number; lengthM: number; lapMin: number; stopMode: boolean; selected: number; selectedMin: number; selectedRoad: string; selectedCrime: number; hotspots: boolean; hot: { name: string; kind: number; crime: number; trend: number; lastMin: number; day: number; night: number }[]; counts: number[]; }
const state$ = bindValue<ToolState | null>("patrolTool", "state", null);

export const PatrolTool = () => {
    const s = useValue(state$);
    const [pos, setPos] = useState({ x: 0, y: 0 }); // drag offset, kept until the game restarts
    const [mini, setMini] = useState(false);
    const lang = useLang(), t = (de: string, en: string, fr?: string, es?: string) => tr(lang, de, en, fr, es);
    if (!s || !s.active) return null;
    // Order of HotspotSystem.Kind: crime, station, firm, sensitive.
    const kinds = ["", t("Bahnhof · ", "Station · ", "Gare · ", "Estación · "), t("Firma · ", "Firm · ", "Entreprise · ", "Empresa · "), t("Wichtig · ", "Sensitive · ", "Sensible · ", "Sensible · ")];
    // M3: filled button (primary) and tonal button, pill shaped; cards are surface containers
    const btn = (primary: boolean): React.CSSProperties => ({ flex: 1, margin: "0 4rem", height: "40rem", borderRadius: "20rem", fontSize: "14rem", fontWeight: 600, border: "none",
        backgroundColor: primary ? M3.primary : "#3e4759", color: primary ? M3.onPrimary : "#d9e2f9" });
    const card: React.CSSProperties = { margin: "10rem 0", padding: "12rem 16rem", borderRadius: "16rem", backgroundColor: "#2b3040" };
    const round: React.CSSProperties = { width: "34rem", height: "34rem", borderRadius: "17rem", border: "none", backgroundColor: "#3e4759", color: "#d9e2f9", fontSize: "20rem", fontWeight: 700 };
    // Drag by the title. window listeners: the mouse may leave the title while moving fast.
    const grab = (e: React.MouseEvent) => {
        const x = e.clientX - pos.x, y = e.clientY - pos.y;
        const move = (m: MouseEvent) => setPos({ x: m.clientX - x, y: m.clientY - y });
        const up = () => { window.removeEventListener("mousemove", move); window.removeEventListener("mouseup", up); };
        window.addEventListener("mousemove", move);
        window.addEventListener("mouseup", up);
    };
    return (
        <div role="dialog" aria-label={t("Streifenroute zeichnen", "Draw patrol route")}
            style={{ position: "absolute", top: "90rem", right: "20rem", transform: `translate(${pos.x}px, ${pos.y}px)`, width: "460rem", padding: "20rem 20rem 16rem",
                borderRadius: "28rem", backgroundColor: "#1f2330", borderTop: `6rem solid ${s.color}`, color: M3.ink, pointerEvents: "auto" }}>
            <div style={{ display: "flex", alignItems: "center" }}>
                <div onMouseDown={grab} style={{ flex: 1, fontSize: "18rem", fontWeight: 700, cursor: "move" }}>{s.phase === "draw" ? s.name : t("Neue Streifenroute", "New patrol route")}</div>
                <button aria-label={mini ? t("Ausklappen", "Expand", "Déplier", "Expandir") : t("Einklappen", "Collapse", "Replier", "Contraer")} aria-expanded={!mini}
                    onClick={() => setMini(!mini)} style={round}>{mini ? "+" : "−"}</button>
            </div>
            {!mini && <>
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
                    <div>{t("Die Strassenseite unter dem Mauszeiger zählt, wie bei Buslinien", "The side of the road under the cursor counts, like bus lines",
                        "Le côté de la route sous le curseur compte, comme pour les bus", "Cuenta el lado de la calle bajo el cursor, como en los autobuses")}</div>
                    <div>{t("Klick auf einen Wegpunkt: Haltezeit bearbeiten", "Click a waypoint: edit how long police stays")}</div>
                    <div>{t("Wegpunkt ziehen: verschieben · Linie ziehen: Wegpunkt einfügen", "Drag a waypoint: move it · Drag the line: insert a waypoint",
                        "Glisser un point : le déplacer · Glisser la ligne : insérer un point", "Arrastrar un punto: moverlo · Arrastrar la línea: insertar un punto")}</div>
                    <div>{t("Karte zeigt die Kriminalität: rote Gebiete brauchen Streife", "The map shows crime: red areas need patrols")}</div>
                    <div>{t("Rechtsklick: Wegpunkt unter der Maus entfernen, sonst den letzten · Esc: fertig", "Right click: remove the waypoint under the cursor, else the last · Esc: done")}</div>
                    <div>{t("Strg+Z: rückgängig · Strg+Y: wiederholen", "Ctrl+Z: undo · Ctrl+Y: redo")}</div>
                </>}
            </div>
            {s.phase === "draw" && <div style={{ display: "flex", margin: "10rem -3rem 0" }}>
                {[t("Rundkurs", "Loop"), t("Hin und zurück", "There and back"), t("Endet an der Wache", "Ends at station")].map((label, i) =>
                    <button key={i} aria-pressed={s.shape === i} onClick={() => trigger("patrolTool", "shape", i)} style={{ ...btn(s.shape === i), margin: "0 3rem", height: "32rem", fontSize: "13rem" }}>{label}</button>)}
            </div>}
            {s.phase === "draw" && s.noWay.length > 0 && <div role="alert" style={{ fontSize: "13rem", color: "#ffb4ab", marginTop: "6rem" }}>
                {`${t("Kein befahrbarer Weg zwischen Wegpunkten", "No drivable way between waypoints")}: ${s.noWay.join(", ")}`}</div>}
            {s.phase === "draw" && s.selected >= 0 && <div style={{ ...card, backgroundColor: "#4a4322" }}>
                <div style={{ fontSize: "14rem", fontWeight: 700 }}>
                    {t(`Wegpunkt ${s.selected + 1}`, `Waypoint ${s.selected + 1}`, `Point ${s.selected + 1}`, `Punto ${s.selected + 1}`)}{s.selectedRoad && ` · ${s.selectedRoad}`}</div>
                {s.selectedCrime >= 0 && <div style={{ fontSize: "13rem", color: s.selectedCrime >= 50 ? "#ffb4ab" : M3.ink2 }}>
                    {t(`Kriminalität hier ${s.selectedCrime} %`, `Crime here ${s.selectedCrime}%`, `Criminalité ici ${s.selectedCrime} %`, `Criminalidad aquí ${s.selectedCrime} %`)}</div>}
                <div style={{ display: "flex", alignItems: "center", justifyContent: "space-between", marginTop: "6rem" }}>
                    <span style={{ fontSize: "14rem" }}>{t("Polizei bleibt hier", "Police stays here")}</span>
                    <div style={{ display: "flex", alignItems: "center" }}>
                        <button aria-label="−" onClick={() => trigger("patrolTool", "stopMinutes", -1)} style={round}>−</button>
                        <span style={{ minWidth: "90rem", textAlign: "center", fontSize: "15rem", fontWeight: 700 }}>{s.selectedMin === 0 ? t("durchfahren", "drive through", "passage", "pasar") : `${s.selectedMin} min`}</span>
                        <button aria-label="+" onClick={() => trigger("patrolTool", "stopMinutes", 1)} style={round}>+</button>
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
            <div style={{ ...card, display: "flex", alignItems: "center", justifyContent: "space-between", margin: "10rem 0 8rem" }}>
                <span style={{ fontSize: "14rem" }}>{t("Neue Wegpunkte als Kontrollpunkt (Halt)", "New waypoints are check stops (car stops)")}</span>
                <Switch on={s.stopMode} label={t("Kontrollpunkt", "Check stop")} onClick={() => trigger("patrolTool", "stopMode", !s.stopMode)} />
            </div>
            <div style={{ ...card, display: "flex", alignItems: "center", justifyContent: "space-between", margin: "0 0 8rem" }}>
                <span style={{ fontSize: "14rem" }}>{t("Brennpunkte und Gebäude im Blick", "Show hotspots and watch buildings")}</span>
                <Switch on={s.hotspots} label={t("Brennpunkte", "Hotspots")} onClick={() => trigger("patrolTool", "hotspots", !s.hotspots)} />
            </div>
            {s.hotspots && s.hot.length > 0 && <div style={{ ...card, fontSize: "13rem", color: M3.ink2, margin: "0 0 10rem", maxHeight: "260rem", overflowY: "auto" }}>
                <div style={{ fontWeight: 700, color: M3.ink }}>{t(`${s.counts[1]} Bahnhöfe · ${s.counts[2]} Firmen · ${s.counts[3]} Wichtige · ${s.counts[0]} hohe Kriminalität`,
                    `${s.counts[1]} stations · ${s.counts[2]} firms · ${s.counts[3]} sensitive · ${s.counts[0]} high crime`,
                    `${s.counts[1]} gares · ${s.counts[2]} entreprises · ${s.counts[3]} sensibles · ${s.counts[0]} criminalité élevée`,
                    `${s.counts[1]} estaciones · ${s.counts[2]} empresas · ${s.counts[3]} sensibles · ${s.counts[0]} alta criminalidad`)}</div>
                {s.hot.map((h, i) => <div key={i} onClick={() => trigger("patrolTool", "jump", i)} style={{ cursor: "pointer", padding: "6rem 0", borderTop: i > 0 ? "1rem solid #3e4759" : "none" }}>
                    <div>{`${kinds[h.kind]}${h.name} · ${h.crime} % ${h.trend > 2 ? "▲" : h.trend < -2 ? "▼" : "●"}${h.trend !== 0 ? ` ${h.trend > 0 ? "+" : ""}${h.trend}` : ""}`}</div>
                    <div style={{ fontSize: "12rem", color: h.lastMin < 0 ? "#ffb4ab" : M3.ink2 }}>
                        {t(`${h.lastMin < 0 ? "seit Stunden keine Streife" : `Streife vor ${h.lastMin} min`} · Nacht ×${(h.night / 10).toFixed(1)} · Tag ×${(h.day / 10).toFixed(1)}`,
                            `${h.lastMin < 0 ? "no patrol for hours" : `patrolled ${h.lastMin} min ago`} · night ×${(h.night / 10).toFixed(1)} · day ×${(h.day / 10).toFixed(1)}`,
                            `${h.lastMin < 0 ? "pas de patrouille depuis des heures" : `patrouillé il y a ${h.lastMin} min`} · nuit ×${(h.night / 10).toFixed(1)} · jour ×${(h.day / 10).toFixed(1)}`,
                            `${h.lastMin < 0 ? "sin patrulla desde hace horas" : `patrullado hace ${h.lastMin} min`} · noche ×${(h.night / 10).toFixed(1)} · día ×${(h.day / 10).toFixed(1)}`)}</div>
                </div>)}
                <div style={{ fontSize: "12rem" }}>{t("Klick: Kamera springt hin", "Click: camera jumps there")}</div>
            </div>}
            </>}
            <div style={{ display: "flex", margin: mini ? "10rem -4rem 0" : "0 -4rem" }}>
                <button style={{ ...btn(false), opacity: s.canUndo ? 1 : 0.4 }} disabled={!s.canUndo} onClick={() => trigger("patrolTool", "undo")}>{t("Rückgängig", "Undo")}</button>
                <button style={{ ...btn(false), opacity: s.canRedo ? 1 : 0.4 }} disabled={!s.canRedo} onClick={() => trigger("patrolTool", "redo")}>{t("Wiederholen", "Redo")}</button>
                {s.phase === "draw" && <button style={btn(false)} onClick={() => trigger("patrolTool", "cancel")}>{t("Abbrechen", "Cancel")}</button>}
                <button style={btn(true)} onClick={() => trigger("patrolTool", "done")}>{t("Fertig", "Done")}</button>
            </div>
        </div>
    );
};
