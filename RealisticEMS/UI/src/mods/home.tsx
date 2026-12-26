// Home screen: port of UI/prototype/home-android-auto.html (rail, widget grid, Add panel + widget editor, rail clock popup).
// Pure view: EmsPanel (ems-panel.tsx) fills SvcData from the real snapshots. Layout/clock settings live in store.
// cohtml has no gap, color-mix, container units, :has or grid: colours are mixed here (mix), the prototype's @container rules
// use the widget size, and text that must stay on one line is built as ONE string (separate text nodes wrap apart in cohtml).
import { CSSProperties, MouseEvent as RMouse, ReactNode, WheelEvent as RWheel, useEffect, useRef, useState } from "react";
import { store } from "./store";
import { createPortal } from "react-dom";
import { bindValue, useValue } from "cs2/api";
import { Scrollable } from "cs2/ui";
import styles from "./home.module.scss";
import { tr, useLang } from "./i18n";
import { SK_X, closedWhy, nextSkill, rp, useEco, wardLoads } from "./economy";
import { BY, wardAb, wardName } from "./wards";
import { useWardsOn } from "./wards-link";

export type Svc = "amb" | "fire" | "pol";
export interface Row { lv: string; color: string; reason: string; unit: string; }
/** Numbers of one service, from its snapshot (ems-panel.tsx svcData). */
export interface SvcData {
    free: number; total: number; open: number; resp: number | null; today: number; trend: number[]; respTrend: number[];
    rows: Row[]; onCall: number; returning: number; beds: [number, number]; hospitals: { name: string; pct: number; key: string; accepts: boolean }[];
    inTime?: number | null; peak?: number; sev?: { l: string; c: string; p: number }[]; alerts?: { hi: boolean; title: string; text: string }[]; // app dashboard widgets
}

const IC: Record<string, string> = { // Google Material Icons (Apache 2.0), same paths as the prototype sprite
    Hospital: "M19 3H5c-1.1 0-1.99.9-1.99 2L3 19c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2zm-1 11h-4v4h-4v-4H6v-4h4V6h4v4h4v4z",
    Fire: "M13.5.67s.74 2.65.74 4.8c0 2.06-1.35 3.73-3.41 3.73-2.07 0-3.63-1.67-3.63-3.73l.03-.36C5.21 7.51 4 10.62 4 14c0 4.42 3.58 8 8 8s8-3.58 8-8C20 8.61 17.41 3.8 13.5.67zM11.71 19c-1.78 0-3.22-1.4-3.22-3.14 0-1.62 1.05-2.76 2.81-3.12 1.77-.36 3.6-1.21 4.62-2.58.39 1.29.59 2.65.59 4.04 0 2.65-2.15 4.8-4.8 4.8z",
    Shield: "M12 1 3 5v6c0 5.55 3.84 10.74 9 12 5.16-1.26 9-6.45 9-12V5l-9-4zm0 10.99h7c-.53 4.12-3.28 7.79-7 8.94V12H5V6.3l7-3.11v8.8z",
    Book: "M18 2H6c-1.1 0-2 .9-2 2v16c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V4c0-1.1-.9-2-2-2zM9 4h2v5l-1-.75L9 9V4zm9 16H6V4h1v9l3-2.25L13 13V4h5v16z",
    Cog: "M19.14 12.94c.04-.3.06-.61.06-.94 0-.32-.02-.64-.07-.94l2.03-1.58a.49.49 0 0 0 .12-.61l-1.92-3.32a.488.488 0 0 0-.59-.22l-2.39.96c-.5-.38-1.03-.7-1.62-.94l-.36-2.54a.484.484 0 0 0-.48-.41h-3.84c-.24 0-.43.17-.47.41l-.36 2.54c-.59.24-1.13.57-1.62.94l-2.39-.96c-.22-.08-.47 0-.59.22L2.74 8.87c-.12.21-.08.47.12.61l2.03 1.58c-.05.3-.09.63-.09.94s.02.64.07.94l-2.03 1.58a.49.49 0 0 0-.12.61l1.92 3.32c.12.22.37.29.59.22l2.39-.96c.5.38 1.03.7 1.62.94l.36 2.54c.05.24.24.41.48.41h3.84c.24 0 .44-.17.47-.41l.36-2.54c.59-.24 1.13-.56 1.62-.94l2.39.96c.22.08.47 0 .59-.22l1.92-3.32c.12-.22.07-.47-.12-.61l-2.01-1.58zM12 15.6c-1.98 0-3.6-1.62-3.6-3.6s1.62-3.6 3.6-3.6 3.6 1.62 3.6 3.6-1.62 3.6-3.6 3.6z",
    Close: "M19 6.41 17.59 5 12 10.59 6.41 5 5 6.41 10.59 12 5 17.59 6.41 19 12 13.41 17.59 19 19 17.59 13.41 12z",
    Pen: "M3 17.25V21h3.75L17.81 9.94l-3.75-3.75L3 17.25zM20.71 7.04a1 1 0 0 0 0-1.41l-2.34-2.34a1 1 0 0 0-1.41 0l-1.83 1.83 3.75 3.75 1.83-1.83z",
    Plus: "M19 13h-6v6h-2v-6H5v-2h6V5h2v6h6v2z",
    Search: "M15.5 14h-.79l-.28-.27A6.471 6.471 0 0 0 16 9.5 6.5 6.5 0 1 0 9.5 16c1.61 0 3.09-.59 4.23-1.57l.27.28v.79l5 4.99L20.49 19l-4.99-5zm-6 0C7.01 14 5 11.99 5 9.5S7.01 5 9.5 5 14 7.01 14 9.5 11.99 14 9.5 14z",
    Truck: "M20 8h-3V4H3c-1.1 0-2 .9-2 2v11h2c0 1.66 1.34 3 3 3s3-1.34 3-3h6c0 1.66 1.34 3 3 3s3-1.34 3-3h2v-5l-3-4zM6 18.5c-.83 0-1.5-.67-1.5-1.5s.67-1.5 1.5-1.5 1.5.67 1.5 1.5-.67 1.5-1.5 1.5zm13.5-9l1.96 2.5H17V9.5h2.5zm-1.5 9c-.83 0-1.5-.67-1.5-1.5s.67-1.5 1.5-1.5 1.5.67 1.5 1.5-.67 1.5-1.5 1.5z",
    Phone: "M6.62 10.79c1.44 2.83 3.76 5.14 6.59 6.59l2.2-2.2c.27-.27.67-.36 1.02-.24 1.12.37 2.33.57 3.57.57.55 0 1 .45 1 1V20c0 .55-.45 1-1 1-9.39 0-17-7.61-17-17 0-.55.45-1 1-1h3.5c.55 0 1 .45 1 1 0 1.25.2 2.45.57 3.57.11.35.03.74-.25 1.02l-2.2 2.2z",
    Pin: "M12 2C8.13 2 5 5.13 5 9c0 5.25 7 13 7 13s7-7.75 7-13c0-3.87-3.13-7-7-7zm0 9.5a2.5 2.5 0 0 1 0-5 2.5 2.5 0 0 1 0 5z",
    Back: "M20 11H7.83l5.59-5.59L12 4l-8 8 8 8 1.41-1.41L7.83 13H20v-2z",
    Up: "M4 12l1.41 1.41L11 7.83V20h2V7.83l5.58 5.59L20 12l-8-8-8 8z",
    Stats: "M5 9.2h3V19H5zM10.6 5h2.8v14h-2.8zm5.6 8H19v6h-2.8z",
};
export const Ic = ({ id, size = 24 }: { id: string; size?: number }) => <svg viewBox="0 0 24 24" width={size} height={size} fill="currentColor"><path d={IC[id]} /></svg>;

// ---- prototype palette (its own, not the panel's M3 theme) ----
interface Pal { card: string; card2: string; ink: string; }
const PAL: Record<"d" | "l", Pal> = { d: { card: "#1a1d24", card2: "#23272f", ink: "#f1f3f8" }, l: { card: "#ffffff", card2: "#f1f3f9", ink: "#1b1e26" } };
/** Background of the shell while the home screen shows (prototype --bg). */
export const homeBg = (dark: boolean) => (dark ? "#0d1016" : "#e9ecf3");
const rgb = (h: string) => { const n = parseInt(h.slice(1), 16); return [n >> 16, (n >> 8) & 255, n & 255]; };
const rgba = (h: string, a: number) => `rgba(${rgb(h).join(", ")}, ${a})`;
/** color-mix(in srgb, a p, b) */
const mix = (a: string, b: string, p: number) => { const x = rgb(a), y = rgb(b); return `rgb(${x.map((v, i) => Math.round(v * p + y[i] * (1 - p))).join(", ")})`; };

// ---- storage ----
export const LAYOUT_KEY = "realisticEMS.home", CLOCK_KEY = "realisticEMS.homeClock";
const load = <T,>(k: string): T | null => { try { return JSON.parse(store.getItem(k) ?? "null"); } catch { return null; } };
const save = (k: string, v: unknown) => { try { store.setItem(k, JSON.stringify(v)); } catch { /* ignore */ } };

