// Tutorial pill: glides to the control the user should use and advances only when they have done it.
// No wiring into the panel: controls carry data-tour="id"; progress is read from the DOM and the home layout in store.
// Same for AMB, FIRE and POL (shared pages). Auto-starts once (Setting.TourDone, saved by the mod), restart from Settings › Display.
import { useEffect, useRef, useState } from "react";
import { store } from "./store";
import { bindValue, trigger, useValue } from "cs2/api";
import { open$ } from "./ems-panel";
import { Lang, tr, useLang } from "./i18n";
import "./tour.scss";

const tourDone$ = bindValue<boolean>("realisticEMS", "tourDone", true); // true until loaded: no flash of the tour
export const setTourDone = (v: boolean) => trigger("realisticEMS", "setTourDone", v);
const LAYOUTS = ["realisticEMS.home", "realisticEMS.homeClock"]; // home.tsx LAYOUT_KEY, CLOCK_KEY
const ls = (k: string) => { try { return store.getItem(k) ?? ""; } catch { return ""; } };
const snap = () => LAYOUTS.map(ls).join("|");
const has = (id: string) => !!document.querySelector(`[data-tour="${id}"]`);

interface Step { target: string; text: (l: Lang) => string; done?: (base: string) => boolean; } // no done = "Next" button
const S: Step[] = [
    { target: "dash-edit", done: () => has("dash-done"),
        text: l => tr(l, "Halte ein Widget gedrückt, um deine Startseite anzupassen", "Hold any widget to customise your home screen", "Maintenez un widget pour personnaliser votre accueil", "Mantén pulsado un widget para personalizar tu inicio") },
    { target: "wg-head", done: b => snap() !== b,
        text: l => tr(l, "Halte ein Widget gedrückt und ziehe es an einen neuen Platz", "Hold a widget and drag it somewhere new", "Maintenez un widget et déplacez-le ailleurs", "Mantén un widget y arrástralo a otro sitio") },
    { target: "wg-resize", done: b => snap() !== b,
        text: l => tr(l, "Ziehe einen Punkt am Rand, um die Größe zu ändern", "Drag a dot on its edge to resize it", "Faites glisser un point du bord pour redimensionner", "Arrastra un punto del borde para cambiar el tamaño") },
    { target: "wg-style", done: b => snap() !== b,
        text: l => tr(l, "Tippe auf den Stift, um Dienst oder Stil zu wechseln", "Tap the pen to switch its service or style", "Touchez le crayon pour changer de service ou de style", "Toca el lápiz para cambiar de servicio o estilo") },
    { target: "dash-add", done: () => has("creator"),
        text: l => tr(l, "Tippe auf Neu für ein weiteres Widget", "Tap Add for another widget", "Touchez Ajouter pour un autre widget", "Toca Añadir para otro widget") },
    { target: "creator", done: b => !has("creator") && snap() !== b,
        text: l => tr(l, "Wähle ein Widget aus der Liste", "Pick a widget from the list", "Choisissez un widget dans la liste", "Elige un widget de la lista") },
    { target: "dash-done", done: () => !has("dash-done"),
        text: l => tr(l, "Tippe auf Fertig, wenn du fertig bist", "Tap Done when you are finished", "Touchez Terminé quand vous avez fini", "Toca Hecho cuando termines") },
    { target: "app", done: () => has("page-Dash"),
        text: l => tr(l, "Tippe auf eine App, um zu starten", "Tap an app to start", "Touchez une app pour commencer", "Toca una app para empezar") },
    { target: "cog", done: () => has("page-sx"),
        text: l => tr(l, "Alle Optionen, Dunkelmodus und Farben findest du in den Einstellungen", "All options, dark mode and colours live in Settings", "Options, mode sombre et couleurs sont dans les réglages", "Opciones, modo oscuro y colores están en ajustes") },
    { target: "back", done: () => !has("page-sx"),
        text: l => tr(l, "Mit dem Pfeil geht es zurück", "The arrow takes you back", "La flèche vous ramène", "La flecha te lleva atrás") },
    { target: "", text: l => tr(l, "Optional (Beta): Krankenhausstationen zeichnen und im Skill-Baum neue freischalten. Einschalten unter Einstellungen › Disposition.", "Optional (beta): draw hospital wards and unlock more in the skill tree. Turn it on under Settings › Dispatch.", "En option (bêta) : dessinez les services et débloquez-en d'autres dans l'arbre de compétences. À activer dans Réglages › Régulation.", "Opcional (beta): dibuja las unidades y desbloquea más en el árbol de habilidades. Actívalo en Ajustes › Despacho.") },
    { target: "", text: l => tr(l, "Das war's! Über Einstellungen › Anzeige startest du die Tour neu.", "That's it! Restart the tour from Settings › Display.", "C'est tout ! Relancez la visite depuis Réglages › Affichage.", "¡Eso es todo! Reinicia el recorrido desde Ajustes › Pantalla.") },
];