// ---- grid model: items on a COLS x ROWS grid, sizes in cells ----
let COLS = 4, ROWS = 3, GAP = 14, GW = 1240; const LONG = 500, EDGE = 40; // GW/GH in rem
// ponytail: one grid is mounted at a time, so its height is module state set by HomeGrid (home 732, app dashboards less: title row + dock)
let GH = 732;
interface R { x: number; y: number; w: number; h: number; }
interface Clk { f?: number; h12?: number; sec?: number; date?: number; st?: number; }
interface It extends R { id: string; t: string; s?: Svc; parts?: string[]; clk?: Clk; v?: number; } // v = design variant (app dashboards)
type Z = [number, number];
type T4 = [string, string, string, string]; // de, en, fr, es
interface TDef { n: T4; desc: T4; svc?: 1; d: Z; sizes: Z[]; }
const HOME_TYPES: Record<string, TDef> = {
    map: { n: ["Stadtkarte", "City map", "Carte de la ville", "Mapa de la ciudad"], d: [2, 2], sizes: [[2, 2], [3, 2], [4, 2], [2, 3], [3, 3], [4, 3]],
        desc: ["Stadtübersicht mit jeder Einheit, jedem Einsatz und jeder Wache", "City overview with every unit, call and station", "Vue de la ville avec chaque unité, appel et caserne", "Vista de la ciudad con cada unidad, aviso y estación"] },
    live: { n: ["Live-Flotte", "Live fleet", "Flotte en direct", "Flota en vivo"], svc: 1, d: [2, 1], sizes: [[2, 1], [3, 1], [4, 1], [2, 2]],
        desc: ["Freie Einheiten, Betten und Reaktionszeit auf einen Blick", "Free units, beds and response time at a glance", "Unités libres, lits et délai en un coup d'œil", "Unidades libres, camas y respuesta de un vistazo"] },
    beds: { n: ["Betten", "Beds", "Lits", "Camas"], d: [1, 1], sizes: [[1, 1], [2, 1], [2, 2]],
        desc: ["Wie voll die Krankenhäuser sind", "How full the hospitals are", "Taux d'occupation des hôpitaux", "Cuán llenos están los hospitales"] },
    resp: { n: ["Reaktionszeit", "Response", "Réponse", "Respuesta"], svc: 1, d: [1, 1], sizes: [[1, 1], [2, 1], [2, 2]],
        desc: ["Durchschnittliche Reaktionszeit gegenüber dem Ziel", "Average response time against the target", "Délai moyen par rapport à l'objectif", "Tiempo de respuesta medio frente al objetivo"] },
    calls: { n: ["Aktive Einsätze", "Active calls", "Appels actifs", "Avisos activos"], svc: 1, d: [2, 1], sizes: [[1, 1], [2, 1], [2, 2], [3, 2]],
        desc: ["Offene Einsätze mit Stufe und Einheit", "Open calls with level and unit", "Appels ouverts avec niveau et unité", "Avisos abiertos con nivel y unidad"] },
    overview: { n: ["Dienstübersicht", "Service overview", "Aperçu des services", "Resumen de servicios"], d: [2, 2], sizes: [[2, 2], [3, 2], [2, 3], [4, 2], [3, 3]],
        desc: ["Rettungsdienst, Polizei und Feuerwehr nebeneinander", "Ambulance, police and fire side by side", "Ambulance, police et pompiers côte à côte", "Ambulancia, policía y bomberos lado a lado"] },
    hosp: { n: ["Krankenhäuser", "Hospitals", "Hôpitaux", "Hospitales"], d: [2, 2], sizes: [[2, 2], [3, 2], [2, 3]],
        desc: ["Bettenauslastung jedes Krankenhauses", "Bed load of every hospital", "Occupation des lits de chaque hôpital", "Ocupación de camas de cada hospital"] },
    today: { n: ["Einsätze heute", "Calls today", "Appels aujourd'hui", "Avisos hoy"], svc: 1, d: [2, 1], sizes: [[2, 1], [3, 1], [4, 1], [2, 2]],
        desc: ["Einsätze heute mit kleinem Trend", "Calls today with a small trend", "Appels du jour avec une petite tendance", "Avisos de hoy con una pequeña tendencia"] },
    units: { n: ["Freie Einheiten", "Free units", "Unités libres", "Unidades libres"], svc: 1, d: [1, 1], sizes: [[1, 1], [2, 1], [2, 2]],
        desc: ["Freie Einheiten der gesamten Flotte", "Free units out of the whole fleet", "Unités libres sur toute la flotte", "Unidades libres de toda la flota"] },
    keys: { n: ["Kennzahlen", "Key numbers", "Chiffres clés", "Cifras clave"], svc: 1, d: [2, 1], sizes: [[2, 1], [3, 1], [4, 1], [2, 2]],
        desc: ["Freie Einheiten, offene Einsätze und Reaktionszeit", "Free units, open calls and response time", "Unités libres, appels ouverts et délai", "Unidades libres, avisos abiertos y respuesta"] },
    status: { n: ["Einheitenstatus", "Unit status", "État des unités", "Estado de unidades"], svc: 1, d: [2, 2], sizes: [[2, 2], [3, 2], [2, 3]],
        desc: ["Wie viele Einheiten frei, unterwegs oder vor Ort sind", "How many units are free, on the way or on scene", "Combien d'unités sont libres, en route ou sur place", "Cuántas unidades están libres, en camino o en el lugar"] },
    stack: { n: ["Multi-Widget", "Multi widget", "Multi-widget", "Multi-widget"], svc: 1, d: [2, 1], sizes: [[1, 1], [2, 1], [3, 1], [4, 1], [2, 2], [3, 2]],
        desc: ["Bis zu 3 Widgets, die nacheinander durchlaufen", "Up to 3 widgets that scroll through one after another", "Jusqu'à 3 widgets qui défilent l'un après l'autre", "Hasta 3 widgets que se desplazan uno tras otro"] },
    trendw: { n: ["Reaktionstrend", "Response trend", "Tendance des délais", "Tendencia de respuesta"], svc: 1, d: [2, 1], sizes: [[2, 1], [3, 1], [4, 1], [2, 2]],
        desc: ["Durchschnittliche Reaktionszeit der letzten Stunden", "Average response time over the last hours", "Délai moyen sur les dernières heures", "Tiempo de respuesta medio de las últimas horas"] },
    wards: { n: ["Stationen", "Wards", "Services", "Unidades"], d: [2, 1], sizes: [[1, 1], [2, 1], [2, 2], [3, 2], [2, 3]],
        desc: ["RTW-Betten je Station in allen Krankenhäusern", "Ambulance beds per ward across all hospitals", "Lits ambulance par service, tous hôpitaux", "Camas de ambulancia por unidad en todos los hospitales"] },
    intake: { n: ["Aufnahme", "Hospital intake", "Admissions", "Admisiones"], d: [2, 1], sizes: [[1, 1], [2, 1], [2, 2], [3, 2], [2, 3]],
        desc: ["Welche Krankenhäuser gerade Rettungswagen aufnehmen", "Which hospitals take ambulances right now", "Quels hôpitaux acceptent les ambulances", "Qué hospitales aceptan ambulancias ahora"] },
    research: { n: ["Forschungspunkte", "Research points", "Points de recherche", "Puntos de investigación"], d: [1, 1], sizes: [[1, 1], [2, 1], [2, 2]],
        desc: ["Forschungspunkte und der nächste Skill", "Research points and the next skill", "Points de recherche et prochaine compétence", "Puntos de investigación y la próxima habilidad"] },
    clock: { n: ["Uhr", "Clock", "Horloge", "Reloj"], d: [2, 1], sizes: [[1, 1], [2, 1], [3, 1], [4, 1], [2, 2]],
        desc: ["Uhrzeit; beim Bearbeiten antippen, um den Stil zu ändern", "The time; tap it while editing to restyle", "L'heure ; touchez-la en mode édition pour changer le style", "La hora; púlsala al editar para cambiar el estilo"] },
};
/** need Setting.WardPlanning: not offered while it is off */
const WARD_T = ["wards", "intake", "research"];
const STK_MAX = 3, STK0 = ["beds", "resp", "units"];
let SEQ = 0;
const mk = (t: string, r: R, extra: Partial<It> = {}): It => ({ id: `${t}${Date.now().toString(36)}${SEQ++}`, t, ...r, ...extra });
/** home layout, or an app dashboard's (svc given): map, live, calls, response, beds (AMB) / free units, calls today */
// ---- app dashboards (dashboard-preview NewDashboard): 15 x 8 grid, its own widget set and sizes ----
const zs = (...a: Z[]) => a;
const APP_TYPES: Record<string, TDef> = {
    aresp: { n: ["Hilfsfrist", "Response target", "Délai cible", "Objetivo de respuesta"], svc: 1, d: [3, 3], sizes: zs([2, 2], [3, 2], [2, 3], [3, 3], [4, 3], [3, 4], [4, 4]),
        desc: ["Wie viele Einsätze in der Zielzeit erreicht werden", "How many calls are reached within the target time", "Part des appels atteints dans le délai", "Cuántos avisos se atienden a tiempo"] },
    afree: { n: ["Freie Einheiten", "Free units", "Unités libres", "Unidades libres"], svc: 1, d: [3, 3], sizes: zs([2, 2], [3, 2], [2, 3], [3, 3], [4, 3], [3, 4], [4, 4]),
        desc: ["Anteil der Fahrzeuge, die gerade frei sind", "Share of vehicles free right now", "Part des véhicules libres", "Parte de vehículos libres ahora"] },
    abeds: { n: ["Freie Betten", "Available beds", "Lits disponibles", "Camas libres"], d: [3, 2], sizes: zs([2, 2], [3, 2], [2, 3], [3, 3], [4, 3], [3, 4], [4, 4]),
        desc: ["Freie Krankenhausbetten in der Stadt", "Free hospital beds across the city", "Lits d'hôpital libres", "Camas de hospital libres"] },
    keys: { ...HOME_TYPES.keys, d: [5, 2], sizes: zs([5, 2], [6, 2], [5, 3], [6, 3], [7, 3]) },
    sev: { n: ["Einsätze nach Stufe", "Calls by severity", "Appels par gravité", "Avisos por gravedad"], svc: 1, d: [3, 4], sizes: zs([2, 3], [3, 3], [4, 3], [3, 4], [4, 4], [5, 4], [3, 5]),
        desc: ["Wie sich die Einsätze auf die Stufen verteilen", "How calls split across the levels", "Répartition des appels par niveau", "Reparto de avisos por nivel"] },
    map: { ...HOME_TYPES.map, d: [6, 5], sizes: zs([4, 3], [4, 4], [5, 4], [6, 4], [6, 5], [7, 5], [8, 5], [6, 6], [8, 6], [9, 6], [10, 6]) },
    calls: { ...HOME_TYPES.calls, d: [6, 2], sizes: zs([6, 2], [8, 2], [6, 3], [8, 3], [6, 4]) },
    today: { ...HOME_TYPES.today, d: [3, 2], sizes: zs([3, 2], [4, 2], [6, 2], [3, 3], [4, 3], [5, 3], [6, 3]) },
    hosp: { ...HOME_TYPES.hosp, d: [3, 4], sizes: zs([3, 3], [4, 3], [5, 3], [3, 4], [4, 4], [5, 4], [3, 5]) },
    wards: { ...HOME_TYPES.wards, d: [4, 3], sizes: zs([4, 2], [3, 3], [4, 3], [5, 3], [3, 4], [4, 4], [5, 4], [3, 5]) },
    intake: { ...HOME_TYPES.intake, d: [4, 3], sizes: zs([4, 2], [3, 3], [4, 3], [5, 3], [3, 4], [4, 4], [3, 5]) },
    research: { ...HOME_TYPES.research, d: [3, 3], sizes: zs([3, 3], [4, 3], [3, 4], [4, 4]) },
    alerts: { n: ["Hinweise", "Alerts", "Alertes", "Alertas"], svc: 1, d: [3, 4], sizes: zs([3, 3], [4, 3], [5, 3], [6, 3], [3, 4], [4, 4], [3, 5]),
        desc: ["Was gerade Aufmerksamkeit braucht", "What needs your attention right now", "Ce qui demande votre attention", "Lo que requiere tu atención"] },
};
/** design variants per app widget type (prototype "◐" chip cycles them) */
const METER_V: T4[] = [["Ring", "Ring", "Anneau", "Anillo"], ["Wellenbalken", "Wave bar", "Barre ondulée", "Barra ondulada"], ["Zahl + Verlauf", "Number + trend", "Nombre + tendance", "Número + tendencia"]];
const VARIANTS: Record<string, T4[]> = { aresp: METER_V, afree: METER_V, abeds: METER_V };
// ponytail: the active widget set and grid are module state, switched by HomeGrid (one grid on screen at a time)
let TYPES = HOME_TYPES;
const APP_LAYOUT: [string, number, number, number, number][] = [["aresp", 0, 0, 3, 3], ["afree", 0, 3, 3, 3], ["abeds", 0, 6, 3, 2], ["map", 3, 0, 6, 5], ["keys", 3, 5, 5, 2],
    ["today", 8, 6, 3, 2], ["sev", 9, 0, 3, 4], ["hosp", 12, 0, 3, 4], ["calls", 9, 4, 6, 2], ["wards", 11, 6, 4, 2]];
const DEFAULT = (svc?: Svc, wardsOn = false): It[] => { const v: Svc = svc ?? "amb";
    if (svc) return APP_LAYOUT.filter(([t]) => (svc === "amb" || (t !== "abeds" && t !== "hosp")) && (t !== "wards" || (svc === "amb" && wardsOn))).map(([t, x, y, w, h]) => mk(t, { x, y, w, h }, APP_TYPES[t].svc ? { s: v } : {}));
    return [mk("map", { x: 0, y: 0, w: 2, h: 2 }), mk("live", { x: 2, y: 0, w: 2, h: 1 }, { s: v }), mk("calls", { x: 2, y: 1, w: 2, h: 1 }, { s: v }),
        svc && svc !== "amb" ? mk("units", { x: 0, y: 2, w: 1, h: 1 }, { s: v }) : mk("beds", { x: 0, y: 2, w: 1, h: 1 }), mk("resp", { x: 1, y: 2, w: 1, h: 1 }, { s: v }),
        ...(svc ? [mk("today", { x: 2, y: 2, w: 2, h: 1 }, { s: v })] : wardsOn ? [mk("wards", { x: 2, y: 2, w: 2, h: 1 })] : [])]; };
const sizesOf = (t: string): Z[] => TYPES[t].sizes;
const hit = (a: R, b: R) => a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h;
const area = (r: R) => r.w * r.h;
const same = (a: Z, w: number, h: number) => a[0] === w && a[1] === h;

/** Give `it` the rect r; widgets in the way move to the nearest free spot at their size, else at a smaller allowed size.
 *  Returns id -> new rect for `it` and everything that moved, or null when something has nowhere to go. */
const place = (L: It[], it: It, r: R): Map<string, R> | null => {
    if (r.x < 0 || r.y < 0 || r.x + r.w > COLS || r.y + r.h > ROWS) return null;
    const plan = new Map<string, R>([[it.id, r]]), busy: R[] = [r], moved = L.filter(o => o.id !== it.id && hit(o, r));
    L.forEach(o => o.id !== it.id && !moved.includes(o) && busy.push(o));
    for (const o of moved.sort((a, b) => area(b) - area(a))) {
        const opts: Z[] = [[o.w, o.h], ...sizesOf(o.t).filter(([w, h]) => w * h < area(o)).reverse()];
        let done: R | null = null;
        for (const [w, h] of opts) {
            for (let y = 0; y + h <= ROWS; y++) for (let x = 0; x + w <= COLS; x++) {
                const q = { x, y, w, h };
                if (!busy.some(b => hit(b, q)) && (!done || Math.hypot(x - o.x, y - o.y) < Math.hypot(done.x - o.x, done.y - o.y))) done = q;
            }
            if (done) break;
        }
        if (!done) return null;
        plan.set(o.id, done); busy.push(done);
    }
    return plan;
};
/** Pushed against grid sides: the biggest allowed size flush with those sides; ties go to few disturbed neighbours, then near (nx, ny). */
const stretch = (L: It[], it: It, e: { l: boolean; t: boolean; r: boolean; b: boolean }, nx: number, ny: number): R | null => {
    let best: R | null = null, score = 0;
    for (const [w, h] of sizesOf(it.t)) for (let y = 0; y + h <= ROWS; y++) for (let x = 0; x + w <= COLS; x++) {
        if ((e.l && x) || (e.t && y) || (e.r && x + w < COLS) || (e.b && y + h < ROWS)) continue;
        const plan = place(L, it, { x, y, w, h }); if (!plan) continue;
        const sc = w * h * 100 - (plan.size - 1) * 30 - Math.hypot(x - nx, y - ny);
        if (!best || sc > score) { best = { x, y, w, h }; score = sc; }
    }
    return best;
};
const spotFor = (L: It[], w: number, h: number): R | null => {
    for (let y = 0; y + h <= ROWS; y++) for (let x = 0; x + w <= COLS; x++) if (!L.some(o => hit(o, { x, y, w, h }))) return { x, y, w, h };
    return null;
};
/** Sizes offered on the detail page: the first 8, plus the widget's current and default size. */
const trayList = (t: string, cur?: It): Z[] => {
    const T = TYPES[t]; let ls = sizesOf(t).slice(0, 8);
    if (cur && !ls.some(z => same(z, cur.w, cur.h))) ls = [[cur.w, cur.h], ...ls.slice(0, 7)];
    if (!ls.some(z => same(z, T.d[0], T.d[1]))) ls = [T.d, ...ls.slice(0, 7)].sort((a, b) => a[0] * a[1] - b[0] * b[1] || a[0] - b[0]);
    return ls;
};
const valid = (l: unknown): l is It[] => Array.isArray(l) && l.every((i: It) => TYPES[i?.t] && sizesOf(i.t).some(z => same(z, i.w, i.h)) && i.x >= 0 && i.y >= 0 && i.x + i.w <= COLS && i.y + i.h <= ROWS);
const cellOf = () => ({ w: (GW - (COLS - 1) * GAP) / COLS, h: (GH - (ROWS - 1) * GAP) / ROWS });
const rectOf = (r: R) => { const c = cellOf(); return { left: r.x * (c.w + GAP), top: r.y * (c.h + GAP), width: r.w * c.w + (r.w - 1) * GAP, height: r.h * c.h + (r.h - 1) * GAP }; };

// ---- small helpers ----
const pct = (a: number, b: number) => (b > 0 ? Math.round((a / b) * 100) : 0);
const clamp = (p: number) => Math.max(0, Math.min(100, p));
/** edit accent on an app dashboard (home keeps the default yellow) */
const APP_ACC: Record<Svc, string> = { amb: "#f2b705", fire: "#c8372d", pol: "#2f5fd0" };
const SV_C: Record<Svc, string> = { amb: "#f2b705", fire: "#e8742e", pol: "#4a6fe0" };
const SV_IC: Record<Svc, string> = { amb: "Hospital", fire: "Fire", pol: "Shield" };
const SV_N: Record<Svc, T4> = { amb: ["Rettungsdienst", "Ambulance", "Ambulance", "Ambulancia"], fire: ["Feuerwehr", "Fire brigade", "Sapeurs-pompiers", "Bomberos"], pol: ["Polizei", "Police", "Police", "Policía"] };
const SV_U: Record<Svc, T4> = { amb: ["Rettungswagen", "Ambulances", "Ambulances", "Ambulancias"], fire: ["Löschfahrzeuge", "Engines", "Engins", "Autobombas"], pol: ["Streifen", "Patrols", "Patrouilles", "Patrullas"] };
const SV_TODAY: Record<Svc, T4> = { amb: ["Rettungseinsätze heute", "Ambulance calls today", "Interventions ambulance aujourd'hui", "Avisos de ambulancia hoy"],
    fire: ["Feuerwehreinsätze heute", "Fire brigade calls today", "Interventions des pompiers aujourd'hui", "Avisos de bomberos hoy"], pol: ["Polizeieinsätze heute", "Police calls today", "Interventions de police aujourd'hui", "Avisos de policía hoy"] };
const loadColor = (p: number) => (p >= 100 ? "#e8473e" : p >= 80 ? "#f08a24" : "#3ddc97");
const Meter = ({ p, c, bg }: { p: number; c: string; bg?: string }) => <div className={styles.meter} style={bg ? { backgroundColor: bg } : undefined}><i style={{ width: `${clamp(p)}%`, backgroundColor: c }} /></div>;
const Dot = ({ c, ic, P, size = 34 }: { c: string; ic: string; P: Pal; size?: number }) =>
    <span className={styles.dot} style={{ width: `${size}rem`, height: `${size}rem`, backgroundColor: mix(c, P.card, 0.5), color: mix(c, P.ink, 0.55) }}><Ic id={ic} size={20} /></span>;

// ---- clock (rail + widget): six faces; sizes follow the box like the prototype's container units ----
/** arc of fraction p (0..1) on a circle of radius rr around cx,cy, starting at 12 o'clock (stroke-dasharray does not render in cohtml) */
const arc = (cx: number, cy: number, rr: number, p: number) => { const q = Math.max(0.001, Math.min(0.9999, p)), a = q * 2 * Math.PI;
    return `M ${cx} ${cy - rr} A ${rr} ${rr} 0 ${q > 0.5 ? 1 : 0} 1 ${(cx + rr * Math.sin(a)).toFixed(2)} ${(cy - rr * Math.cos(a)).toFixed(2)}`; };
const FACES = ["Digital", "Classic", "Minimal", "Stacked", "Ring", "Flip"];
const pad2 = (n: number) => String(n).padStart(2, "0");
// city numbers from CityStats.cs: the clock's "Day" line and the stat below the rail clock
interface CityStats { speed: number; pop: number; happy: number; money: number; unlimited: boolean; day: number; }
const cityStats$ = bindValue<CityStats | null>("realisticEMS", "cityStats", null);
const group = (n: number) => String(Math.round(Math.abs(n))).replace(/\B(?=(\d{3})+(?!\d))/g, ",");
const short = (n: number) => { const a = Math.abs(n), s = n < 0 ? "-" : ""; return a >= 1e9 ? `${s}${(a / 1e9).toFixed(1)}B` : a >= 1e6 ? `${s}${(a / 1e6).toFixed(1)}M` : a >= 1e4 ? `${s}${Math.round(a / 1e3)}k` : `${s}${group(a)}`; };
/** "stat below" choices (prototype STATS without traffic flow, which the game only computes in its info view); index 0 = off */
const STATS: [T4, (c: CityStats) => string][] = [
    [["Tempo", "Game speed", "Vitesse", "Velocidad"], c => (c.speed > 0 ? `×${c.speed}` : "II")],
    [["Einwohner", "Population", "Population", "Población"], c => group(c.pop)],
    [["Kontostand", "Balance", "Solde", "Saldo"], c => (c.unlimited ? "∞" : `$${short(c.money)}`)],
    [["Zufriedenheit", "Happiness", "Bonheur", "Felicidad"], c => `${c.happy}%`],
];
const Stat = ({ i }: { i: number }) => { // the chip below the rail clock
    const lang = useLang(), c = useValue(cityStats$), S = STATS[i - 1];
    return S && c ? <div className={styles.rst}><span>{tr(lang, ...S[0])}</span><b>{S[1](c)}</b></div> : null;
};
const Clock = ({ o, P, w, h }: { o: Clk; P: Pal; w?: number; h?: number }) => {
    const lang = useLang(), c = useValue(cityStats$), n = c?.day ?? 0;
    return <><Face o={o} P={P} w={w} h={h} />{!!o.date && c && <div className={styles.cd} style={w == null ? undefined : { fontSize: `${Math.min(0.09 * w, 0.15 * (h ?? 0))}rem` }}>{tr(lang, `Tag ${n}`, `Day ${n}`, `Jour ${n}`, `Día ${n}`)}</div>}</>;
};
const Face = ({ o, P, w, h }: { o: Clk; P: Pal; w?: number; h?: number }) => { // no w/h = the rail clock
    const [now, setNow] = useState(() => new Date());
    useEffect(() => { const i = setInterval(() => setNow(new Date()), 1000); return () => clearInterval(i); }, []);
    const hr = now.getHours(), mi = now.getMinutes(), se = now.getSeconds(), f = o.f ?? 0, W = w ?? 0, H = h ?? 0, rail = w == null;
    const hh = o.h12 ? String(hr % 12 || 12) : pad2(hr), mm = pad2(mi), ss = pad2(se), ap = o.h12 ? (hr < 12 ? " AM" : " PM") : "";
    const hand = (deg: number, l: number, sw: number, cls: string) => <line className={cls} y2={-l} strokeWidth={sw} transform={`rotate(${deg})`} />;
    const hands = (k: number) => <>{hand((hr % 12 + mi / 60) * 30, 24, 4 * k, styles.hh)}{hand((mi + se / 60) * 6, 36, 3 * k, styles.mh)}{o.sec ? hand(se * 6, 40, 1.5, styles.sh) : null}</>;
    const sv = rail ? 64 : Math.min(0.92 * W, 0.7 * H);
    const svg = (children: ReactNode) => <svg viewBox="-50 -50 100 100" width={sv} height={sv} style={{ width: `${sv}rem`, height: `${sv}rem` }}>{children}</svg>;
    if (f === 1) return svg(<>{Array.from({ length: 12 }, (_, i) => <line key={i} className={styles.tk} y1={-45} y2={i % 3 ? -42 : -39} transform={`rotate(${i * 30})`} />)}{hands(1)}</>);
    if (f === 2) return svg(<>{[0, 90, 180, 270].map(a => <circle key={a} className={styles.dt} cy={-44} r={2.2} transform={`rotate(${a})`} />)}{hands(0.5)}<circle r={2.5} fill={P.ink} /></>);
    if (f === 3) return <div className={styles.cs} style={{ fontSize: `${rail ? 26 : Math.min(0.34 * W, 0.36 * H)}rem` }}>{hh}<br />{mm}{(o.sec || ap) && <i>{o.sec ? ss + ap : ap.trim()}</i>}</div>;
    if (f === 4) return svg(<><circle r={44} className={styles.rg} /><path className={styles.ra} d={arc(0, 0, 44, Math.max(0.02, (o.sec ? se : mi) / 60))} />
        <text y={7} textAnchor="middle" fontSize={22} fontWeight={600} fill={P.ink}>{`${hh}:${mm}`}</text></>);
    if (f === 5) {
        const fs = rail ? 16 : Math.min(0.13 * W, 0.3 * H), sp = { fontSize: `${fs}rem`, padding: rail ? "4rem 5rem" : `${0.03 * H}rem ${0.016 * W}rem`, backgroundColor: rgba(P.ink, 0.12) };
        return <div className={styles.fl}>{[...hh.padStart(2, "0")].map((c, i) => <span key={i} style={sp}>{c}</span>)}<em style={{ fontSize: `${fs}rem` }}>:</em>{[...mm].map((c, i) => <span key={i + 9} style={sp}>{c}</span>)}</div>;
    }
    const txt = `${hh}:${mm}${o.sec ? ":" + ss : ""}${ap}`;
    return <div className={`${styles.ct} ${rail ? styles.ctRail : ""}`} style={{ fontSize: `${rail ? 22 : Math.min((1.5 * W) / txt.length, 0.44 * H)}rem` }}>{txt}</div>;
};