let step = -1, base = "", listener: (() => void) | null = null;
const set = (n: number) => { step = n; base = snap(); listener?.(); };
const finish = () => { setTourDone(true); set(-1); };
/** Start (or restart) at the first step whose target is on screen. */
export const startTour = (from?: number) => set(from ?? Math.max(0, S.findIndex(s => has(s.target))));

const L = { next: ["Weiter", "Next", "Suivant", "Siguiente"], skip: ["Überspringen", "Skip", "Passer", "Saltar"], end: ["Fertig", "Done", "Terminer", "Terminar"] };
const w = (l: Lang, k: keyof typeof L) => tr(l, ...(L[k] as [string, string, string, string]));

export const EmsTour = () => {
    const open = useValue(open$);
    const lang = useLang();
    const [, tick] = useState(0);
    const rootRef = useRef<HTMLDivElement>(null);
    useEffect(() => {
        if (!open) return;
        listener = () => tick(n => n + 1);
        const id = setInterval(() => { // follow the target (the panel can be dragged) and watch for the step's goal
            if (step < 0) { if (!tourDone$.value && has("app")) startTour(); return; }
            if (S[step].done?.(base)) set(step + 1);
            tick(n => n + 1);
        }, 250);
        return () => { clearInterval(id); listener = null; };
    }, [open]);
    if (!open || step < 0) return null;
    const s = S[step], last = step === S.length - 1;
    const el = s.target ? document.querySelector(`[data-tour="${s.target}"]`) : null;
    const o = rootRef.current?.getBoundingClientRect(), r0 = el?.getBoundingClientRect(); // overlay may not start at the screen's corner: place relative to it
    const r = r0 && { left: r0.left - (o?.left ?? 0), top: r0.top - (o?.top ?? 0), width: r0.width, height: r0.height, bottom: r0.bottom - (o?.top ?? 0) };
    const vw = o?.width || window.innerWidth, vh = o?.height || window.innerHeight, pw = 380, ph = 56; // estimated pill size in px; only used for placing
    let x = (vw - pw) / 2, y = 24;
    if (r) { x = Math.max(8, Math.min(vw - pw - 8, r.left + r.width / 2 - pw / 2)); y = r.bottom + 14 + ph > vh ? r.top - ph - 14 : r.bottom + 14; }
    let dark = false;
    try { dark = store.getItem("realisticEMS.dark") === "1"; } catch { /* ignore */ }
    return (
        <div ref={rootRef} className={"ems-tour" + (dark ? " dark" : "")}>
            {r && <div className="ring" style={{ left: `${r.left - 4}px`, top: `${r.top - 4}px`, width: `${r.width + 8}px`, height: `${r.height + 8}px` }} />}
            <div className="pill" style={{ left: `${x}px`, top: `${y}px` }}>
                <span className="n">{step + 1}/{S.length}</span>
                <span className="txt">{s.text(lang)}</span>
                {(!s.done || !r) && !last ? <button className="go" onClick={() => set(step + 1)}>{w(lang, "next")}</button> : null}
                {last ? <button className="go" onClick={finish}>{w(lang, "end")}</button> : <button onClick={finish}>{w(lang, "skip")}</button>}
            </div>
        </div>
    );
};