// ---- widgets ----
type Tx = (de: string, en: string, fr?: string, es?: string) => string;
type Go = (s: Svc, page: "Statistik" | "Operations", units?: boolean) => void;
interface Ctx { d: Record<Svc, SvcData | null>; svc: Svc; w: number; h: number; t: Tx; map: ReactNode; it: It; P: Pal; go: Go; }
const Empty = ({ t }: { t: Tx }) => <div className={styles.wEmpty}>{t("Keine Daten", "No data", "Aucune donnée", "Sin datos")}</div>;
const Big = ({ v, u, top }: { v: string | number; u?: string; top?: boolean }) => <>{!top && <div className={styles.grow} />}<div className={`${styles.big} ${top ? styles.bigTop : ""}`}>{u ? `${v} ` : String(v)}{u && <small>{u}</small>}</div></>;
const Head = ({ svc, label, P }: { svc: Svc; label: string; P: Pal }) => <div className={styles.svcHead}><Dot c={SV_C[svc]} ic={SV_IC[svc]} P={P} />{label}</div>;
const Spark = ({ v, c }: { v: number[]; c: string }) => {
    const hi = Math.max(1, ...v), pts = v.length > 1 ? v.map((x, i) => `${(i / (v.length - 1)) * 100},${36 - (x / hi) * 32}`).join(" ") : "";
    return <svg className={styles.spark} viewBox="0 0 100 40" preserveAspectRatio="none">{pts && <polyline points={pts} fill="none" stroke={c} strokeWidth={2.5} strokeLinejoin="round" strokeLinecap="round" vectorEffect="non-scaling-stroke" />}</svg>;
};
const LIVE: Record<Svc, [string, string][]> = { // per tile: colour, icon (prototype SV[*].lv)
    amb: [["#f2b705", "Truck"], ["#e8742e", "Hospital"], ["#4a6fe0", "Pin"]], fire: [["#e8742e", "Fire"], ["#e8473e", "Phone"], ["#4a6fe0", "Pin"]], pol: [["#4a6fe0", "Shield"], ["#e8742e", "Phone"], ["#1f8a70", "Pin"]] };

/** dashed rounded box drawn as separate dash segments (game UI: no dashed borders, no stroke-dasharray) */
const Dashed = ({ x, y, w, h, rr, c = "rgba(127, 127, 127, 0.4)" }: { x: number; y: number; w: number; h: number; rr: number; c?: string }) => {
    const D = 9, G = 7, k = 1, segs: string[] = [], line = (x0: number, y0: number, x1: number, y1: number) => { const L = Math.hypot(x1 - x0, y1 - y0), n = Math.max(1, Math.round((L + G) / (D + G))), st = L / n;
        for (let i = 0; i < n; i++) { const a = (i * st + (st - D) / 2) / L, b = (i * st + (st + D) / 2) / L; segs.push(`M${(x0 + (x1 - x0) * a).toFixed(1)} ${(y0 + (y1 - y0) * a).toFixed(1)}L${(x0 + (x1 - x0) * b).toFixed(1)} ${(y0 + (y1 - y0) * b).toFixed(1)}`); } };
    const R = Math.min(rr, w / 2, h / 2);
    line(R, k, w - R, k); line(w - k, R, w - k, h - R); line(w - R, h - k, R, h - k); line(k, h - R, k, R);
    const corners = `M${w - R} ${k}A${R - k} ${R - k} 0 0 1 ${w - k} ${R}M${w - k} ${h - R}A${R - k} ${R - k} 0 0 1 ${w - R} ${h - k}M${R} ${h - k}A${R - k} ${R - k} 0 0 1 ${k} ${h - R}M${k} ${R}A${R - k} ${R - k} 0 0 1 ${R} ${k}`;
    return <svg className={styles.dashed} viewBox={`0 0 ${w} ${h}`} style={{ left: `${x}rem`, top: `${y}rem`, width: `${w}rem`, height: `${h}rem` }}>
        <path d={segs.join("") + corners} fill="none" stroke={c} strokeWidth={2} strokeLinecap="round" /></svg>;
};
const availColor = (p: number) => (p >= 50 ? "#4fae6a" : p >= 20 ? "#f08a24" : "#e8473e");
/** prototype meter widget, ring design: title, availability-coloured ring sized to the widget */
const WAVE = "M0 8" + " q6 -8 12 0 q6 8 12 0".repeat(90);
const Meter3 = ({ c, p, title, sub }: { c: Ctx; p: number | null; title: string; sub?: string }) => { const r = Math.max(50, Math.min(c.w - 44, c.h - 70)), v = c.it.v ?? 0, col = availColor(p ?? 0);
    if (v > 0) return <div className={styles.pad}><div className={styles.wt}>{title}</div><div className={styles.grow} />
        <div className={styles.mBig}>{p == null ? "–" : `${p}%`}</div>{sub && <div className={styles.sub}>{sub}</div>}
        {v === 1 ? <div className={styles.wave}><div className={styles.waveTrack} /><div className={styles.waveFill} style={{ width: `${clamp(p ?? 0)}%` }}>
            <svg viewBox="0 0 2160 16" style={{ width: "2160rem", height: "16rem" }}><path d={WAVE} fill="none" stroke={col} strokeWidth={4} strokeLinecap="round" /></svg></div></div>
            : <Spark v={c.d[c.svc]?.trend ?? []} c={col} />}</div>;
    return <div className={styles.pad}><div className={styles.wt}>{title}</div><div className={styles.ring}><div className={styles.ringBox} style={{ width: `${r}rem`, height: `${r}rem` }}>
        <svg viewBox="0 0 160 160" style={{ width: `${r}rem`, height: `${r}rem` }}><circle cx={80} cy={80} r={64} fill="none" stroke={mix(c.P.ink, c.P.card, 0.12)} strokeWidth={16} />
            {(p ?? 0) > 0 && <path d={arc(80, 80, 64, (p ?? 0) / 100)} fill="none" stroke={col} strokeWidth={16} strokeLinecap="round" />}</svg>
        <b style={{ fontSize: `${Math.max(16, r * 0.19)}rem` }}>{p == null ? "–" : `${p}%`}</b></div></div></div>; };
// ---- ward planning widgets (Wards.cs, AMB data): components because they subscribe to the ward binding ----
const WardOff = ({ t }: { t: Tx }) => <div className={styles.wEmpty}>{t("Stationsplanung ist aus", "Ward planning is off", "La planification des services est désactivée", "La planificación de unidades está desactivada")}</div>;
const WardBeds = ({ c: { w, h, t } }: { c: Ctx }) => { useEco(); const on = useWardsOn(), lang = useLang(), l = wardLoads().filter(x => BY[x.id]), wide = w >= 330;
    if (!on) return <WardOff t={t} />;
    return <div className={styles.pad}><div className={`${styles.wt} ${styles.wtList}`}>{t("RTW-Betten je Station", "Ambulance beds by ward", "Lits ambulance par service", "Camas de ambulancia por unidad")}</div>
        {l.length === 0 ? <div className={styles.wEmpty}>{t("Noch keine Stationen geplant", "No wards planned yet", "Aucun service planifié", "Aún no hay unidades planificadas")}</div>
            : l.slice(0, Math.max(2, Math.floor((h - 66) / 26))).map(x => { const p = x.limit ? pct(x.used, x.limit) : 100;
                return <div key={x.id} className={styles.hrow}><span style={{ width: wide ? "150rem" : "52rem" }}>{wide ? wardName(BY[x.id], lang) : wardAb(BY[x.id], lang)}</span><Meter p={p} c={loadColor(p)} /><em style={{ width: "58rem" }}>{`${x.used}/${x.limit}`}</em></div>; })}</div>; };
const Intake = ({ c: { d, h, t } }: { c: Ctx }) => { useEco(); const on = useWardsOn(), x = d.amb;
    if (!on) return <WardOff t={t} />;
    if (!x) return <Empty t={t} />;
    const l = x.hospitals.map(o => ({ ...o, why: closedWhy(o.key) || (o.accepts ? 0 : 2) })).sort((a, b) => +!!b.why - +!!a.why), open = l.filter(o => !o.why).length; // closed ones first
    return <div className={styles.pad}><div className={`${styles.wt} ${styles.wtList}`}>{`${t("Aufnehmende Krankenhäuser", "Hospitals admitting", "Hôpitaux qui admettent", "Hospitales que admiten")}: ${open}/${l.length}`}</div>
        {l.length === 0 ? <div className={styles.wEmpty}>–</div> : l.slice(0, Math.max(2, Math.floor((h - 66) / 26))).map(o => <div key={o.key} className={styles.hrow}><span style={{ flex: 1, width: "auto", minWidth: 0 }}>{o.name}</span>
            <em style={{ width: "auto", whiteSpace: "nowrap", color: o.why ? "#e8473e" : "#4fae6a" }}>{o.why === 1 ? t("Gesperrt", "Closed by you", "Fermé par vous", "Cerrado por ti") : o.why ? t("Überlastet", "Overcrowded", "Saturé", "Saturado") : t("Nimmt auf", "Admitting", "Admet", "Admite")}</em></div>)}</div>; };
const Research = ({ c: { t, P } }: { c: Ctx }) => { useEco(); const on = useWardsOn(), n = nextSkill(), pts = rp();
    if (!on) return <WardOff t={t} />;
    const name = n && t(n.de, n.en, SK_X[n.id]?.[0], SK_X[n.id]?.[1]);
    return <div className={styles.pad}><Head svc="amb" label={t("Forschungspunkte", "Research points", "Points de recherche", "Puntos de investigación")} P={P} /><Big v={pts} u={n ? `/ ${n.cost}` : undefined} />
        <Meter p={n ? pct(pts, n.cost) : 100} c={SV_C.amb} /><div className={styles.sub}>{!n ? t("Alles freigeschaltet", "Everything unlocked", "Tout est débloqué", "Todo desbloqueado")
            : `${pts >= n.cost ? t("Freischaltbar", "Ready to unlock", "À débloquer", "Listo para desbloquear") : t("Als Nächstes", "Next", "Ensuite", "Siguiente")}: ${name}`}</div></div>; };
const RENDER: Record<string, (c: Ctx) => ReactNode> = {
    wards: c => <WardBeds c={c} />,
    intake: c => <Intake c={c} />,
    research: c => <Research c={c} />,
    beds: ({ d, w, h, t, P }) => { const x = d.amb; if (!x) return <Empty t={t} />; const p = pct(x.beds[0], x.beds[1]), r = Math.max(40, Math.min(150, h - 66, w - 44));
        return <div className={styles.pad}><div className={styles.wt}>{t("Betten belegt", "Beds used", "Lits occupés", "Camas ocupadas")}</div>
            <div className={styles.ring}><div className={styles.ringBox} style={{ width: `${r}rem`, height: `${r}rem` }}><svg viewBox="0 0 160 160" width={r} height={r} style={{ width: `${r}rem`, height: `${r}rem` }}>
                <circle cx={80} cy={80} r={64} fill="none" stroke={mix(P.ink, P.card, 0.12)} strokeWidth={16} />
                {p > 0 && <path d={arc(80, 80, 64, p / 100)} fill="none" stroke={SV_C.amb} strokeWidth={16} strokeLinecap="round" />}</svg>
                <b>{`${p}%`}</b></div></div></div>; },
    resp: ({ d, svc, t }) => { const x = d[svc]; if (!x) return <Empty t={t} />;
        return <div className={styles.pad}><div className={styles.wt}>{t("Ø Reaktionszeit", "Avg. response", "Délai moyen", "Respuesta media")}</div>
            <Big v={x.resp == null ? "–" : Math.round(x.resp)} u={x.resp == null ? undefined : t("Min.", "min", "min", "min")} />
            <Meter p={x.resp == null ? 0 : (x.resp / 15) * 100} c={x.resp != null && x.resp > 15 ? "#e8473e" : SV_C[svc]} /><div className={styles.sub}>{t("Ziel 15 Min.", "target 15 min", "objectif 15 min", "objetivo 15 min")}</div></div>; },
    units: ({ d, svc, t, P }) => { const x = d[svc]; if (!x) return <Empty t={t} />;
        return <div className={styles.pad}><Head svc={svc} label={t(...SV_U[svc])} P={P} /><Big v={x.free} u={`/ ${x.total}`} /><Meter p={pct(x.free, x.total)} c={SV_C[svc]} />
            <div className={styles.sub}>{t("jetzt frei", "free right now", "libres maintenant", "libres ahora")}</div></div>; },
    calls: ({ d, svc, h, t }) => { const x = d[svc]; if (!x) return <Empty t={t} />;
        return <div className={styles.pad}><div className={`${styles.wt} ${styles.wtCalls}`}>{t("Aktive Einsätze", "Active calls", "Appels actifs", "Avisos activos")}</div>
            {x.rows.length === 0 ? <div className={styles.wEmpty}>{t("Keine offenen Einsätze", "No open calls", "Aucun appel ouvert", "Sin avisos abiertos")}</div>
                : x.rows.slice(0, Math.max(1, Math.floor((h - 66) / 49))).map((r, i) => <div key={i} className={styles.crow}><span className={styles.lv} style={{ backgroundColor: r.color }}>{r.lv}</span><span className={styles.crowT}>{r.reason}</span><em>{r.unit}</em></div>)}</div>; },
    keys: ({ d, svc, t, P }) => { const x = d[svc]; if (!x) return <Empty t={t} />;
        return <div className={styles.pad}><Head svc={svc} label={t(...SV_N[svc])} P={P} /><div className={styles.stats}>{[[`${x.free} / ${x.total}`, t("Einheiten frei", "Units free", "Unités libres", "Unidades libres")], [String(x.open), t("Offene Einsätze", "Open calls", "Appels ouverts", "Avisos abiertos")],
            [x.resp == null ? "–" : `${Math.round(x.resp)} ${t("Min.", "min", "min", "min")}`, t("Ø Reaktionszeit", "Avg. response", "Délai moyen", "Respuesta media")]].map(([b, s], i) => <div key={i} className={styles.stat}><b>{b}</b><span>{s}</span></div>)}</div></div>; },
    status: ({ d, svc, t }) => { const x = d[svc]; if (!x) return <Empty t={t} />;
        return <div className={styles.pad}><div className={`${styles.wt} ${styles.wtList}`}>{t(...SV_U[svc])}</div>{([[t("Frei", "Free", "Libre", "Libre"), x.free], [t("Im Einsatz", "On a call", "En intervention", "En aviso"), x.onCall], [t("Rückfahrt", "Returning", "Retour", "Regresando"), x.returning]] as [string, number][])
            .map(([l, n], i) => <div key={i} className={styles.hrow}><span>{l}</span><Meter p={pct(n, x.total)} c={SV_C[svc]} /><em>{String(n)}</em></div>)}</div>; },
    today: ({ d, svc, t }) => { const x = d[svc]; if (!x) return <Empty t={t} />;
        return <div className={styles.pad}><div className={styles.wt}>{t(...SV_TODAY[svc])}</div><Big v={x.today} top /><Spark v={x.trend} c={SV_C[svc]} /></div>; },
    trendw: ({ d, svc, t }) => { const x = d[svc]; if (!x) return <Empty t={t} />;
        return <div className={styles.pad}><div className={styles.wt}>{t("Reaktionszeit", "Response time", "Délai d'intervention", "Tiempo de respuesta")}</div><Big v={x.resp == null ? "–" : `${Math.round(x.resp)} ${t("Min.", "min", "min", "min")}`} top /><Spark v={x.respTrend} c={SV_C[svc]} /></div>; },
    overview: ({ d, t, P }) => <div className={styles.pad}><div className={`${styles.wt} ${styles.wtOv}`}>{t("Dienstübersicht", "Service overview", "Aperçu des services", "Resumen de servicios")}</div>
        {(["amb", "pol", "fire"] as Svc[]).filter(k => d[k]).map(k => { const x = d[k]!; return <div key={k} className={styles.ovr}><Dot c={SV_C[k]} ic={SV_IC[k]} P={P} /><div><b>{t(...SV_N[k])}</b><small>{t(`${x.free} von ${x.total} frei`, `${x.free} of ${x.total} free`, `${x.free} sur ${x.total} libres`, `${x.free} de ${x.total} libres`)}</small><Meter p={pct(x.free, x.total)} c={SV_C[k]} /></div></div>; })}</div>,
    hosp: ({ d, h, t }) => { const x = d.amb; if (!x) return <Empty t={t} />;
        return <div className={styles.pad}><div className={`${styles.wt} ${styles.wtList}`}>{t("Krankenhäuser", "Hospitals", "Hôpitaux", "Hospitales")}</div>
            {x.hospitals.length === 0 ? <div className={styles.wEmpty}>–</div> : x.hospitals.slice(0, Math.max(2, Math.floor((h - 70) / 34))).map((s, i) => <div key={i} className={styles.hrow}><span>{s.name}</span><Meter p={s.pct} c={loadColor(s.pct)} /><em>{`${s.pct}%`}</em></div>)}</div>; },
    live: ({ d, svc, w, h, t, P, go }) => { const x = d[svc]; if (!x) return <Empty t={t} />;
        const short = h <= 190, tiny = h <= 120, narrow = w <= 300, bp = pct(x.beds[0], x.beds[1]), mn = t("Min.", "min", "min", "min");
        const tiles: [string, string, string, number][] = [ // value, unit, label, meter %
            [String(x.free), `/ ${x.total}`, svc === "pol" ? t("Streifen frei", "Patrols free", "Patrouilles libres", "Patrullas libres") : svc === "fire" ? t("Fahrzeuge frei", "Engines free", "Engins libres", "Autobombas libres") : t("Freie Einheiten", "Free units", "Unités libres", "Unidades libres"), pct(x.free, x.total)],
            svc === "amb" ? [`${bp}%`, "", t("Betten belegt", "Beds used", "Lits occupés", "Camas ocupadas"), bp] : [String(x.open), "", t("Offene Einsätze", "Open calls", "Appels ouverts", "Avisos abiertos"), Math.min(100, x.open * 10)],
            [x.resp == null ? "–" : String(Math.round(x.resp)), x.resp == null ? "" : mn, t("Ø Reaktionszeit", "Avg. response", "Délai moyen", "Respuesta media"), x.resp == null ? 0 : (x.resp / 15) * 100]];
        return <div className={`${styles.live} ${narrow ? styles.liveN : ""} ${short ? styles.liveS : ""}`}>
            <div className={styles.liveHead}><i className={styles.liveDot} />{t("Live", "Live", "En direct", "En vivo")}<em style={{ backgroundColor: rgba(SV_C[svc], 0.32) }}>{t(...SV_N[svc])}</em>
                {!tiny && <small>{t("gerade aktualisiert", "updated just now", "mis à jour à l'instant", "actualizado ahora mismo")}</small>}</div>
            <div className={styles.liveTiles}>{tiles.map((l, i) => { const [c, ic] = LIVE[svc][i]; return <div key={i} className={styles.lt} style={{ backgroundColor: mix(c, P.card2, 0.24) }}>
                {!short && <Dot c={c} ic={ic} P={P} size={30} />}<b>{l[1] ? `${l[0]} ` : l[0]}{l[1] && <small>{l[1]}</small>}</b><span className={styles.ll}>{l[2]}</span>
                {!short && <Meter p={l[3]} c={c} bg={rgba(c, 0.26)} />}</div>; })}</div>
            {!short && <div className={styles.btns}>
                <button className={styles.lpill} onClick={() => go(svc, "Statistik")}><Ic id="Stats" />{t("Statistik", "Statistics", "Statistiques", "Estadísticas")}</button>
                <button className={styles.lpill} onClick={() => go(svc, "Operations", true)}><Ic id="Truck" />{t("Flotte", "Fleet", "Flotte", "Flota")}</button></div>}
        </div>; },
    aresp: c => <Meter3 c={c} p={c.d[c.svc]?.inTime ?? null} title={c.t("Hilfsfrist", "Response target", "Délai cible", "Objetivo de respuesta")} />,
    afree: c => { const x = c.d[c.svc]; return <Meter3 c={c} p={x ? pct(x.free, x.total) : null} title={c.t("Freie Einheiten", "Free units", "Unités libres", "Unidades libres")} sub={x ? c.t(`${x.free} von ${x.total} frei`, `${x.free} of ${x.total} free`, `${x.free} sur ${x.total} libres`, `${x.free} de ${x.total} libres`) : undefined} />; },
    abeds: c => { const x = c.d.amb; return <Meter3 c={c} p={x && x.beds[1] ? 100 - pct(x.beds[0], x.beds[1]) : null} title={c.t("Freie Betten", "Available beds", "Lits disponibles", "Camas libres")} />; },
    sev: ({ d, svc, t }) => { const x = d[svc]; if (!x?.sev) return <Empty t={t} />;
        return <div className={styles.pad}><div className={styles.wt}>{t("Einsätze nach Stufe", "Calls by severity", "Appels par gravité", "Avisos por gravedad")}</div>
            <div className={styles.sevChart}>{x.sev.map(v => <div key={v.l} className={styles.sevCol}><span>{`${v.p}%`}</span><div className={styles.sevTrack}><i style={{ height: `${Math.max(4, v.p)}%`, backgroundColor: v.c }} /></div><em>{v.l}</em></div>)}</div></div>; },
    alerts: ({ d, svc, t }) => { const x = d[svc]; if (!x?.alerts) return <Empty t={t} />;
        return <div className={styles.pad}><div className={`${styles.wt} ${styles.wtList}`}>{t("Hinweise", "Alerts", "Alertes", "Alertas")}</div>
            {x.alerts.length === 0 ? <div className={styles.wEmpty}>{t("Alles ruhig", "All clear", "Tout est calme", "Todo en calma")}</div>
                : x.alerts.map((a, i) => <div key={i} className={styles.aRow}><i style={{ backgroundColor: a.hi ? "#e8473e" : "#f08a24" }} /><div><b>{a.title}</b><small>{a.text}</small></div></div>)}</div>; },
    clock: ({ it, w, h, P }) => <div className={styles.clkw}><Clock o={it.clk ?? {}} P={P} w={w} h={h} /></div>,
};
/** Multi widget: the next slide rises from below while the old one leaves upward; the rest wait below. */
const Stack = ({ c, start = 0 }: { c: Ctx; start?: number }) => {
    const parts = (c.it.parts ?? STK0).filter(p => RENDER[p]).slice(0, STK_MAX), [cur, setCur] = useState(Math.min(start, parts.length - 1)), [prev, setPrev] = useState(-1);
    useEffect(() => { if (parts.length < 2) return; const i = setInterval(() => setCur(k => { setPrev(k); return (k + 1) % parts.length; }), 3500); return () => clearInterval(i); }, [parts.length]);
    return <div className={styles.stk}>{parts.map((p, i) => {
        const on = i === cur, off = i === prev;
        return <div key={p} className={`${styles.slide} ${on || off ? styles.slideAnim : ""}`} style={{ transform: `translateY(${on ? 0 : off ? -100 : 100}%)`, opacity: off ? 0.5 : 1 }}>{RENDER[p]({ ...c, it: { ...c.it, t: p } })}</div>;
    })}{parts.length > 1 && <div className={styles.dots}>{parts.map((_, i) => <i key={i} className={i === cur ? styles.dotOn : ""} />)}</div>}</div>;
};
/** The card of a widget (grid, Add panel previews). */
const Card = ({ c, start }: { c: Ctx; start?: number }) => {
    const t = c.it.t, pv = c.it.id === "pv";
    return <section className={`${styles.card} ${t === "map" ? styles.cardMap : ""}`}>
        {t === "stack" ? <Stack key={pv ? `${start}${(c.it.parts ?? []).join()}` : undefined} c={c} start={start} />
            : t === "map" ? (pv || !c.map ? <div className={styles.mapPh}><Ic id="Pin" size={56} /></div> : <>{c.map}{TYPES === APP_TYPES && <span className={styles.mapTitle}>{c.t("Live-Karte", "Live map", "Carte en direct", "Mapa en vivo")}</span>}</>) : RENDER[t](c)}</section>;
};
/** A widget drawn at its real size and scaled into a bw x bh box (at most mk). */
const Preview = ({ base, t, z, bw, bh, mk = 1, s, clk, parts, start }: { base: Omit<Ctx, "svc" | "w" | "h" | "it">; t: string; z: Z; bw: number; bh: number; mk?: number; s?: Svc; clk?: Clk; parts?: string[]; start?: number }) => {
    const r = rectOf({ x: 0, y: 0, w: z[0], h: z[1] }), k = Math.min(mk, bw / r.width, bh / r.height);
    return <div className={styles.wpv} style={{ width: `${r.width * k}rem`, height: `${r.height * k}rem` }}>
        <div style={{ width: `${r.width}rem`, height: `${r.height}rem`, transform: `scale(${k})` }}>
            <Card c={{ ...base, svc: s ?? "amb", w: r.width, h: r.height, it: { id: "pv", t, x: 0, y: 0, w: z[0], h: z[1], s, clk, parts } }} start={start} /></div></div>;
};

// ---- the home grid ----
interface Live { id: string; left: number; top: number; width: number; height: number; next: R; plan: Map<string, R> | null; dir: string; }
/** Add panel state: null = widget list, else the detail page of type t (id = the placed widget its pen opened). */
interface Tray { t: string; zi: number; s: Svc; clk: Clk; parts: string[]; cur: number; fresh: number; id?: string; }
const TRAY_ID = "emsHomeTray"; // the Add panel lives inside the rail's edit pill (HomeRail) and is filled from here

export interface HomeProps {
    d: Record<Svc, SvcData | null>; map: ReactNode; polOff: boolean; dark: boolean; go: Go;
    app?: Svc; height?: number; // app dashboard: its service (own saved layout, new widgets default to it) and grid height in rem
    edit: boolean; setEdit: (b: boolean) => void; resetSeq: number; addOpen: boolean; setAddOpen: (b: boolean) => void; // rail buttons drive these
}
export const HomeGrid = ({ d, map, polOff, dark, go, edit, setEdit, resetSeq, addOpen, setAddOpen, app, height = 732 }: HomeProps) => {
    GH = height; GW = app ? 1380 : 1240; COLS = app ? 15 : 4; ROWS = app ? 8 : 3; GAP = app ? 12 : 14; TYPES = app ? APP_TYPES : HOME_TYPES;
    const KEY = app ? `${LAYOUT_KEY}.${app}` : LAYOUT_KEY;
    const wardsOn = useWardsOn(), offered = (k: string) => (wardsOn && (!app || app === "amb")) || !WARD_T.includes(k);
    const lang = useLang(), t: Tx = (de, en, fr, es) => tr(lang, de, en, fr, es), tt = (x: T4) => t(...x), P = PAL[dark ? "d" : "l"];
    const [items, setItems] = useState<It[]>(() => { const l = load<It[]>(KEY); return valid(l) ? l : DEFAULT(app, wardsOn); });
    const [live, setLive] = useState<Live | null>(null), [press, setPress] = useState<string | null>(null), [tray, setTray] = useState<Tray | null>(null);
    const [slot, setSlot] = useState<HTMLElement | null>(null);
    const probe = useRef<HTMLDivElement>(null), held = useRef(false), itemsRef = useRef(items);
    itemsRef.current = items;
    const commit = (l: It[]) => { setItems(l); save(KEY, l); };
    const svcs: Svc[] = polOff ? ["amb", "fire"] : ["amb", "fire", "pol"];
    const cur = tray?.id ? items.find(i => i.id === tray.id) : undefined;
    useEffect(() => { const f = requestAnimationFrame(() => setSlot(document.getElementById(TRAY_ID))); return () => cancelAnimationFrame(f); }, [edit, addOpen]); // the pill (and its tray) only exists around edit mode
    useEffect(() => { if (resetSeq > 0) commit(DEFAULT(app, wardsOn)); }, [resetSeq]); // eslint-disable-line react-hooks/exhaustive-deps
    useEffect(() => { if (!addOpen) setTray(null); }, [addOpen]);
    useEffect(() => { if (!edit) setAddOpen(false); }, [edit]); // eslint-disable-line react-hooks/exhaustive-deps
    useEffect(() => { if (tray?.id && !cur) setAddOpen(false); }, [tray, cur]); // eslint-disable-line react-hooks/exhaustive-deps

    const remPx = () => (probe.current?.offsetWidth || 100) / 100;
    const apply = (plan: Map<string, R>) => commit(itemsRef.current.map(o => plan.has(o.id) ? { ...o, ...plan.get(o.id)! } : o));
    const upd = (id: string, patch: Partial<It>) => commit(itemsRef.current.map(o => o.id === id ? { ...o, ...patch } : o));
    const openDet = (ty: string, it?: It) => {
        const ls = trayList(ty, it), okNew = (z: Z) => !!spotFor(items, z[0], z[1]);
        let zi = it ? ls.findIndex(z => same(z, it.w, it.h)) : ls.findIndex(z => same(z, TYPES[ty].d[0], TYPES[ty].d[1]) && okNew(z));
        if (zi < 0) zi = ls.findIndex(okNew);
        setTray({ t: ty, zi: Math.max(0, zi), s: it?.s && svcs.includes(it.s) ? it.s : app ?? "amb", clk: it?.clk ?? (it ? {} : { date: 1 }), parts: it?.parts ?? STK0, cur: 0, fresh: -1, id: it?.id });
    };
    const editItem = (it: It) => { openDet(it.t, it); setAddOpen(true); };

    /** move ("move") or resize (a combination of n/e/s/w): the ghost shows where it will land, neighbours slide aside live. */
    const gesture = (sx: number, sy: number, it: It, dir: string, tap = false) => {
        const L = itemsRef.current, c = cellOf(), r0 = rectOf(it), rem = remPx();
        let next: R = { x: it.x, y: it.y, w: it.w, h: it.h }, plan: Map<string, R> | null = null, moved = false;
        const mv = (ev: MouseEvent) => {
            const dx = (ev.clientX - sx) / rem, dy = (ev.clientY - sy) / rem;
            if (Math.hypot(dx, dy) > 6) moved = true;
            let box = { left: r0.left, top: r0.top, width: r0.width, height: r0.height };
            if (dir === "move") {
                box = { ...box, left: r0.left + dx, top: r0.top + dy };
                next = { ...next, x: Math.round(box.left / (c.w + GAP)), y: Math.round(box.top / (c.h + GAP)) };
                const e = { l: box.left < -EDGE, t: box.top < -EDGE, r: box.left + r0.width > GW + EDGE, b: box.top + r0.height > GH + EDGE };
                if (e.l || e.t || e.r || e.b) { const st = stretch(L, it, e, next.x, next.y); if (st) next = st; } // pushed against a side: grow there
            } else {
                let l = r0.left, tp = r0.top, rt = r0.left + r0.width, bt = r0.top + r0.height;
                if (dir.includes("w")) l = Math.min(Math.max(0, l + dx), rt - c.w);
                if (dir.includes("e")) rt = Math.max(Math.min(GW, rt + dx), l + c.w);
                if (dir.includes("n")) tp = Math.min(Math.max(0, tp + dy), bt - c.h);
                if (dir.includes("s")) bt = Math.max(Math.min(GH, bt + dy), tp + c.h);
                box = { left: l, top: tp, width: rt - l, height: bt - tp };
                const want = [(rt - l + GAP) / (c.w + GAP), (bt - tp + GAP) / (c.h + GAP)], right = it.x + it.w, bottom = it.y + it.h;
                let best: R | null = null, bd = 1e9;
                for (const [w, h] of sizesOf(it.t)) {
                    const q = { x: dir.includes("w") ? right - w : it.x, y: dir.includes("n") ? bottom - h : it.y, w, h }, dd = Math.hypot(w - want[0], h - want[1]);
                    if (q.x >= 0 && q.y >= 0 && dd < bd && place(L, it, q)) { best = q; bd = dd; }
                }
                if (best) next = best;
            }
            plan = place(L, it, next);
            setLive({ id: it.id, ...box, next, plan, dir });
        };
        const up = () => {
            document.removeEventListener("mousemove", mv); document.removeEventListener("mouseup", up);
            const p = place(L, it, next); if (p) apply(p);
            setLive(null);
            if (tap && !moved) editItem(it); // a tap on the clock while editing opens its editor
        };
        document.addEventListener("mousemove", mv); document.addEventListener("mouseup", up);
        mv({ clientX: sx, clientY: sy } as MouseEvent);
    };
    const down = (e: RMouse, it: It) => { // normal mode: press and hold opens edit mode and carries on dragging
        if (e.button !== 0) return;
        if (edit) { e.preventDefault(); return gesture(e.clientX, e.clientY, it, "move", it.t === "clock"); }
        const sx = e.clientX, sy = e.clientY;
        setPress(it.id);
        const stop = () => { clearTimeout(tm); setPress(null); document.removeEventListener("mousemove", mv); document.removeEventListener("mouseup", stop); };
        const mv = (ev: MouseEvent) => { if (Math.hypot(ev.clientX - sx, ev.clientY - sy) > 10) stop(); };
        const tm = window.setTimeout(() => { stop(); held.current = true; setEdit(true); gesture(sx, sy, it, "move"); }, LONG);
        document.addEventListener("mousemove", mv); document.addEventListener("mouseup", stop);
    };
    const remove = (it: It) => commit(items.filter(o => o !== it));
    const swallow = (e: RMouse) => e.stopPropagation();
    const grabbed = (e: RMouse) => { if (held.current) { held.current = false; e.stopPropagation(); e.preventDefault(); } };
    const base = { d, t, map, P, go };

    // ---- Add panel / widget editor (portalled into the rail's edit pill) ----
    let panel: ReactNode = null;
    if (edit && addOpen) {
        if (!tray) {
            const missing = Object.keys(TYPES).filter(k => offered(k) && !items.some(i => i.t === k));
            panel = <Scrollable key="cat" className={styles.tCat} vertical>{missing.length
                ? <div className={styles.tGrid}>{missing.map(k => <div key={k} className={styles.wp} onClick={() => openDet(k)}><Preview base={base} t={k} z={TYPES[k].d} bw={150} bh={96} parts={k === "stack" ? STK0 : undefined} /><b>{tt(TYPES[k].n)}</b></div>)}</div>
                : <div className={styles.tNone}>{t("Alle Widgets sind platziert", "All widgets are placed", "Tous les widgets sont placés", "Todos los widgets están colocados")}</div>}</Scrollable>;
        } else {
            const T0 = TYPES[tray.t], ls = trayList(tray.t, cur), zi = cur ? Math.max(0, ls.findIndex(z => same(z, cur.w, cur.h))) : tray.zi, z = ls[zi];
            const ok = (q: Z) => cur ? same(q, cur.w, cur.h) || !!place(items, cur, { x: cur.x, y: cur.y, w: q[0], h: q[1] }) : !!spotFor(items, q[0], q[1]);
            const can = ok(z), p = tray.parts;
            const size = (j: number) => { if (cur) { const q = ls[j], pl = place(items, cur, { x: cur.x, y: cur.y, w: q[0], h: q[1] }); if (pl) apply(pl); } else setTray({ ...tray, zi: j }); };
            const pickSvc = (k: Svc) => { if (cur) upd(cur.id, { s: k }); setTray({ ...tray, s: k }); };
            const setClk = (k: "h12" | "sec" | "date" | "f") => { const o = { ...tray.clk, [k]: k === "f" ? ((tray.clk.f ?? 0) + 1) % FACES.length : tray.clk[k] ? 0 : 1 }; if (cur) upd(cur.id, { clk: o }); setTray({ ...tray, clk: o }); };
            const setParts = (np: string[], c: number, fresh = -1) => { if (cur) upd(cur.id, { parts: np }); setTray({ ...tray, parts: np, cur: c, fresh }); };
            const addNew = () => { const r = spotFor(items, z[0], z[1]); if (!r) return; commit([...items, mk(tray.t, r, T0.svc ? { s: tray.s, ...(tray.t === "stack" ? { parts: p } : {}) } : tray.t === "clock" ? { clk: tray.clk } : {})]); setAddOpen(false); };
            const free = Object.keys(TYPES).filter(k => k !== "map" && k !== "stack" && offered(k) && !p.includes(k)), n = p.length + 1;
            const icb = (e: RMouse, f: () => void) => { e.stopPropagation(); f(); };
            panel = <div key={`d${tray.t}`} className={`${styles.tPane} ${styles.tPaneFull}`}><div className={styles.tDet}>
                <div className={styles.tHead}>
                    <button className={styles.tBack} title={t("Zurück", "Back", "Retour", "Atrás")} onClick={() => (cur ? setAddOpen(false) : setTray(null))}><Ic id="Back" /></button>
                    <div><h3>{tt(T0.n)}</h3><p>{tt(T0.desc)}</p></div>
                    <button className={styles.tGo} disabled={!can} onClick={() => (cur ? setAddOpen(false) : addNew())}><Ic id={cur ? "Back" : "Plus"} size={20} />
                        {cur ? t("Fertig", "Done", "Terminé", "Hecho") : can ? t("Widget hinzufügen", "Add widget", "Ajouter le widget", "Añadir widget") : t("Kein Platz", "No room", "Pas de place", "Sin espacio")}</button>
                </div>
                {T0.svc && <div className={styles.tSvc}>{(["amb", "pol", "fire"] as Svc[]).map(k => { const off = !svcs.includes(k), on = tray.s === k;
                    return <button key={k} className={styles.tSz} disabled={off} title={off ? t("Vorerst deaktiviert", "Disabled for now", "Désactivé pour l'instant", "Desactivado por ahora") : undefined}
                        style={on ? { backgroundColor: SV_C[k], color: "#fff" } : undefined} onClick={() => pickSvc(k)}><Ic id={SV_IC[k]} size={16} />{tt(SV_N[k])}</button>; })}</div>}
                {tray.t === "clock" && <div className={styles.tSvc}>{([["h12", t("12 Std.", "12-hour", "12 h", "12 h")], ["sec", t("Sekunden", "Seconds", "Secondes", "Segundos")], ["date", t("Tag", "Day", "Jour", "Día")], ["f", `${t("Stil", "Style", "Style", "Estilo")} ${(tray.clk.f ?? 0) + 1}/${FACES.length}`]] as ["h12" | "sec" | "date" | "f", string][])
                    .map(([k, l]) => <button key={k} className={`${styles.tSz} ${k !== "f" && tray.clk[k] ? styles.tSzOn : ""}`} onClick={() => setClk(k)}>{l}</button>)}</div>}
                {tray.t === "stack" ? <>
                    <div className={styles.tEd}><div className={`${styles.tStage} ${styles.tEdStage}`}><Preview base={base} t="stack" z={z} bw={300} bh={150} mk={1.4} s={tray.s} parts={p} start={Math.min(tray.cur, p.length - 1)} /></div>
                        <div className={styles.tSlots}>{[0, 1, 2].map(i => { const k = p[i];
                            return k ? <div key={i} className={`${styles.tSlot} ${i === tray.cur ? styles.tSlotCur : ""} ${i === tray.fresh ? styles.fresh : ""}`} onClick={() => setParts(p, i)}>
                                <span className={styles.n}>{String(i + 1)}</span><b>{tt(TYPES[k].n)}</b>
                                <button className={styles.tIc} disabled={!i} title={t("Nach oben", "Move up", "Monter", "Subir")} onClick={e => icb(e, () => { const q = [...p]; [q[i - 1], q[i]] = [q[i], q[i - 1]]; setParts(q, i - 1); })}><Ic id="Up" size={18} /></button>
                                <button className={`${styles.tIc} ${styles.dn}`} disabled={i >= p.length - 1} title={t("Nach unten", "Move down", "Descendre", "Bajar")} onClick={e => icb(e, () => { const q = [...p]; [q[i + 1], q[i]] = [q[i], q[i + 1]]; setParts(q, i + 1); })}><Ic id="Up" size={18} /></button>
                                <button className={styles.tIc} disabled={p.length < 2} title={t("Entfernen", "Remove", "Retirer", "Quitar")} onClick={e => icb(e, () => setParts(p.filter((_, j) => j !== i), Math.min(tray.cur, p.length - 2)))}><Ic id="Close" size={18} /></button></div>
                                : <div key={i} className={`${styles.tSlot} ${styles.vac}`}><span className={styles.n}>{String(i + 1)}</span><b>{t("Leerer Platz", "Empty slot", "Emplacement vide", "Espacio vacío")}</b></div>; })}</div></div>
                    <div className={styles.tAddRow}><span>{p.length < STK_MAX ? t(`Zu Platz ${n} hinzufügen`, `Add to slot ${n}`, `Ajouter à l'emplacement ${n}`, `Añadir al espacio ${n}`)
                        : t("Alle Plätze sind belegt. Entferne einen, um einen weiteren hinzuzufügen.", "All slots are used. Remove one to add another.", "Tous les emplacements sont utilisés. Retirez-en un pour en ajouter un autre.", "Todos los espacios están ocupados. Quita uno para añadir otro.")}</span>
                        {p.length < STK_MAX && <div className={styles.tPick}>{free.map(k => <button key={k} className={styles.tSz} onClick={() => setParts([...p, k], p.length, p.length)}><Ic id="Plus" size={14} />{tt(TYPES[k].n)}</button>)}</div>}</div>
                </> : <div className={styles.tStage}><Preview base={base} t={tray.t} z={z} bw={440} bh={150} mk={1.4} s={T0.svc ? tray.s : undefined} clk={tray.clk} /></div>}
                <div className={styles.tSizes}>{ls.map((q, j) => <button key={j} className={`${styles.tSz} ${j === zi ? styles.tSzOn : ""}`} disabled={!ok(q)} title={ok(q) ? undefined : t("Kein Platz für diese Größe", "No free space for this size", "Pas de place pour cette taille", "Sin espacio para este tamaño")} onClick={() => size(j)}>{`${q[0]}×${q[1]}`}</button>)}</div>
            </div></div>;
        }
    }

    return (
        <div className={`${styles.grid} ${dark ? styles.pd : styles.pl} ${edit ? styles.edit : ""}`} style={{ width: `${GW}rem`, height: `${GH}rem`, ...(app ? { "--acc": APP_ACC[app], "--on-acc": app === "amb" ? "#3b2f00" : "#ffffff" } as CSSProperties : {}) }} onClickCapture={grabbed}>
            <div ref={probe} style={{ width: "100rem", height: 0 }} />
            {edit && Array.from({ length: ROWS * COLS }, (_, i) => { const r = rectOf({ x: i % COLS, y: Math.floor(i / COLS), w: 1, h: 1 }); return <Dashed key={i} x={r.left} y={r.top} w={r.width} h={r.height} rr={app ? 22 : 28} />; })}
            {items.map((it, idx) => {
                const mine = live?.id === it.id, dragging = mine && live!.dir === "move", box = mine ? live! : rectOf(live?.plan?.get(it.id) ?? it);
                const acc = app ? APP_ACC[app] : "#ffd54a", svc = it.s && svcs.includes(it.s) ? it.s : "amb", w = box.width, h = box.height;
                return (
                    <div key={it.id} className={`${styles.w} ${dragging ? styles.drag : ""} ${mine && !dragging ? styles.rs : ""} ${edit ? styles.wEdit : ""} ${press === it.id ? styles.pressing : ""}`}
                        data-tour={idx === 0 ? (edit ? "wg-head" : "dash-edit") : undefined}
                        style={{ left: `${box.left}rem`, top: `${box.top}rem`, width: `${w}rem`, height: `${h}rem` }} onMouseDown={e => down(e, it)}>
                        <Card c={{ ...base, svc, w, h, it }} />
                        {mine && !dragging && <div className={styles.size}>{`${live!.next.w}×${live!.next.h}`}</div>}
                        {edit && <>
                            <i className={styles.wOut} style={{ borderColor: acc }} />{app && <Dashed x={-6} y={-6} w={w + 12} h={h + 12} rr={34} />}
                            {app && VARIANTS[it.t] && <button className={styles.wvar} onMouseDown={swallow} onClick={() => commit(items.map(o => (o === it ? { ...o, v: ((o.v ?? 0) + 1) % VARIANTS[it.t].length } : o)))}>{`◐ ${t(...VARIANTS[it.t][it.v ?? 0])}`}</button>}
                            {!app && <button className={styles.wpen} data-tour={idx === (items[0]?.t === "map" ? 1 : 0) ? "wg-style" : undefined} title={t("Widget bearbeiten", "Edit widget", "Modifier le widget", "Editar widget")} onMouseDown={swallow} onClick={() => editItem(it)}><Ic id="Pen" size={20} /></button>}
                            <button className={`${styles.wx} ${app ? styles.wxApp : ""}`} title={t("Entfernen", "Remove", "Retirer", "Quitar")} onMouseDown={swallow} onClick={() => remove(it)}><Ic id="Close" size={22} /></button>
                            {["n", "e", "s", "w"].map(k => <i key={k} className={`${styles.wh} ${styles["h_" + k]}`} data-tour={k === "e" && idx === 0 ? "wg-resize" : undefined} onMouseDown={e => { e.stopPropagation(); e.preventDefault(); gesture(e.clientX, e.clientY, it, k); }} />)}
                        </>}
                    </div>
                );
            })}
            {live && <div className={`${styles.ghost} ${live.plan ? "" : styles.bad}`} style={(() => { const r = rectOf(live.next); return { left: `${r.left}rem`, top: `${r.top}rem`, width: `${r.width}rem`, height: `${r.height}rem`, borderColor: live.plan ? (app ? APP_ACC[app] : "#ffd54a") : "#ff5449" }; })()} />}
            {items.length === 0 && <div className={styles.empty}><span>{t("Keine Widgets", "No widgets", "Aucun widget", "Sin widgets")}</span>
                <button className={styles.emptyPill} onClick={() => { setEdit(true); setAddOpen(true); }}>{`＋ ${t("Widget hinzufügen", "Add widget", "Ajouter le widget", "Añadir widget")}`}</button></div>}
            {slot && panel && createPortal(<div data-tour="creator">{panel}</div>, slot)}
        </div>
    );
};

// ---- rail ----
export interface RailApp { id: string; icon: string; label: string; color: string; badge?: number; off?: boolean; active?: boolean; }
/** app dashboards: the edit pill sits at the bottom centre in place of the dock (prototype); Add opens the widget panel above it */
export const EditBar = ({ addOpen, onAdd, onReset, onDone, app }: { addOpen: boolean; onAdd: () => void; onReset: () => void; onDone: () => void; app: Svc }) => {
    const lang = useLang(), t: Tx = (de, en, fr, es) => tr(lang, de, en, fr, es);
    return <div className={`${styles.eBar} ${styles.pl}`} style={{ "--acc": APP_ACC[app], "--on-acc": app === "amb" ? "#3b2f00" : "#ffffff" } as CSSProperties}>
        <div className={`${styles.eBarPanel} ${addOpen ? styles.eBarPanelOn : ""}`}><div id={TRAY_ID} className={styles.eBarTray} /></div>
        <div className={styles.eBarRow}>
            <span>{t("Widgets bearbeiten", "Edit widgets", "Modifier les widgets", "Editar widgets")}</span>
            <button className={`${styles.pill} ${addOpen ? styles.pillOn : ""}`} onClick={onAdd}>{`＋ ${t("Hinzufügen", "Add", "Ajouter", "Añadir")}`}</button>
            <button className={styles.pill} onClick={onReset}>{t("Zurücksetzen", "Reset", "Réinitialiser", "Restablecer")}</button>
            <button className={`${styles.pill} ${styles.primary}`} onClick={onDone}>{t("Fertig", "Done", "Terminé", "Hecho")}</button>
        </div></div>;
};
export const HomeRail = ({ apps, onApp, edit, setEdit, onReset, addOpen, onAdd, dark, right, app }: {
    app?: Svc; // editing an app dashboard: its colour on the edit pill
    apps: RailApp[]; onApp: (id: string) => void; edit: boolean; setEdit: (b: boolean) => void; onReset: () => void; addOpen: boolean; onAdd: () => void; dark: boolean; right: boolean;
}) => {
    const lang = useLang(), t: Tx = (de, en, fr, es) => tr(lang, de, en, fr, es), P = PAL[dark ? "d" : "l"];
    const [clk, setClk] = useState<Clk>(() => load<Clk>(CLOCK_KEY) ?? { date: 1, st: 1 }), [pop, setPop] = useState(false), [hov, setHov] = useState("");
    const popRef = useRef<HTMLDivElement>(null);
    const set = (n: Clk) => { setClk(n); save(CLOCK_KEY, n); };
    const f = clk.f ?? 0;
    const [pill, setPill] = useState(edit), [pillOn, setPillOn] = useState(edit);
    useEffect(() => { if (!edit) setPop(false);
        if (edit) { setPill(true); const f = requestAnimationFrame(() => requestAnimationFrame(() => setPillOn(true))); return () => cancelAnimationFrame(f); }
        setPillOn(false); const tm = setTimeout(() => setPill(false), 500); return () => clearTimeout(tm); }, [edit]);
    useEffect(() => { // a click anywhere else closes the clock popup
        if (!pop) return;
        const off = (e: MouseEvent) => { if (!popRef.current?.contains(e.target as Node)) setPop(false); };
        document.addEventListener("mousedown", off); return () => document.removeEventListener("mousedown", off);
    }, [pop]);
    const st = clk.st ?? 1;
    /** the prototype's scroll-snap wheel: one item per 112rem, mouse wheel or dots pick */
    const picker = (k: "f" | "st", title: string, items: ReactNode[], names: string[]) => { const i = k === "f" ? f : st;
        return <><b>{title}</b><div className={styles.cfw} onWheel={(e: RWheel) => set({ ...clk, [k]: Math.max(0, Math.min(items.length - 1, i + (e.deltaY > 0 ? 1 : -1))) })}>
            <div className={styles.cfaces}><div className={styles.cfStrip} style={{ transform: `translateY(${-i * 112}rem)` }}>
                {items.map((x, j) => <div key={j} className={styles.cface}>{x}<small>{names[j]}</small></div>)}</div></div>
            <div className={styles.cdots}>{items.map((_, j) => <i key={j} className={j === i ? styles.on : ""} onClick={() => set({ ...clk, [k]: j })} />)}</div></div></>; };
    const stNames = [t("Aus", "Off", "Désactivé", "Desactivado"), ...STATS.map(x => t(...x[0]))];
    return (
        <nav className={`${styles.rail} ${dark ? styles.pd : styles.pl} ${right ? styles.railR : ""}`} data-tour="rail" style={app ? { "--acc": APP_ACC[app], "--on-acc": app === "amb" ? "#3b2f00" : "#ffffff" } as CSSProperties : undefined}>
            <div ref={popRef}>
                <div className={`${styles.rclk} ${edit ? styles.rclkEdit : ""}`} onClick={() => edit && setPop(!pop)} title={edit ? t("Uhr-Stil wechseln", "Change clock style", "Changer le style", "Cambiar estilo") : undefined}><Clock o={clk} P={P} /><Stat i={st} /></div>
                {pop && <div className={styles.cpop}>
                    {picker("f", t("Zifferblatt", "Clock face", "Cadran", "Esfera"), FACES.map((n, i) => <Clock key={n} o={{ ...clk, f: i }} P={P} />), FACES)}
                    <button className={clk.h12 ? styles.on : ""} onClick={() => set({ ...clk, h12: clk.h12 ? 0 : 1 })}>{t("12 Std.", "12-hour", "12 h", "12 h")}</button>
                    <button className={clk.sec ? styles.on : ""} onClick={() => set({ ...clk, sec: clk.sec ? 0 : 1 })}>{t("Sekunden", "Seconds", "Secondes", "Segundos")}</button>
                    <button className={clk.date ? styles.on : ""} onClick={() => set({ ...clk, date: clk.date ? 0 : 1 })}>{t("Tag", "Day", "Jour", "Día")}</button>
                    {picker("st", t("Wert darunter", "Stat below", "Valeur dessous", "Dato debajo"), stNames.map((n, i) => (i ? <Stat key={n} i={i} /> : <div key={n} className={styles.cd}>{t("Ausgeblendet", "Hidden", "Masqué", "Oculto")}</div>)), stNames)}
                </div>}
            </div>
            <div className={`${styles.apps} ${edit ? styles.appsOut : ""}`}>
                {apps.map(a => (
                    <button key={a.id} className={`${styles.app} ${a.off ? styles.soon : ""} ${a.active ? styles.appOn : ""}`} data-tour={a.id === "amb" ? "app" : a.id === "settings" ? "cog" : undefined} title={a.label} onClick={() => onApp(a.id)}
                        onMouseEnter={() => setHov(a.id)} onMouseLeave={() => setHov("")}>
                        <span className={styles.ic} style={{ backgroundColor: mix(a.color, P.card, hov === a.id && !a.off ? 0.62 : 0.5), color: mix(a.color, P.ink, 0.55) }}><Ic id={a.icon} size={28} />
                            {!!a.badge && a.badge > 0 && <span className={styles.badge}>{String(a.badge)}</span>}</span>{a.label}
                    </button>
                ))}
            </div>
            {pill && <div className={`${styles.ePill} ${pillOn ? styles.ePillOn : ""} ${edit && addOpen ? styles.ePillBig : ""}`}>
                <div className={styles.eBtns}>
                    <span>{t("Widgets bearbeiten", "Edit widgets", "Modifier les widgets", "Editar widgets")}</span>
                    <button className={`${styles.pill} ${addOpen ? styles.pillOn : ""}`} onClick={onAdd} data-tour="dash-add">{`＋ ${t("Hinzufügen", "Add", "Ajouter", "Añadir")}`}</button>
                    <button className={styles.pill} onClick={onReset}>{t("Zurücksetzen", "Reset", "Réinitialiser", "Restablecer")}</button>
                    <button className={`${styles.pill} ${styles.primary}`} data-tour="dash-done" onClick={() => setEdit(false)}>{t("Fertig", "Done", "Terminé", "Hecho")}</button>
                </div>
                <div id={TRAY_ID} className={styles.tPanel} />
            </div>}
        </nav>
    );
};
