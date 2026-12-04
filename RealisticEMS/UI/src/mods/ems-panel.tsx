import { MouseEvent, ReactNode, useEffect, useMemo, useRef, useState } from "react";
import { bindValue, trigger, useValue } from "cs2/api";
import { FloatingButton, Panel, Scrollable } from "cs2/ui";
import { useLocalization } from "cs2/l10n";
import styles from "./ems-panel.module.scss";
import { Map3D, buildings$, ground$, GROUND_N, GROUND_CELL, GROUND_MIN, ROAD_INTS } from "./map3d";
import { Map3DPro } from "./map3d-pro";
import { outlines } from "./ground-outline";
import { Lang, tr, useLang as useModLang } from "./i18n";

// Language: RealisticEMS.Lang (i18n.ts). French/Spanish by the English text, or given inline for texts with values.
// ponytail: module-level language set by the two root components each render; children render after them.
let LANG: Lang = "en";
const useLang = () => { LANG = useModLang(); };
const t = (de: string, en: string, fr?: string, es?: string) => tr(LANG, de, en, fr, es);
// Tablet apps: AMB and POL share every page; POL gets the police snapshot (polState, same shape) and its own words.
// ponytail: module-level like LANG, set by EmsPanel each render before its children render.
type App = "amb" | "pol";
let POL = false;
/** Ambulance words, police words. */
const tp = (de: string, en: string, polDe: string, polEn: string) => (POL ? t(polDe, polEn) : t(de, en));

// Snapshot written by DispatchUISystem.cs (C#). The UI only renders it.
interface Overview { total: number; free: number; onCall: number; returning: number; bedsUsed: number; bedsTotal: number; hospitals: number; depots: number;
    officers?: number; costDay?: number; injured?: number; shift?: number; rules?: boolean; } // POL only: personnel (PoliceDispatchSystem.Personnel)
interface Vehicle { callsign: string; status: string; station: string; code: string; level: string; reason: string; units: string; destination: string; call: number; callNo: string; address: string; nef: boolean; id: number; ver: number; x: number; z: number;
    phase?: string; clear?: number; changed?: boolean; } // POL only: scene state, minutes until done (-1 none), priority changed on the way
interface Hospital { name: string; used: number; beds: number; accepts: boolean; ambulances: number; x: number; z: number; id: number; ver: number; }
interface Station { name: string; kind: "rtw" | "nef" | "police" | "fire"; total: number; free: number; onCall: number; x: number; z: number; id: number; ver: number; sign: string; }
// history / week: 14 ints per sample (oldest first): onCall, returning, total, bedsUsed, bedsTotal, new calls, new calls per level (E D C B A O),
// arrivals within the Hilfsfrist, arrivals. week = 7 day-samples merged (states averaged, counts summed).
interface Stats { calls: number; sampleMinutes: number; history: number[]; week?: number[]; levels: number[]; response: number[]; reasons: { reason: string; n: number }[]; }
// Police and fire engines (fire: only those on a call); call = patient index as on Vehicle, 0 = none.
interface Police { callsign: string; status: string; station: string; call: number; code?: string; level?: string; reason?: string; callNo: string; address: string; id: number; ver: number; x: number; z: number; }
// POL only: patrol routes (PatrolRouteSystem); geo = 8 ints per road segment (bezier a,b,c,d as x,z), id/ver = the station.
interface PolRoute { name: string; color: string; station: string; enabled: boolean; mode: number; cars: number; running: number; from: number; to: number; interval: number;
    laps: number; missed: number; interrupts: number; coverage: number; crime: number; lengthM: number; warn: string; id: number; ver: number; geo: number[]; }
interface State { overview: Overview; vehicles: Vehicle[]; hospitals: Hospital[]; stations: Station[]; police: Police[]; fire?: Police[]; stats: Stats; routes?: PolRoute[]; }

const open$ = bindValue<boolean>("realisticEMS", "open", false);
const debug$ = bindValue<boolean>("realisticEMS", "debug", false);
const spotEditor$ = bindValue<boolean>("realisticEMS", "spotEditor", false);
const state$ = bindValue<State | null>("realisticEMS", "state", null);
const polState$ = bindValue<State | null>("realisticEMS", "polState", null); // PoliceBoard.cs: patrol cars as vehicles, jail cells as beds
const roads$ = bindValue<number[]>("realisticEMS", "roads", []); // ROAD_INTS per road: bezier a,b,c,d as x,z, width m, highway 0/1
const toggle = () => trigger("realisticEMS", "toggle");

// Levels in urgency order. Colors follow the MPDS convention (Echo darkest red).
const LEVELS = ["E", "D", "C", "B", "A", "O"] as const;
const LEVEL_NAME: Record<string, string> = { E: "Echo", D: "Delta", C: "Charlie", B: "Bravo", A: "Alpha", O: "Omega" };
// POL: priorities P0-P4 (code PD-P<n>-<suffix>, PoliceBoard.cs); the letters stay for colours and stats buckets, E and O are unused.
const POL_PRIO: Record<string, string> = { E: "P0", D: "P1", C: "P2", B: "P3", A: "P4" };
const polHides = (l: string) => POL && !POL_PRIO[l];
const levelName = (l: string) => (POL ? POL_PRIO[l] ?? l : LEVEL_NAME[l]);
const levelShort = (l: string) => (POL ? POL_PRIO[l] ?? "–" : l === "O" ? "Ω" : l || "–");
const levelRank = (l: string) => { const i = LEVELS.indexOf(l as typeof LEVELS[number]); return i < 0 ? 99 : i; };

// Status strings come from DispatchUISystem.Status().
const STATUS_CLASS: Record<string, string> = {
    "frei": styles.sFree, "alarmiert": styles.sEnRoute, "Anfahrt": styles.sEnRoute, "am Einsatzort": styles.sOnScene,
    "Transport": styles.sTransport, "Rückfahrt": styles.sReturning, "ausser Dienst": styles.sOff, "verletzt": styles.sOnScene,
    "Streife": styles.sPatrol, // police only (DispatchUISystem.PoliceStatus)
};
const STATUS_EN: Record<string, string> = {
    "frei": "free", "alarmiert": "alerted", "Anfahrt": "en route", "am Einsatzort": "on scene", "Transport": "transporting",
    "Rückfahrt": "returning", "ausser Dienst": "out of service", "Streife": "patrol", "unterwegs": "on the move", "verletzt": "crew injured",
};
const statusText = (s: string) => t(s, STATUS_EN[s] ?? s);
const isActive = (v: { status: string }) => v.status === "alarmiert" || v.status === "Anfahrt" || v.status === "am Einsatzort" || v.status === "Transport";


export const EmsButton = () => {
    useLang();
    return <FloatingButton src="Media/Game/Icons/Healthcare.svg" tooltipLabel={t("Leitstelle", "Dispatch")} onSelect={toggle} selected={useValue(open$)} />;
};

const pct = (used: number, total: number) => (total > 0 ? Math.round((used / total) * 100) : 0);
const loadClass = (p: number) => (p >= 100 ? styles.loadFull : p >= 80 ? styles.loadHigh : styles.loadOk);

const LoadBar = ({ value }: { value: number }) => (
    <div className={styles.bar}><div className={`${styles.barFill} ${loadClass(value)}`} style={{ width: `${Math.min(100, value)}%` }} /></div>
);

const LevelBadge = ({ level, code }: { level: string; code: string }) => (
    <span className={`${styles.badge} ${styles["lv" + level]}`}>{code}</span>
);

const Status = ({ status }: { status: string }) => (
    <span className={styles.status}><span className={`${styles.dot} ${STATUS_CLASS[status] ?? styles.sOff}`} />{statusText(status)}</span>
);

const Empty = ({ children }: { children: string }) => <div className={styles.empty}>{children}</div>;

// ---- Lage: the current picture plus the last game day (history from DispatchUISystem) ----

const HISTORY = 256; // samples DispatchUISystem keeps: one game day
const CALL_BAR = 8; // samples per bar in the dispatch chart (~45 game minutes)
// ponytail: fixed 15 min target (Hilfsfrist) in game minutes; make it a setting if cities differ a lot.
const HILFSFRIST = 15;
const RESPONSE_BUCKETS = [5, 10, 15, 20, 30, Infinity];

interface Sample { onCall: number; returning: number; total: number; bedsUsed: number; bedsTotal: number; calls: number; levels: number[]; ok: number; arrived: number; }

// Time window of all graphs on the Dashboard and Statistics (toggle in the page header).
const WINDOWS = [12, 24, 168] as const;
type Win = typeof WINDOWS[number];
const WEEK = 168, WEEK_STEP = 7; // DispatchUISystem.WeekStep
/** "12 h", "24 h", "7 d"; half = the middle of the axis. */
const winLabel = (w: number, half = false) => w === WEEK ? `${half ? 3.5 : 7} ${t("d", "d", "j", "d")}` : `${half ? w / 2 : w} h`;

/** Fixed axis (one day, or a week for the 7 d window): leading nulls until it has been recorded. */
const samples = (st: Stats, week = false): (Sample | null)[] => {
    const h = (week ? st.week : st.history) ?? [], out: (Sample | null)[] = [];
    for (let i = 0; i + 13 < h.length; i += 14) out.push({ levels: h.slice(i + 6, i + 12), onCall: h[i], returning: h[i + 1], total: h[i + 2], bedsUsed: h[i + 3], bedsTotal: h[i + 4], calls: h[i + 5], ok: h[i + 12], arrived: h[i + 13] });
    return [...Array(Math.max(0, HISTORY - out.length)).fill(null), ...out];
};

const ago = (min: number) => {
    if (min <= 0) return t("jetzt", "now");
    const span = min < 60 ? `${min} min` : `${Math.floor(min / 60)} h ${String(min % 60).padStart(2, "0")} min`;
    return t(`vor ${span}`, `${span} ago`, `il y a ${span}`, `hace ${span}`);
};


const TREND_N = 12; // points per trend card
/** Down-sample to TREND_N points (mean, or sum for counts); empty buckets stay null. */
const bucket = (xs: (number | null)[], sum = false) => {
    const k = Math.max(1, Math.ceil(xs.length / TREND_N)), out: (number | null)[] = [];
    for (let i = 0; i < xs.length; i += k) {
        const g = xs.slice(i, i + k).filter((x): x is number => x !== null);
        out.push(g.length ? g.reduce((n, x) => n + x, 0) / (sum ? 1 : g.length) : null);
    }
    return out;
};

/** Small trend card: title, current value, line with dots, dotted band = target range, time axis, in/out of range chip. */
const TrendCard = ({ title, value, series, max, range, hours, unit = "", note }: {
    title: string; value: string; series: (number | null)[]; max: number; range?: [number, number]; hours: number; unit?: string; note?: string;
}) => {
    const n = series.length, last = [...series].reverse().find(x => x !== null) ?? null;
    const ok = !range || last === null || (last >= range[0] && last <= range[1]);
    const color = ok ? "#2aa355" : "#d9372b";
    const y = (v: number) => 92 - (Math.min(v, max) / Math.max(1, max)) * 84; // % from top, padded so dots never clip
    const x = (i: number) => 4 + (i / Math.max(1, n - 1)) * 92;
    const pts = series.map((v, i) => v === null ? null : [x(i), y(v)] as const).filter((p): p is readonly [number, number] => p !== null);
    return (
        <section className={styles.block}>
            <div className={styles.blockHead}><h2>{title}</h2>{note && <span className={styles.figure}>{note}</span>}</div>
            <div className={styles.trendValue}>{value}</div>
            <div className={styles.trend}>
                {range && <div className={styles.trendBand} style={{ top: `${y(range[1]) - 6}%`, bottom: `${100 - y(range[0]) - 6}%` }} />}
                {pts.length > 1 && (
                    <svg className={styles.trendSvg} viewBox="0 0 100 100" preserveAspectRatio="none">
                        <polyline points={pts.map(p => p.join(",")).join(" ")} fill="none" style={{ stroke: color }} strokeWidth="3" strokeLinejoin="round" strokeLinecap="round" vectorEffect="non-scaling-stroke" />
                    </svg>
                )}
                {series.map((v, i) => v !== null && <div key={i} className={styles.trendDot} style={{ left: `${x(i)}%`, top: `${y(v)}%`, backgroundColor: color }} title={`${Math.round(v)}${unit}`} />)}
            </div>
            <div className={styles.axis}><span>−{winLabel(hours)}</span><span>−{winLabel(hours, true)}</span><span>{t("jetzt", "now")}</span></div>
            {range && <span className={`${styles.rrChip} ${styles[ok ? "chip_ok" : "chip_bad"]} ${styles.trendChip}`}>{ok ? t("Im Bereich", "In range") : t("Ausserhalb", "Out of range")}</span>}
        </section>
    );
};

/** Horizontal bar with label and count: for "how many of each". */
const CountRow = ({ label, n, max, cls, pip, unit }: { label: string; n: number; max: number; cls: string; pip?: string; unit?: string }) => (
    <div className={styles.countRow}>
        <span className={styles.countLabel}>{pip && <span className={`${styles.pip} ${pip}`} />}<span className={styles.clip}>{label}</span></span>
        <div className={styles.bar}><div className={`${styles.barFill} ${cls}`} style={{ width: `${max > 0 ? (n / max) * 100 : 0}%` }} /></div>
        <span className={styles.countNum}>{n}{unit}</span>
    </div>
);

// ---- Statistik, Google Health style: ring + tonal tiles with a fill, range rows with a typical-range band ----

const TONES = ["Teal", "Green", "Purple", "Amber", "Blue", "Rose"] as const;
type Tone = typeof TONES[number];

/** Tonal pill tile: icon disc, label, value; the darker fill behind shows progress. */
const PillTile = ({ tone, icon, label, value, note, fill }: { tone: Tone; icon: string; label: string; value: string | number; note?: string; fill?: number }) => (
    <div className={`${styles.ptile} ${styles["tone" + tone]}`}>
        {!!fill && fill > 0 && <div className={styles.ptileFill} style={{ width: `${Math.min(100, fill)}%` }} />}
        <span className={styles.ptileIcon}><NavIcon id={icon} /></span>
        <span className={styles.ptileBody}>
            <span className={styles.ptileLabel}>{label}</span>
            <span className={styles.ptileValue}>{value}{note && <span className={styles.ptileNote}>{note}</span>}</span>
        </span>
    </div>
);

const RING_C = 2 * Math.PI * 64;
const Ring = ({ pct: value, title, note }: { pct: number | null; title: string; note: string }) => {
    const p = value ?? 0;
    return (
        <section className={`${styles.card} ${styles.ringCard}`}>
            <div className={styles.cardHead}><h2>{title}</h2></div>
            <div className={styles.ringWrap}>
                <svg viewBox="0 0 160 160" style={{ width: "190rem", height: "190rem" }}>
                    <circle cx="80" cy="80" r="64" fill="none" style={{ stroke: "var(--surface-hi)" }} strokeWidth="16" />
                    {p > 0 && <circle cx="80" cy="80" r="64" fill="none" stroke={availColor(p)} strokeWidth="16" strokeLinecap="round"
                        strokeDasharray={`${(RING_C * Math.min(100, p)) / 100} ${RING_C}`} transform="rotate(-90 80 80)" />}
                </svg>
                <div className={styles.ringCenter}><span className={styles.ringValue}>{value === null ? "–" : `${value}%`}</span></div>
            </div>
            <div className={styles.ringNote}>{note}</div>
        </section>
    );
};

type RangeState = "ok" | "warn" | "bad";
// Wave long enough for any bar width (clipped by .rrWave); slides by one period per loop, same animation as WavyBar.
const WAVE_LONG = "M0 8" + " q6 -8 12 0 q6 8 12 0".repeat(90);
const WAVE_COLOR: Record<RangeState, string> = { ok: "#2aa355", warn: "#e0a30a", bad: "#d9372b" };
/** Sleep-quality style row: value on a bar, dashed band = the target range, dark dot = where we are. */
const RangeRow = ({ label, value, pos, lo, hi, state }: { label: string; value: string; pos: number | null; lo: number; hi: number; state: RangeState }) => (
    <div className={styles.rr}>
        <div className={styles.rrHead}>
            <span className={styles.rrLabel}>{label} · {value}</span>
            <span className={`${styles.rrChip} ${styles["chip_" + state]}`}>{state === "ok" ? t("Im Bereich", "In range") : t("Ausserhalb", "Out of range")}</span>
        </div>
        <div className={styles.rrBar}>
            <div className={styles.rrTrack} style={{ left: pos === null ? 0 : `${Math.min(100, Math.max(0, pos))}%`, marginLeft: pos === null ? 0 : "10rem" }} />
            {[lo, hi].filter(x => x > 0 && x < 100).map(x => <div key={x} className={styles.rrMark} style={{ left: `${x}%` }} />)}
            {pos !== null && <>
                <div className={styles.rrWave} style={{ width: `${Math.min(100, Math.max(0, pos))}%` }}>
                    <svg className={styles.waveSvg} viewBox="0 0 2160 16" style={{ width: "2160rem", height: "16rem" }}>
                        <path d={WAVE_LONG} fill="none" stroke={WAVE_COLOR[state]} strokeWidth="4" strokeLinecap="round" />
                    </svg>
                </div>
                <div className={`${styles.rrThumb} ${styles["fill_" + state]}`} style={{ left: `${Math.min(100, Math.max(0, pos))}%` }} />
            </>}
        </div>
    </div>
);

/** Numbers shared by the Statistics tab and the Dashboard summary card. */
const kpis = (s: State, win: Win) => {
    const hist = win === WEEK ? samples(s.stats, true) : samples(s.stats).slice(-Math.round((HISTORY * win) / 24)), recorded = hist.filter((x): x is Sample => x !== null);
    const resp = [...s.stats.response].sort((a, b) => a - b);
    const levels = [0, 1, 2, 3, 4, 5].map(k => recorded.reduce((n, x) => n + (x.levels[k] ?? 0), 0)); // E D C B A O
    return {
        hist, recorded, resp, levels, mins: s.stats.sampleMinutes * (win === WEEK ? WEEK_STEP : 1),
        fleetMax: Math.max(1, ...recorded.map(x => x.total)),
        peakOnCall: Math.max(0, ...recorded.map(x => x.onCall)),
        callsWin: recorded.reduce((n, x) => n + x.calls, 0),
        inTime: resp.length ? pct(resp.filter(x => x <= HILFSFRIST).length, resp.length) : null,
    };
};

const LageTab = ({ s, win }: { s: State; win: Win }) => {
    const o = s.overview, st = s.stats;
    const calls = s.vehicles.filter(v => v.code && isActive(v)).sort((a, b) => levelRank(a.level) - levelRank(b.level));
    const bedPct = pct(o.bedsUsed, o.bedsTotal);
    const fullHospitals = s.hospitals.filter(h => !h.accepts).length;

    const { hist, recorded, resp, levels, fleetMax, peakOnCall, callsWin, inTime, mins } = kpis(s, win);
    const minutesAgo = (i: number) => (hist.length - 1 - i) * mins;
    const peakBeds = Math.max(0, ...recorded.map(x => pct(x.bedsUsed, x.bedsTotal)));

    const callBars: (number | null)[] = [];
    for (let i = 0; i < hist.length; i += CALL_BAR) {
        const group = hist.slice(i, i + CALL_BAR).filter((x): x is Sample => x !== null);
        callBars.push(group.length ? group.reduce((n, x) => n + x.calls, 0) : null);
    }

    const avgResp = resp.length ? Math.round(resp.reduce((n, x) => n + x, 0) / resp.length) : null;
    const medianResp = resp.length ? resp[Math.floor(resp.length / 2)] : null;
    const buckets = RESPONSE_BUCKETS.map((hi, k) => resp.filter(x => x >= (k ? RESPONSE_BUCKETS[k - 1] : 0) && x < hi).length);
    const bucketLabel = (k: number) => k === RESPONSE_BUCKETS.length - 1 ? `${RESPONSE_BUCKETS[k - 1]}+` : `${k ? RESPONSE_BUCKETS[k - 1] : 0}–${RESPONSE_BUCKETS[k]}`;

    const levelTotal = levels.reduce((n, x) => n + x, 0), levelShare = levels.map(n => pct(n, levelTotal)); // shares of the window's volume, 100% in total
    const reasonMax = Math.max(0, ...st.reasons.map(r => r.n));
    const waiting = recorded.length === 0 ? t("Wird aufgezeichnet …", "Recording …") : "";

    const onTime = resp.filter(x => x <= HILFSFRIST).length;
    const freePct = pct(o.free, o.total), admitting = o.hospitals - fullHospitals;
    // One home per fact: ring = response target, tiles = plain counts, range rows = verdicts, charts = trends.
    return (
        <div className={styles.lage}>
            <div className={styles.statTop}>
                <Ring pct={inTime} title={tp("Hilfsfrist", "Response target", "Interventionszeit", "Response target")}
                    note={resp.length ? t(`${onTime} von ${resp.length} Einsätzen in ≤ ${HILFSFRIST} min`, `${onTime} of ${resp.length} calls in ≤ ${HILFSFRIST} min`, `${onTime} sur ${resp.length} interventions en ≤ ${HILFSFRIST} min`, `${onTime} de ${resp.length} avisos en ≤ ${HILFSFRIST} min`) : t("noch kein Einsatz", "no call yet")} />
                <div className={styles.heroPills}>
                    <PillTile tone="Rose" icon="Dispatch" label={t("Laufende Einsätze", "Active calls")} value={activeCalls(s).length} />
                    <PillTile tone="Teal" icon="Resources" label={t("Alarmierungen", "Dispatches")} value={callsWin} note={winLabel(win)} />
                    <PillTile tone="Purple" icon="Gauge" label={t("Spitzenlast", "Peak load")} value={peakOnCall} note={`/ ${fleetMax}`} fill={(peakOnCall / fleetMax) * 100} />
                </div>
                <section className={`${styles.card} ${styles.rangeCard}`}>
                    <div className={styles.cardHead}><h2>{t("Kennzahlen im Soll", "Key figures")}</h2><span className={styles.figure}>{t("gestrichelt = Zielbereich", "dashed = target range")}</span></div>
                    <RangeRow label={t("Ø Eintreffzeit", "Avg. response")} value={avgResp !== null ? `${avgResp} min` : "–"} pos={avgResp !== null ? (avgResp / 30) * 100 : null}
                        lo={0} hi={(HILFSFRIST / 30) * 100} state={avgResp === null || avgResp < 13 ? "ok" : avgResp <= HILFSFRIST ? "warn" : "bad"} />
                    <RangeRow label={tp("Freie RTW", "Free ambulances", "Freie Streifen", "Free patrol cars")} value={`${o.free} / ${o.total} · ${freePct}%`} pos={o.total ? freePct : null} lo={40} hi={100} state={!o.total || freePct >= 40 ? "ok" : freePct >= 20 ? "warn" : "bad"} />
                    <RangeRow label={tp("Bettenbelegung", "Bed occupancy", "Zellenbelegung", "Cell occupancy")} value={`${bedPct}% · ${o.bedsUsed} / ${o.bedsTotal}`} pos={o.bedsTotal ? bedPct : null} lo={0} hi={80} state={bedPct < 80 ? "ok" : bedPct < 100 ? "warn" : "bad"} />
                    <RangeRow label={tp("Spitäler nehmen auf", "Hospitals admitting", "Wachen mit freien Zellen", "Stations with free cells")} value={`${admitting} / ${o.hospitals}`} pos={o.hospitals ? pct(admitting, o.hospitals) : null}
                        lo={80} hi={100} state={!o.hospitals || fullHospitals === 0 ? "ok" : "warn"} />
                </section>
            </div>

            {POL && o.officers !== undefined && (
                <section className={styles.block}>
                    <div className={styles.blockHead}><h2>{t("Personal und Kosten", "Personnel and costs")}</h2><span className={styles.figure}>{t(`${o.shift}-h-Schichten`, `${o.shift} h shifts`, `Gardes de ${o.shift} h`, `Turnos de ${o.shift} h`)}</span></div>
                    {([[t("Beamte", "Officers"), o.officers], [t("Wagen mit verletzter Besatzung", "Cars with injured crew"), o.injured ?? 0],
                        [t("Personalkosten pro Tag", "Personnel cost per day"), `${(o.costDay ?? 0).toLocaleString()} ¢`],
                        [t("Prioritäten P0–P4", "Priorities P0–P4"), o.rules ? t("aktiv", "on") : t("aus (Vanilla)", "off (vanilla)")]] as [string, string | number][]).map(([l, x]) => (
                        <div key={l} className={styles.lrow}><span>{l}</span><b>{x}</b></div>
                    ))}
                </section>
            )}

            <div className={styles.pair}>
                <TrendCard title={tp("Freie Rettungsmittel", "Free ambulances", "Freie Streifen", "Free patrol cars")} value={`${o.free} / ${o.total}`} hours={win} unit="%" range={[40, 100]} max={100}
                    series={bucket(hist.map(x => x && pct(x.total - x.onCall - x.returning, x.total)))} />

                <TrendCard title={tp("Betten", "Beds", "Zellen", "Cells")} value={`${bedPct}%`} hours={win} unit="%" range={[0, 80]} max={100}
                    series={bucket(hist.map(x => x && pct(x.bedsUsed, x.bedsTotal)))} note={waiting || t(`Höchststand ${peakBeds}%`, `peak ${peakBeds}%`, `pic ${peakBeds} %`, `máximo ${peakBeds} %`)} />
            </div>

            <div className={styles.pair}>
                <TrendCard title={t("Alarmierungen", "Dispatches")} value={String(callsWin)} hours={win} max={Math.max(1, ...bucket(callBars, true).map(n => n ?? 0))}
                    series={bucket(callBars, true)} note={t(`je ${CALL_BAR * mins} min`, `per ${CALL_BAR * mins} min`, `par ${CALL_BAR * mins} min`, `cada ${CALL_BAR * mins} min`)} />

                <section className={styles.block}>
                    <div className={styles.blockHead}>
                        <h2>{t("Eintreffzeit", "Response time")}</h2>
                        <span className={styles.figure}>{resp.length ? t(`letzte ${resp.length} Einsätze · Spielminuten`, `last ${resp.length} calls · game minutes`, `${resp.length} dernières interventions · minutes de jeu`, `últimos ${resp.length} avisos · minutos de juego`) : ""}</span>
                    </div>
                    {resp.length === 0 ? <Empty>{tp("Noch kein RTW am Einsatzort eingetroffen", "No ambulance has reached a scene yet", "Noch keine Streife am Einsatzort eingetroffen", "No patrol car has reached a scene yet")}</Empty> : (
                        <div className={styles.histogram}>
                            {buckets.map((n, k) => (
                                <div key={k} className={styles.histCol} title={`${bucketLabel(k)} min: ${n} ${t("Einsätze", "calls")}`}>
                                    <span className={styles.histNum}>{n || ""}</span>
                                    <div className={styles.histTrack}>
                                        <div className={RESPONSE_BUCKETS[k] <= HILFSFRIST ? styles.loadOk : styles.loadHigh} style={{ height: `${pct(n, Math.max(1, ...buckets))}%` }} />
                                    </div>
                                    <span className={styles.histLabel}>{bucketLabel(k)}</span>
                                </div>
                            ))}
                        </div>
                    )}
                    {resp.length > 0 && (
                        <div className={styles.legend}>
                            <span className={`${styles.status} ${styles.legendItem}`}><span className={`${styles.dot} ${styles.loadOk}`} />{tp("innerhalb Hilfsfrist", "within target", "innerhalb Interventionszeit", "within target")} ({HILFSFRIST} min)</span>
                            <span className={`${styles.status} ${styles.legendItem}`}><span className={`${styles.dot} ${styles.loadHigh}`} />{t("darüber", "over")}</span>
                        </div>
                    )}
                </section>
            </div>

            <div className={styles.pair}>
                <section className={styles.block}>
                    <div className={styles.blockHead}>
                        <h2>{t("Einsatzstufen", "Call levels")}</h2>
                        <span className={styles.figure}>{winLabel(win)}</span>
                    </div>
                    {levelTotal === 0 ? <Empty>{t("Noch keine codierten Einsätze", "No coded calls yet")}</Empty> : LEVELS.map((l, k) => polHides(l) ? null : (
                        <CountRow key={l} label={levelName(l)} n={levelShare[k]} max={100} unit="%" cls={styles["lv" + l]} pip={styles["lv" + l]} />
                    ))}
                </section>
                <section className={styles.block}>
                    <div className={styles.blockHead}>
                        <h2>{t("Häufigste Gründe", "Top reasons")}</h2>
                        <span className={styles.figure}>{t("seit Laden", "since load")}</span>
                    </div>
                    {st.reasons.length === 0 ? <Empty>{t("Noch keine codierten Einsätze", "No coded calls yet")}</Empty> : st.reasons.map(r => (
                        <CountRow key={r.reason} label={r.reason} n={r.n} max={reasonMax} cls={styles.segNeutral} />
                    ))}
                </section>
            </div>

            <section className={styles.block}>
                <div className={styles.blockHead}><h2>{t("Laufende Einsätze", "Active calls")}</h2></div>
                {calls.length === 0 ? <Empty>{t("Keine laufenden Einsätze", "No active calls")}</Empty> : calls.slice(0, 8).map(v => (
                    <div key={v.callsign} className={styles.callRow}>
                        <LevelBadge level={v.level} code={v.code} />
                        <span className={styles.callReason}>{v.reason}</span>
                        <span className={styles.callUnit}>{v.callsign}</span>
                        <Status status={v.status} />
                    </div>
                ))}
                {calls.length > 8 && <div className={styles.note}>+ {calls.length - 8} {t("weitere unter Fahrzeuge", "more under Vehicles")}</div>}
            </section>
        </div>
    );
};

// ---- Debug: raise calls by hand (DispatchUISystem.DebugCall) ----

const DEBUG_KINDS = [
    { kind: "sick", de: "Erkrankung", en: "Illness" },
    { kind: "injured", de: "Verletzung", en: "Injury" },
    { kind: "critical", de: "Kritisch (Delta/Echo)", en: "Critical (Delta/Echo)" },
    { kind: "09E01", de: "09-E-01 Atemstillstand", en: "09-E-01 Not breathing" },
    { kind: "25", de: "Psychiatrie (25, zufällige Stufe)", en: "Psychiatric (25, random level)" },
    { kind: "door", de: "Türöffnung (Tür verschlossen)", en: "Door opening (locked door)" },
] as const;

const DebugTab = () => {
    const spotEditor = useValue(spotEditor$);
    return (
    <section className={styles.block}>
        <div className={styles.blockHead}><h2>{t("Parkplatz-Editor", "Parking spot editor")}</h2></div>
        <div className={styles.note}>{t("Strg+D halten: leuchtender Rahmen folgt der Maus, Strg+R dreht, loslassen speichert den Platz. Strg+Entf vergisst den Platz des ausgewählten Fahrzeugs. Tasten in den Optionen änderbar.",
            "Hold Ctrl+D: a glowing box follows the mouse, Ctrl+R rotates, release saves the spot. Ctrl+Del forgets the selected vehicle's spot. Keys can be changed in Options.")}</div>
        <div className={styles.toolbar}>
            <span className={styles.debugLabel}>{t("Editor", "Editor")}</span>
            <button className={styles.chip} onClick={() => trigger("realisticEMS", "toggleSpotEditor")}>{spotEditor ? t("An", "On") : t("Aus", "Off")}</button>
        </div>
        <div className={styles.blockHead}><h2>{t("Einsatz auslösen", "Raise a call")}</h2></div>
        <div className={styles.note}>{t("Zufällige Bürger in einem Gebäude werden krank oder verletzt.", "Random citizens inside a building get sick or injured.")}</div>
        {DEBUG_KINDS.map(d => (
            <div key={d.kind} className={styles.toolbar}>
                <span className={styles.debugLabel}>{t(d.de, d.en)}</span>
                {[1, 5, 20].map(n => <button key={n} className={styles.chip} onClick={() => trigger("realisticEMS", "debugCall", d.kind, n)}>× {n}</button>)}
            </div>
        ))}
        <div className={styles.blockHead}><h2>{t("Einrichtung", "Setup")}</h2></div>
        <div className={styles.toolbar}>
            <span className={styles.debugLabel}>{t("Einrichtungsassistent öffnen", "Open the setup screen")}</span>
            <button className={styles.chip} onClick={() => trigger("realisticEMS", "openIntro")}>{t("Öffnen", "Open")}</button>
        </div>
        <div className={styles.toolbar}>
            <span className={styles.debugLabel}>{t("Absturz-Meldung testen", "Test the crash notification")}</span>
            <button className={styles.chip} onClick={() => trigger("realisticEMS", "debugCrash")}>{t("Zeigen", "Show")}</button>
        </div>
        <div className={styles.blockHead}><h2>{t("Brand auslösen", "Start a fire")}</h2></div>
        <div className={styles.note}>{t("Zündet ein zufälliges Gebäude des Typs an und springt hin (FireAlarmSystem).", "Ignites a random building of the type and jumps there (FireAlarmSystem).")}</div>
        <div className={styles.toolbar}>
            {DEBUG_FIRES.map(f => <button key={f.kind} className={styles.chip} onClick={() => trigger("realisticEMS", "debugFire", f.kind)}>{t(f.de, f.en)}</button>)}
        </div>
    </section>
    );
};

const DEBUG_FIRES = [
    { kind: "selected", de: "Ausgewähltes Gebäude", en: "Selected building" },
    { kind: "Small", de: "Einfamilienhaus / klein", en: "House / small" },
    { kind: "Medium", de: "Mehrfamilienhaus", en: "Medium residential" },
    { kind: "Large", de: "Hochhaus / Büro", en: "High-rise / office" },
    { kind: "Industrial", de: "Industrie", en: "Industrial" },
    { kind: "Public", de: "Spital / Schule", en: "Hospital / school" },
    { kind: "alarm", de: "Nachalarmieren", en: "Next alarm" },
    { kind: "out", de: "Alle Brände löschen", en: "Put out all fires" },
] as const;

// Map canvas in drawing units; markers are placed in % of it, so the CSS size can differ.
const MAP_W = 1000, MAP_H = 560, MAP_PAD = 16;

/** World x/z -> canvas units. Fits the road network's bounding box, north (+z) up. */
const projection = (roads: number[]) => {
    let minX = Infinity, maxX = -Infinity, minZ = Infinity, maxZ = -Infinity;
    for (let r = 0; r < roads.length; r += ROAD_INTS) for (let i = r; i < r + 8; i += 2) {
        minX = Math.min(minX, roads[i]); maxX = Math.max(maxX, roads[i]);
        minZ = Math.min(minZ, roads[i + 1]); maxZ = Math.max(maxZ, roads[i + 1]);
    }
    const k = Math.min((MAP_W - 2 * MAP_PAD) / Math.max(1, maxX - minX), (MAP_H - 2 * MAP_PAD) / Math.max(1, maxZ - minZ));
    const ox = (MAP_W - (maxX - minX) * k) / 2, oy = (MAP_H - (maxZ - minZ) * k) / 2;
    return (x: number, z: number) => [ox + (x - minX) * k, oy + (maxZ - z) * k] as const;
};

// Google-Maps-style light basemap.
const G = {
    land: "#F1F3F4", water: "#AADAFF", green: "#C6EBD0", building: "#E4E6E9", buildingEdge: "#D6D9DD", hospital: "#F6DEDC",
    casing: "#D2D6DB", road: "#FFFFFF", highway: "#9EB2CE", highwayCasing: "#7E93B3",
};
type Proj = (x: number, z: number) => readonly [number, number];

// Street < 20 m, major road, highway (UseHighwayRules): drawn width in metres and minimum px so the network reads at city zoom.
const ROAD_STYLE = [
    { m: 10, min: 1.2, fill: G.road, casing: G.casing },
    { m: 18, min: 2, fill: G.road, casing: G.casing },
    { m: 22, min: 2.5, fill: G.highway, casing: G.highwayCasing },
];
const roadClass = (roads: number[], i: number) => roads[i + 9] ? 2 : roads[i + 8] >= 20 ? 1 : 0;
/** True when the screen-space box [x0..x1] × [y0..y1] misses the canvas (with a margin for line widths). */
const offCanvas = (x0: number, y0: number, x1: number, y1: number) => x1 < -40 || y1 < -40 || x0 > MAP_W + 40 || y0 > MAP_H + 40;
interface GroundLoop { pts: number[]; x0: number; z0: number; x1: number; z1: number; } // grid units, bbox for culling
const withBox = (loops: number[][]): GroundLoop[] => loops.map(pts => {
    let x0 = Infinity, z0 = Infinity, x1 = -Infinity, z1 = -Infinity;
    for (let i = 0; i < pts.length; i += 2) { x0 = Math.min(x0, pts[i]); x1 = Math.max(x1, pts[i]); z0 = Math.min(z0, pts[i + 1]); z1 = Math.max(z1, pts[i + 1]); }
    return { pts, x0, z0, x1, z1 };
});

/** Google-style roads, small to large so highways sit on top; px = canvas units per metre, so roads widen as you zoom in. */
const drawRoads = (ctx: CanvasRenderingContext2D, roads: number[], project: Proj, px: number) => {
    ctx.lineCap = "round"; ctx.lineJoin = "round";
    ROAD_STYLE.forEach((st, cls) => {
        ctx.beginPath();
        for (let i = 0; i + 9 < roads.length; i += ROAD_INTS) {
            if (roadClass(roads, i) !== cls) continue;
            const [ax, ay] = project(roads[i], roads[i + 1]), [bx, by] = project(roads[i + 2], roads[i + 3]);
            const [cx, cy] = project(roads[i + 4], roads[i + 5]), [dx, dy] = project(roads[i + 6], roads[i + 7]);
            // A bezier stays inside its control points' box, so this cull is exact.
            if (offCanvas(Math.min(ax, bx, cx, dx), Math.min(ay, by, cy, dy), Math.max(ax, bx, cx, dx), Math.max(ay, by, cy, dy))) continue;
            ctx.moveTo(ax, ay);
            ctx.bezierCurveTo(bx, by, cx, cy, dx, dy);
        }
        const w = Math.max(st.min, st.m * px);
        ctx.strokeStyle = st.casing; ctx.lineWidth = w + Math.max(1.5, w * 0.2); ctx.stroke(); // class casings first, so its junctions merge cleanly
        ctx.strokeStyle = st.fill; ctx.lineWidth = w; ctx.stroke();
    });
};

/** Patrol routes (POL) on top of the roads: a white casing, then the route colour; px as in drawRoads. */
const drawRoutes = (ctx: CanvasRenderingContext2D, routes: PolRoute[], project: Proj, px: number) => {
    ctx.lineCap = "round"; ctx.lineJoin = "round";
    for (const r of routes) {
        ctx.beginPath();
        for (let i = 0; i + 7 < r.geo.length; i += 8) {
            const [ax, ay] = project(r.geo[i], r.geo[i + 1]), [bx, by] = project(r.geo[i + 2], r.geo[i + 3]);
            const [cx, cy] = project(r.geo[i + 4], r.geo[i + 5]), [dx, dy] = project(r.geo[i + 6], r.geo[i + 7]);
            ctx.moveTo(ax, ay);
            ctx.bezierCurveTo(bx, by, cx, cy, dx, dy);
        }
        const w = Math.max(3, 6 * px);
        ctx.globalAlpha = r.enabled ? 1 : 0.4;
        ctx.strokeStyle = "#ffffff"; ctx.lineWidth = w + 2; ctx.stroke();
        ctx.strokeStyle = r.color; ctx.lineWidth = w; ctx.stroke();
        ctx.globalAlpha = 1;
    }
};

/** Smooth water/park outlines (grid units, from ground-outline.ts) and flat building footprints. */
const CORNERS = [[1, 1], [1, -1], [-1, -1], [-1, 1]];
const drawBase = (ctx: CanvasRenderingContext2D, shapes: { water: GroundLoop[]; green: GroundLoop[] }, b: number[], project: Proj, px: number) => {
    const grid = (x: number, z: number) => project(GROUND_MIN + x * GROUND_CELL, GROUND_MIN + z * GROUND_CELL);
    for (const [loops, fill] of [[shapes.green, G.green], [shapes.water, G.water]] as const) {
        ctx.beginPath();
        for (const l of loops) {
            const [ax, ay] = grid(l.x0, l.z0), [bx, by] = grid(l.x1, l.z1); // z flips on screen, hence min/max
            if (offCanvas(Math.min(ax, bx), Math.min(ay, by), Math.max(ax, bx), Math.max(ay, by))) continue;
            for (let i = 0; i < l.pts.length; i += 2) {
                const [sx, sy] = grid(l.pts[i], l.pts[i + 1]);
                i ? ctx.lineTo(sx, sy) : ctx.moveTo(sx, sy);
            }
        }
        ctx.fillStyle = fill; ctx.fill("evenodd");
    }
    if (px < 0.25) return; // like Google: no buildings at city zoom, they'd be sub-pixel specks
    for (const [hospital, fill] of [[false, G.building], [true, G.hospital]] as const) {
        ctx.beginPath();
        for (let i = 0; i < b.length; i += 7) {
            const x = b[i], z = b[i + 1], hw = b[i + 2], hd = b[i + 3];
            if ((b[i + 6] !== 0) !== hospital || Math.max(hw, hd) * px < 0.4) continue; // kind 1/2 = hospital/depot; sub-pixel
            const [cx, cy] = project(x, z), r = Math.max(hw, hd) * 1.5 * px;
            if (offCanvas(cx - r, cy - r, cx + r, cy + r)) continue;
            const a = (b[i + 5] / 100) * Math.PI / 180, fx = Math.sin(a), fz = Math.cos(a), rx = Math.cos(a), rz = -Math.sin(a);
            for (let k = 0; k < 4; k++) {
                const [u, w] = CORNERS[k], [sx, sy] = project(x + rx * hw * u + fx * hd * w, z + rz * hw * u + fz * hd * w);
                k ? ctx.lineTo(sx, sy) : ctx.moveTo(sx, sy);
            }
            ctx.closePath();
        }
        ctx.fillStyle = fill; ctx.fill();
        if (px > 0.5) { ctx.strokeStyle = G.buildingEdge; ctx.lineWidth = 1; ctx.stroke(); }
    }
};

const Marker = ({ at, className, title, label }: { at: readonly [number, number]; className: string; title: string; label?: string }) => (
    <div className={styles.marker} style={{ left: `${(at[0] / MAP_W) * 100}%`, top: `${(at[1] / MAP_H) * 100}%` }} title={title}>
        <div className={className} />
        {label && <span className={styles.markerLabel}>{label}</span>}
    </div>
);

const MAX_ZOOM = 40;
const HOME = { k: 1, x: 0, y: 0 };

// ---- POL: patrol routes of all stations (PatrolRouteSystem); edited in each station's building panel ----

const RoutesTab = ({ s }: { s: State }) => {
    const routes = s.routes ?? [];
    if (routes.length === 0) return <Empty>{t("Noch keine Streifenrouten: im Gebäudemenü einer Polizeiwache 'Neue Route' wählen", "No patrol routes yet: choose 'New route' in a police station's building panel")}</Empty>;
    const running = routes.reduce((a, r) => a + r.running, 0), planned = routes.reduce((a, r) => a + (r.enabled ? r.cars : 0), 0);
    const cover = Math.round(routes.reduce((a, r) => a + r.coverage, 0) / routes.length);
    const hh = (h: number) => `${String(h).padStart(2, "0")}:00`;
    return (
        <div>
            <section className={styles.card} style={{ marginBottom: "12rem" }}>
                <b>{t(`${routes.length} Routen · ${running}/${planned} Wagen unterwegs · Abdeckung ${cover} %`, `${routes.length} routes · ${running}/${planned} cars out · coverage ${cover}%`,
                    `${routes.length} itinéraires · ${running}/${planned} voitures en route · couverture ${cover} %`, `${routes.length} rutas · ${running}/${planned} coches fuera · cobertura ${cover} %`)}</b>
                <div className={styles.note}>{t("Abdeckung: Anteil der Strassen einer Route, die in den letzten 4 Stunden bestreift wurden.", "Coverage: share of a route's roads patrolled in the last 4 hours.")}</div>
            </section>
            {routes.map(r => (
                <section key={`${r.id}-${r.name}`} className={styles.card} style={{ borderLeft: `8rem solid ${r.color}`, marginBottom: "8rem", opacity: r.enabled ? 1 : 0.6 }}
                    onClick={() => trigger("realisticEMS", "jumpTo", r.id, r.ver)}>
                    <div style={{ display: "flex", justifyContent: "space-between" }}>
                        <b>{r.name}</b><span className={styles.note}>{r.station}</span>
                    </div>
                    <div className={styles.note}>
                        {r.mode === 0 ? t(`Dauerstreife · ${r.running}/${r.cars} Wagen`, `Continuous · ${r.running}/${r.cars} cars`, `Continue · ${r.running}/${r.cars} voitures`, `Continua · ${r.running}/${r.cars} coches`)
                            : t(`Fahrplan alle ${r.interval} h · ${r.running} unterwegs`, `Every ${r.interval} h · ${r.running} out`, `Toutes les ${r.interval} h · ${r.running} en route`, `Cada ${r.interval} h · ${r.running} fuera`)}
                        {" · "}{r.from === r.to ? t("ganztags", "all day") : `${hh(r.from)}–${hh(r.to)}`}{" · "}{(r.lengthM / 1000).toFixed(1)} km
                    </div>
                    <div className={styles.note}>
                        {t(`Abdeckung ${r.coverage} % · Kriminalität ${r.crime < 0 ? "–" : r.crime + " %"} · Runden ${r.laps} · unterbrochen ${r.interrupts}× · ausgefallen ${r.missed}×`,
                            `Coverage ${r.coverage}% · crime ${r.crime < 0 ? "–" : r.crime + "%"} · laps ${r.laps} · interrupted ${r.interrupts}× · missed ${r.missed}×`,
                            `Couverture ${r.coverage} % · criminalité ${r.crime < 0 ? "–" : r.crime + " %"} · tours ${r.laps} · interrompue ${r.interrupts}× · annulée ${r.missed}×`,
                            `Cobertura ${r.coverage} % · criminalidad ${r.crime < 0 ? "–" : r.crime + " %"} · vueltas ${r.laps} · interrumpida ${r.interrupts}× · perdida ${r.missed}×`)}
                    </div>
                    {r.warn && <div role="alert" style={{ color: "#c62828", fontWeight: 700 }}>⚠ {r.warn}</div>}
                </section>
            ))}
        </div>
    );
};

const KarteTab = ({ s, compact }: { s: State; compact?: boolean }) => {
    const roads = useValue(roads$);
    const canvas = useRef<HTMLCanvasElement>(null);
    // View = zoom k and pan x/y in canvas units, applied on top of the fit-to-city projection.
    const [view, setView] = useState(HOME);
    const [mode3d, setMode3d] = useState(false);
    const [beta, setBeta] = useState(false);
    const betaOn = useValue(settings$).some(x => x.name === "EnableMap3dPro" && x.bool);
    const drag = useRef<readonly [number, number] | null>(null);
    const fit = useMemo(() => projection(roads), [roads]);
    const project = (x: number, z: number) => { const [px, py] = fit(x, z); return [px * view.k + view.x, py * view.k + view.y] as const; };
    const buildings = useValue(buildings$), ground = useValue(ground$);
    const shapes = useMemo(() => ({ water: withBox(outlines(ground, GROUND_N, "1")), green: withBox(outlines(ground, GROUND_N, "2")) }), [ground]);
    const rendered = useRef(HOME); // view the canvas pixels were last drawn with
    // Redraw when routes change shape, colour or state, not on every snapshot.
    const routes = s.routes;
    const routesKey = POL ? (routes ?? []).map(r => `${r.color}${r.enabled ? 1 : 0}${r.geo.length}${r.geo[0] ?? 0}`).join("|") : "";
    // Parks/water/buildings come from the 3D map's data; request it while the full 2D map shows, free it otherwise.
    useEffect(() => {
        if (mode3d || compact) return;
        trigger("realisticEMS", "refreshMap3d");
        return () => trigger("realisticEMS", "closeMap3d");
    }, [mode3d, compact]);

    const toMap = (e: MouseEvent<HTMLDivElement>) => {
        const r = e.currentTarget.getBoundingClientRect();
        return [((e.clientX - r.left) / r.width) * MAP_W, ((e.clientY - r.top) / r.height) * MAP_H] as const;
    };
    // Zoom keeping the point (mx, my) under the cursor fixed.
    const zoomAt = (mx: number, my: number, f: number) => setView(v => {
        const k = Math.min(MAX_ZOOM, Math.max(1, v.k * f)), r = k / v.k;
        return k === 1 ? HOME : { k, x: mx - (mx - v.x) * r, y: my - (my - v.y) * r };
    });
    const onMove = (e: MouseEvent<HTMLDivElement>) => {
        if (!drag.current) return;
        const [mx, my] = toMap(e), [dx, dy] = drag.current;
        drag.current = [mx, my];
        setView(v => ({ ...v, x: v.x + mx - dx, y: v.y + my - dy }));
    };

    // While panning/zooming, only CSS-transform the last drawing (cheap); redraw crisply once the view rests for 120 ms.
    // Markers are %-positioned in the same canvas space, so they stay aligned with the transformed drawing.
    useEffect(() => {
        const c = canvas.current, ctx = c?.getContext("2d");
        if (!c || !ctx) return;
        const r = rendered.current, s = view.k / r.k;
        c.style.transformOrigin = "0 0";
        c.style.transform = `translate(${((view.x - r.x * s) / MAP_W) * 100}%, ${((view.y - r.y * s) / MAP_H) * 100}%) scale(${s})`;
        const id = setTimeout(() => {
            const px = Math.abs(project(1, 0)[0] - project(0, 0)[0]);
            ctx.fillStyle = G.land;
            ctx.fillRect(0, 0, MAP_W, MAP_H);
            drawBase(ctx, shapes, buildings, project, px);
            drawRoads(ctx, roads, project, px);
            if (POL && routes) drawRoutes(ctx, routes, project, px);
            rendered.current = view;
            c.style.transform = "";
        }, 120);
        return () => clearTimeout(id);
    }, [roads, view, mode3d, buildings, shapes, routesKey]);
    if (roads.length === 0) return <Empty>{t("Noch keine Strassen gebaut", "No roads built yet")}</Empty>;
    // Active units last so they are drawn on top of parked ones.
    const vehicles = [...s.vehicles].sort((a, b) => Number(isActive(a)) - Number(isActive(b)));
    const mapEl = (
        <div className={compact ? `${styles.map} ${styles.mapCompact}` : styles.map}
            onWheel={e => { e.stopPropagation(); const [mx, my] = toMap(e); zoomAt(mx, my, e.deltaY < 0 ? 1.25 : 0.8); }}
            onMouseDown={e => { drag.current = toMap(e); }}
            onMouseMove={onMove}
            onMouseUp={() => { drag.current = null; }}
            onMouseLeave={() => { drag.current = null; }}>
            <canvas ref={canvas} width={MAP_W} height={MAP_H} className={styles.mapCanvas} />
            {s.stations.filter(st => st.kind === (POL ? "police" : "rtw")).map(st => <Marker key={"w" + st.name} at={project(st.x, st.z)} className={styles.mkStation} title={t(`Wache ${st.name}: ${st.free}/${st.total} frei`, `Station ${st.name}: ${st.free}/${st.total} available`, `Station ${st.name} : ${st.free}/${st.total} disponibles`, `Base ${st.name}: ${st.free}/${st.total} disponibles`)} />)}
            {!POL && s.hospitals.map(h => <Marker key={"h" + h.name} at={project(h.x, h.z)} className={h.accepts ? styles.mkHospital : styles.mkHospitalFull} title={`${h.name}: ${h.used}/${h.beds} ${t("Betten", "beds")}`} />)}
            {s.police.map(p => (
                <Marker key={p.callsign} at={project(p.x, p.z)} className={`${styles.mkPolice} ${STATUS_CLASS[p.status] ?? styles.sOff}`}
                    title={`${p.callsign} · ${statusText(p.status)} · ${p.station}`} label={isActive(p) ? p.callsign : undefined} />
            ))}
            {vehicles.map(v => (
                <Marker key={v.callsign} at={project(v.x, v.z)} className={`${POL ? styles.mkPolice : v.nef ? styles.mkNef : styles.mkRtw} ${STATUS_CLASS[v.status] ?? styles.sOff}`}
                    title={`${v.callsign} · ${statusText(v.status)}${v.reason ? " · " + v.reason : ""}`} label={isActive(v) ? v.callsign : undefined} />
            ))}
            <div className={styles.mapControls} onMouseDown={e => e.stopPropagation()}>
                <button onClick={() => zoomAt(MAP_W / 2, MAP_H / 2, 1.25)}>+</button>
                <button onClick={() => zoomAt(MAP_W / 2, MAP_H / 2, 0.8)}>−</button>
                <button onClick={() => setView(HOME)} title={t("Ganze Stadt", "Whole city")}>◎</button>
            </div>
        </div>
    );
    if (compact) return <div className={styles.fillCol}>{mapEl}</div>;
    return (
        <div className={styles.mapFull}>
            {mode3d ? <div className={styles.map3dWrap}>{beta ? <Map3DPro /> : <Map3D embedded />}</div> : mapEl}
            <div className={styles.mapBar}>
                <div className={`${styles.seg} ${styles.mapSeg}`}>
                    <button className={`${styles.segBtn} ${!mode3d ? styles.segOn : ""}`} onClick={() => { setMode3d(false); setBeta(false); }}>2D</button>
                    <button className={`${styles.segBtn} ${mode3d && !beta ? styles.segOn : ""}`} onClick={() => { setMode3d(true); setBeta(false); }}>3D</button>
                    {betaOn && <button className={`${styles.segBtn} ${beta ? styles.segOn : ""}`} onClick={() => { setMode3d(true); setBeta(true); }}>3D Beta</button>}
                </div>
                {!mode3d && <button className={styles.mapPill} onClick={() => setView(HOME)}><NavIcon id="Map" /><span>{t("Ganze Stadt", "Whole city")}</span></button>}
            </div>
            {!mode3d && <div className={styles.mapKey}>
                {(POL ? ["Anfahrt", "am Einsatzort", "Rückfahrt", "frei", "Streife"] : ["Anfahrt", "am Einsatzort", "Transport", "Rückfahrt", "frei", "Streife"]).map(st => (
                    <span key={st}><i className={`${styles.dotk} ${STATUS_CLASS[st]}`} />{statusText(st)}</span>
                ))}
                {!POL && <span><i className={`${styles.mkNef} ${styles.sReturning}`} />{t("Notarzt", "doctor")}</span>}
                {!POL && <span><i className={styles.mkHospital} />{t("Spital", "hospital")}</span>}
                <span><i className={styles.mkStation} />{t("Wache", "station")}</span>
                <span><i className={`${styles.mkPolice} ${styles.sPatrol}`} />{t("Polizei", "police")}</span>
            </div>}
        </div>
    );
};

// ---- Fire cover plan (FirePlanSystem.cs): where stations and how many engines ----

interface PlanSite { x: number; z: number; have: number; need: number; calls: number; isNew: boolean; name: string; }
interface FirePlan { seq: number; radius: number; calls: number[]; sites: PlanSite[]; } // calls: x, z, site index
const firePlan$ = bindValue<FirePlan | null>("realisticEMS", "firePlan", null);
const runPlan = () => trigger("realisticEMS", "firePlanRun");
const PLAN_RADII = [1000, 1500, 2000, 3000];

const PlanTab = () => {
    const plan = useValue(firePlan$);
    const roads = useValue(roads$);
    const canvas = useRef<HTMLCanvasElement>(null);
    const fit = useMemo(() => projection(roads), [roads]);
    useEffect(() => {
        const ctx = canvas.current?.getContext("2d");
        if (!ctx) return;
        ctx.fillStyle = G.land;
        ctx.fillRect(0, 0, MAP_W, MAP_H);
        drawRoads(ctx, roads, fit, Math.abs(fit(1, 0)[0] - fit(0, 0)[0]));
        if (!plan) return;
        ctx.lineWidth = 1.5;
        const r = Math.abs(fit(plan.radius, 0)[0] - fit(0, 0)[0]);
        for (const s of plan.sites) {
            const [x, y] = fit(s.x, s.z);
            ctx.beginPath();
            ctx.arc(x, y, r, 0, 2 * Math.PI);
            ctx.fillStyle = s.isNew ? "rgba(240, 138, 36, 0.14)" : "rgba(79, 174, 106, 0.14)";
            ctx.strokeStyle = s.isNew ? "#f08a24" : "#4fae6a";
            ctx.fill(); ctx.stroke();
        }
        for (let i = 0; i + 2 < plan.calls.length; i += 3) {
            const [x, y] = fit(plan.calls[i], plan.calls[i + 1]);
            ctx.fillStyle = plan.sites[plan.calls[i + 2]]?.isNew ? "#e8473e" : "#4c5566";
            ctx.fillRect(x - 3, y - 3, 6, 6);
        }
    }, [plan, roads, fit]);
    const has = !!plan && plan.seq > 0, n = has ? plan!.calls.length / 3 : 0;
    const fresh = has ? plan!.sites.filter(s => s.isNew) : [];
    const covered = has ? plan!.sites.filter(s => !s.isNew).reduce((a, s) => a + s.calls, 0) : 0;
    return (<>
        <div className={`${styles.mapFull} ${styles.mapPlan}`}>
            <div className={styles.planMap}>
                <canvas ref={canvas} width={MAP_W} height={MAP_H} className={styles.mapCanvas} />
                {has && plan!.sites.map((s, i) => <Marker key={i} at={fit(s.x, s.z)} className={s.isNew ? styles.mkNewSite : styles.mkStation}
                    title={s.isNew ? t(`Neue Wache: ${s.need} Löschfahrzeuge`, `New station: ${s.need} engines`, `Nouvelle caserne : ${s.need} engins`, `Nuevo parque: ${s.need} autobombas`) : `${s.name}: ${s.have} → ${s.need}`}
                    label={s.isNew ? `N${fresh.indexOf(s) + 1} · ${s.need}` : s.need > s.have ? `${s.have}→${s.need}` : undefined} />)}
            </div>
            {(!has || n === 0) && <div className={styles.mapEmpty}><EmptyW title={has ? t("Noch keine Brände", "No fires yet") : t("Noch nicht berechnet", "Not calculated yet")}
                text={has ? t("Lass die Stadt laufen, bis es ein paar Mal gebrannt hat.", "Let the city run until a few fires have happened.")
                    : t("Berechnen pausiert das Spiel und zeigt, wo Feuerwachen und Löschfahrzeuge fehlen.", "Calculate pauses the game and shows where fire stations and engines are missing.")} /></div>}
            <div className={styles.mapBar}>
                <div className={`${styles.seg} ${styles.mapSeg}`}>
                    {PLAN_RADII.map(r => <button key={r} className={`${styles.segBtn} ${plan?.radius === r ? styles.segOn : ""}`}
                        onClick={() => { trigger("realisticEMS", "setSetting", "FirePlanRadius", r); runPlan(); }}>{r} m</button>)}
                </div>
                <button className={`${styles.mapPill} ${styles.mapPillSolid}`} onClick={runPlan}><NavIcon id="Trend" /><span>{t("Berechnen", "Calculate")}</span></button>
            </div>
            {has && n > 0 && <div className={styles.mapKey}>
                <b>{t(`${n} Brände · ${Math.round((covered / n) * 100)}% abgedeckt`, `${n} fires · ${Math.round((covered / n) * 100)}% covered`, `${n} incendies · ${Math.round((covered / n) * 100)} % couverts`, `${n} incendios · ${Math.round((covered / n) * 100)} % cubiertos`)}</b>
                <span><i className={styles.mkStation} />{t("bestehende Wache", "existing station")}</span>
                <span><i className={styles.mkNewSite} />{t("neu bauen", "build new")}</span>
                <span><i className={styles.dotk} style={{ backgroundColor: "#e8473e" }} />{t("Brand ausser Reichweite", "fire out of range")}</span>
            </div>}
        </div>
        {has && n > 0 && <>
            {fresh.length > 0 && <PrefSec head={t("Neue Wachen", "New stations")}>
                {fresh.map((s, i) => (
                    <div key={i} className={styles.pref}>
                        <div className={styles.prefText}><div className={styles.settingLabel}>N{i + 1} · {t("Neue Feuerwache", "New fire station")}</div>
                            <div className={styles.settingDesc}>{t(`${s.need} Löschfahrzeuge · ${s.calls} Brände in der Nähe`, `${s.need} engines · ${s.calls} fires nearby`, `${s.need} engins · ${s.calls} incendies à proximité`, `${s.need} autobombas · ${s.calls} incendios cerca`)}</div></div>
                        <span className={styles.chip_warn}>{t("bauen", "build")}</span>
                    </div>
                ))}
            </PrefSec>}
            <PrefSec head={t("Bestehende Wachen", "Existing stations")}>
                {plan!.sites.filter(s => !s.isNew).map((s, i) => (
                    <div key={i} className={styles.pref}>
                        <div className={styles.prefText}><div className={styles.settingLabel}>{s.name}</div>
                            <div className={styles.settingDesc}>{s.calls === 0 ? t("Keine Brände im Gebiet", "No fires in its area")
                                : s.need > s.have ? t(`${s.have} → ${s.need} Löschfahrzeuge · ${s.calls} Brände`, `${s.have} → ${s.need} engines · ${s.calls} fires`, `${s.have} → ${s.need} engins · ${s.calls} incendies`, `${s.have} → ${s.need} autobombas · ${s.calls} incendios`)
                                : t(`${s.have} Löschfahrzeuge reichen · ${s.calls} Brände`, `${s.have} engines are enough · ${s.calls} fires`, `${s.have} engins suffisent · ${s.calls} incendies`, `${s.have} autobombas bastan · ${s.calls} incendios`)}</div></div>
                        <span className={s.need > s.have ? styles.chip_bad : styles.chip_ok}>{s.need > s.have ? t("zu wenig", "too few") : "ok"}</span>
                    </div>
                ))}
            </PrefSec>
            <PrefInfo>{t(`Abdeckung = Luftlinie im gewählten Radius (${plan!.radius} m).`, `Coverage is straight-line distance within the selected radius (${plan!.radius} m).`, `La couverture se mesure à vol d'oiseau dans le rayon choisi (${plan!.radius} m).`, `La cobertura es la distancia en línea recta dentro del radio elegido (${plan!.radius} m).`)}</PrefInfo>
        </>}
    </>);
};

// ---- Depot plan (DepotPlanSystem.cs): where new ambulance depots go, what is demolished, which roads are added ----

interface DepotSite { x: number; z: number; yaw: number; hw: number; hd: number; gain: number; on: boolean; deletes: number[]; road: number[]; }
interface DepotPlan { seq: number; target: number; before: number; after: number; status: string; cost: number; sites: DepotSite[]; heat: number[]; }
const depotPlan$ = bindValue<DepotPlan | null>("realisticEMS", "depotPlan", null);
const DEPOT_TARGETS = [20, 15, 10];
const PLAN_STATUS: Record<string, [string, string]> = {
    empty: ["Noch keine Einwohner oder Einsätze.", "No residents or calls yet."],
    noprefab: ["Rettungswache-Gebäude nicht gefunden.", "Ambulance depot building not found."],
    nolot: ["Für die restlichen Gebiete gibt es keinen freien Bauplatz.", "No free lot left for the remaining areas."],
    cap: ["Maximal 12 neue Wachen pro Plan erreicht.", "Reached the limit of 12 new depots per plan."],
    applied: ["Plan gebaut.", "Plan built."],
    none: ["Nichts gebaut.", "Nothing built."],
    error: ["Fehler beim Planen, siehe Protokoll.", "Planning failed, see the log."],
};

const DepotPlanTab = () => {
    const plan = useValue(depotPlan$);
    const roads = useValue(roads$);
    const canvas = useRef<HTMLCanvasElement>(null);
    const fit = useMemo(() => projection(roads), [roads]);
    const [target, setTarget] = useState(15);
    const [demolish, setDemolish] = useState(true);
    const [newRoads, setNewRoads] = useState(true);
    const run = (min: number) => { setTarget(min); trigger("realisticEMS", "depotPlanRun", min, (demolish ? 1 : 0) | (newRoads ? 2 : 0)); };
    useEffect(() => {
        const ctx = canvas.current?.getContext("2d");
        if (!ctx) return;
        const px = Math.abs(fit(1, 0)[0] - fit(0, 0)[0]);
        ctx.fillStyle = G.land;
        ctx.fillRect(0, 0, MAP_W, MAP_H);
        if (!plan) { drawRoads(ctx, roads, fit, px); return; }
        // Demand heat under the roads: 250 m cells, red = most likely calls.
        let max = 1;
        for (let i = 2; i < plan.heat.length; i += 3) max = Math.max(max, plan.heat[i]);
        const cell = 250 * px;
        for (let i = 0; i + 2 < plan.heat.length; i += 3) {
            const [x, y] = fit(plan.heat[i], plan.heat[i + 1]);
            ctx.fillStyle = `rgba(232, 71, 62, ${(0.08 + 0.5 * plan.heat[i + 2] / max).toFixed(2)})`;
            ctx.fillRect(x - cell / 2, y - cell / 2, cell, cell);
        }
        drawRoads(ctx, roads, fit, px);
        for (const s of plan.sites) {
            ctx.globalAlpha = s.on ? 1 : 0.35;
            if (s.road.length === 4) { // new road stub, dashed
                const [ax, ay] = fit(s.road[0], s.road[1]), [bx, by] = fit(s.road[2], s.road[3]);
                ctx.setLineDash([4, 3]); ctx.strokeStyle = "#2f6fd6"; ctx.lineWidth = 3;
                ctx.beginPath(); ctx.moveTo(ax, ay); ctx.lineTo(bx, by); ctx.stroke(); ctx.setLineDash([]);
            }
            ctx.strokeStyle = "#e8473e"; ctx.lineWidth = 2; // demolished buildings, X
            for (let i = 0; i + 1 < s.deletes.length; i += 2) {
                const [x, y] = fit(s.deletes[i], s.deletes[i + 1]);
                ctx.beginPath(); ctx.moveTo(x - 4, y - 4); ctx.lineTo(x + 4, y + 4); ctx.moveTo(x + 4, y - 4); ctx.lineTo(x - 4, y + 4); ctx.stroke();
            }
            const a = (s.yaw / 100) * Math.PI / 180, fx = Math.sin(a), fz = Math.cos(a), rx = Math.cos(a), rz = -Math.sin(a);
            ctx.beginPath(); // depot lot footprint
            CORNERS.forEach(([u, w], k) => {
                const [sx, sy] = fit(s.x + rx * s.hw * u + fx * s.hd * w, s.z + rz * s.hw * u + fz * s.hd * w);
                k ? ctx.lineTo(sx, sy) : ctx.moveTo(sx, sy);
            });
            ctx.closePath(); ctx.fillStyle = "#4fae6a"; ctx.fill();
            ctx.globalAlpha = 1;
        }
    }, [plan, roads, fit]);
    const on = plan?.sites.filter(s => s.on) ?? [];
    const has = !!plan && plan.seq > 0, status = plan ? PLAN_STATUS[plan.status] : undefined;
    return (<>
        <div className={`${styles.mapFull} ${styles.mapPlan}`}>
            <div className={styles.planMap}>
                <canvas ref={canvas} width={MAP_W} height={MAP_H} className={styles.mapCanvas} />
                {has && plan!.sites.map((s, i) => <Marker key={i} at={fit(s.x, s.z)} className={styles.mkNewSite} title={t(`Neue Wache ${i + 1}`, `New depot ${i + 1}`, `Nouvelle base ${i + 1}`, `Nueva base ${i + 1}`)} label={`N${i + 1}`} />)}
            </div>
            {!has && <div className={styles.mapEmpty}><EmptyW title={t("Noch kein Plan", "No plan yet")}
                text={t("Wähle ein Ziel. Die Fahrzeit wird aus Streckenlänge und Tempolimit berechnet, in echten Minuten.", "Pick a target. Drive time comes from route length and speed limit, in real minutes.")} /></div>}
            <div className={styles.mapBar}>
                <div className={`${styles.seg} ${styles.mapSeg}`}>
                    {DEPOT_TARGETS.map(m => <button key={m} className={`${styles.segBtn} ${has && target === m ? styles.segOn : ""}`} onClick={() => run(m)}>90% &lt; {m} min</button>)}
                </div>
                <button className={`${styles.mapPill} ${demolish ? styles.mapPillSolid : ""}`} onClick={() => setDemolish(!demolish)}>{t("Abreissen erlaubt", "Allow demolition")}</button>
                <button className={`${styles.mapPill} ${newRoads ? styles.mapPillSolid : ""}`} onClick={() => setNewRoads(!newRoads)}>{t("Strassen bauen", "Build roads")}</button>
            </div>
            {has && <div className={styles.mapKey}>
                <b>{t(`${plan!.before}% → ${plan!.after}% unter ${plan!.target} min`, `${plan!.before}% → ${plan!.after}% within ${plan!.target} min`, `${plan!.before} % → ${plan!.after} % en moins de ${plan!.target} min`, `${plan!.before} % → ${plan!.after} % en menos de ${plan!.target} min`)}</b>
                <span><i className={styles.mkNewSite} />{t("neue Wache", "new depot")}</span>
                <span>{t("Rotes X: wird abgerissen", "Red X: demolished")}</span>
                <span>{t("Blau gestrichelt: neue Strasse", "Blue dashed: new road")}</span>
                <span>{t("Rot hinterlegt: viele Einsätze", "Red shading: many calls")}</span>
            </div>}
        </div>
        {has && plan!.sites.length > 0 && <PrefSec head={t("Neue Wachen", "New depots")}>
            {plan!.sites.map((s, i) => (
                <div key={i} className={styles.pref}>
                    <div className={styles.prefText}><div className={styles.settingLabel}>N{i + 1} · {t("Neue Rettungswache", "New ambulance depot")}</div>
                        <div className={styles.settingDesc}>{t(`${s.deletes.length / 2} Gebäude abreissen`, `demolish ${s.deletes.length / 2} buildings`, `démolir ${s.deletes.length / 2} bâtiments`, `derribar ${s.deletes.length / 2} edificios`)}{s.road.length === 4 && t(" · neue Strasse", " · new road")}</div></div>
                    <button className={`${styles.sw} ${s.on ? styles.swOn : ""}`} onClick={() => trigger("realisticEMS", "depotPlanToggle", i)}><span /></button>
                </div>
            ))}
        </PrefSec>}
        {has && plan!.sites.length > 0 && <button className={styles.crAdd} disabled={on.length === 0} onClick={() => trigger("realisticEMS", "depotPlanApply")}>
            <NavIcon id="Plus" /><span>{t(`${on.length} Wachen bauen · ₡${(on.length * plan!.cost).toLocaleString()}`, `Build ${on.length} depots · ₡${(on.length * plan!.cost).toLocaleString()}`, `Construire ${on.length} bases · ₡${(on.length * plan!.cost).toLocaleString()}`, `Construir ${on.length} bases · ₡${(on.length * plan!.cost).toLocaleString()}`)}</span>
        </button>}
        {has && status && <PrefInfo>{t(status[0], status[1])}</PrefInfo>}
    </>);
};

// ---- Dashboard: map, alerts, assignments, demand in one grid ----

interface Alert { sev: "high" | "medium" | "low"; title: string; text: string; }
const SEV_TEXT = { high: ["Hoch", "High"], medium: ["Mittel", "Medium"], low: ["Niedrig", "Low"] } as const;

/** Derived from the snapshot only; nothing new is simulated. */
const alerts = (s: State): Alert[] => {
    const out: Alert[] = [], o = s.overview;
    for (const v of s.vehicles.filter(v => isActive(v) && (v.level === "E" || v.level === "D")))
        out.push({ sev: "high", title: t("Kritischer Einsatz", "Critical call"), text: `${v.code} ${v.reason} · ${v.callsign} ${statusText(v.status)}` });
    for (const h of s.hospitals) {
        const p = pct(h.used, h.beds);
        if (!h.accepts) out.push({ sev: "high", title: tp("Spital voll", "Hospital full", "Zellen voll", "Cells full"), text: tp(`${h.name} nimmt niemanden mehr auf`, `${h.name} is no longer admitting`, `${h.name} hat keine freie Zelle`, `${h.name} has no free cell`) });
        else if (p >= 80) out.push({ sev: "medium", title: tp("Bettenengpass", "Bed shortage", "Zellenengpass", "Cell shortage"), text: `${h.name} · ${p}% ${t("belegt", "occupied")}` });
    }
    const freePct = pct(o.free, o.total);
    if (o.total > 0 && freePct < 20) out.push({ sev: "high", title: tp("Wenig freie RTW", "Few ambulances free", "Wenig freie Streifen", "Few patrol cars free"), text: t(`nur ${o.free} von ${o.total} frei`, `only ${o.free} of ${o.total} available`, `seulement ${o.free} sur ${o.total} disponibles`, `solo ${o.free} de ${o.total} disponibles`) });
    else if (o.total > 0 && freePct < 40) out.push({ sev: "medium", title: t("Auslastung steigt", "Load rising"), text: tp(`${o.free} von ${o.total} RTW frei`, `${o.free} of ${o.total} ambulances available`, `${o.free} von ${o.total} Streifen frei`, `${o.free} of ${o.total} patrol cars available`) });
    const resp = s.stats.response, late = resp.filter(x => x > HILFSFRIST).length;
    if (resp.length >= 5 && pct(late, resp.length) > 20)
        out.push({ sev: "medium", title: tp("Hilfsfrist verfehlt", "Response target missed", "Interventionszeit verfehlt", "Response target missed"), text: t(`${late} von ${resp.length} Einsätzen über ${HILFSFRIST} min`, `${late} of ${resp.length} calls over ${HILFSFRIST} min`, `${late} sur ${resp.length} interventions au-delà de ${HILFSFRIST} min`, `${late} de ${resp.length} avisos por encima de ${HILFSFRIST} min`) });
    if (!POL && !s.stations.some(st => st.kind === "rtw")) out.push({ sev: "low", title: t("Keine Rettungswache", "No ambulance depot"), text: t("Spitäler schicken ihre eigenen RTW", "Hospitals send their own ambulances") });
    if (POL && o.total === 0) out.push({ sev: "low", title: t("Keine Polizeiwache", "No police station"), text: t("Ohne Wache gibt es keine Streifen", "No station, no patrol cars") });
    return out;
};

type Unit = { callsign: string; status: string; station: string; destination?: string; id: number; ver: number; };
interface Call { key: string; callNo: string; address: string; code: string; level: string; reason: string; destination: string; units: Unit[];
    need?: string; phase?: string; clear?: number; changed?: boolean; } // POL details from the first car (PoliceBoard.cs)

// Call id = patient entity index from DispatchUISystem; units without one (0) each stay their own row.
const activeCalls = (s: State): Call[] => {
    const calls = new Map<string, Call>();
    for (const v of s.vehicles.filter(isActive)) {
        const key = v.call ? String(v.call) : v.callsign;
        const c = calls.get(key) ?? { key, callNo: v.callNo, address: v.address, code: v.code, level: v.level, reason: v.reason, destination: v.destination, units: [],
            need: v.units, phase: v.phase, clear: v.clear, changed: v.changed };
        if (!c.code && v.code) Object.assign(c, { code: v.code, level: v.level, reason: v.reason }); // NEF may carry no code
        if (!c.destination) c.destination = v.destination;
        if (!c.callNo) Object.assign(c, { callNo: v.callNo, address: v.address });
        c.units.push(v);
        calls.set(key, c);
    }
    // Police and fire brigade of a call join its row; ones without a call stay out of this tab.
    for (const u of [...s.police, ...(s.fire ?? [])].filter(u => u.call && isActive(u))) {
        const key = String(u.call);
        const c = calls.get(key) ?? { key, callNo: u.callNo, address: u.address, code: "", level: "", reason: "", destination: "", units: [] };
        if (!c.code && u.code) Object.assign(c, { code: u.code, level: u.level, reason: u.reason }); // priority even before the ambulance row exists
        c.units.push(u);
        calls.set(key, c);
    }
    return [...calls.values()].sort((a, b) => levelRank(a.level) - levelRank(b.level));
};

const jumpTo = (v: { id: number; ver: number }) => trigger("realisticEMS", "jumpTo", v.id, v.ver);
/** Title of a call without a code (AMB: patient transfer). */
const noReason = () => tp("Krankentransport", "Patient transfer", "Polizeieinsatz", "Police call");

// ---- Dashboard widgets: severity chart + wavy availability bars ----

const BAR_W = 240, PERIOD = 24; // rem; the wave path is PERIOD wide and slides by one PERIOD per loop (seamless)
const WAVE = "M0 8" + " q6 -8 12 0 q6 8 12 0".repeat(BAR_W / PERIOD + 3);
const availColor = (p: number) => (p >= 50 ? "#4fae6a" : p >= 20 ? "#f08a24" : "#e8473e");

/** M3 expressive wavy progress: moving wave for the filled part, flat track for the rest. */
const WavyBar = ({ pct: value, width = BAR_W, color }: { pct: number; width?: number; color?: string }) => {
    const p = Math.min(100, Math.max(0, value)), fill = Math.round((width * p) / 100), c = color ?? availColor(p);
    return (
        <div className={styles.wavy} style={{ width: `${width}rem` }}>
            {fill > 0 && (
                <div className={styles.waveClip} style={{ width: `${fill}rem` }}>
                    <svg className={styles.waveSvg} viewBox={`0 0 ${BAR_W + 3 * PERIOD} 16`} style={{ width: `${BAR_W + 3 * PERIOD}rem`, height: "16rem" }}>
                        <path d={WAVE} fill="none" stroke={c} strokeWidth="4" strokeLinecap="round" />
                    </svg>
                </div>
            )}
            {fill > 0 && <div className={styles.waveHead} style={{ left: `${fill}rem`, backgroundColor: c }} />}
            {fill < width && <div className={styles.waveTrack} style={fill > 0 ? { marginLeft: "10rem" } : undefined} />}
        </div>
    );
};

// ---- Dashboard: widget grid (dashboard-preview/index.html). Edit mode: drag header = move, corner = resize, ◐ = style, ✕ = remove. ----

const COLS = 12, ROW = 40, GAP = 16; // grid in rem
interface Item { id: string; type: string; variant: number; x: number; y: number; w: number; h: number; }
/** it = grid cell, w/h = body size in rem (what the widget may fill). */
interface WCtx { s: State; win: Win; it: Item; w: number; h: number; open: (k: OpK, id: string) => void; }
interface WDef {
    de: string; en: string; icon: string; desc: [string, string]; w: number; h: number; min: [number, number]; max?: [number, number];
    v: [string, string][]; single?: boolean; bleed?: boolean; render: (v: number, c: WCtx) => ReactNode;
}
const clamp = (v: number, a: number, b: number) => Math.min(b, Math.max(a, v));
const RING_R = 2 * Math.PI * 64;

const DashRing = ({ p, size, color }: { p: number | null; size: number; color: string }) => (
    <div className={styles.dRing} style={{ width: `${size}rem`, height: `${size}rem` }}>
        <svg viewBox="0 0 160 160" style={{ width: `${size}rem`, height: `${size}rem` }}>
            <circle cx="80" cy="80" r="64" fill="none" style={{ stroke: "var(--surface-hi)" }} strokeWidth="16" />
            {!!p && <circle cx="80" cy="80" r="64" fill="none" stroke={color} strokeWidth="16" strokeLinecap="round"
                strokeDasharray={`${(RING_R * Math.min(100, p)) / 100} ${RING_R}`} transform="rotate(-90 80 80)" />}
        </svg>
        <div className={styles.ringCenter}><span className={styles.dBig} style={{ fontSize: `${Math.max(14, size * 0.2)}rem` }}>{p === null ? "–" : `${p}%`}</span></div>
    </div>
);

/** Wave progress bar that fills its parent's width (RangeRow's bar without the range marks). */
const PBar = ({ pos, color }: { pos: number; color: string }) => (
    <div className={styles.rrBar}>
        <div className={styles.rrTrack} style={{ left: `${clamp(pos, 0, 100)}%`, marginLeft: "10rem" }} />
        <div className={styles.rrWave} style={{ width: `${clamp(pos, 0, 100)}%` }}>
            <svg className={styles.waveSvg} viewBox="0 0 2160 16" style={{ width: "2160rem", height: "16rem" }}>
                <path d={WAVE_LONG} fill="none" stroke={color} strokeWidth="4" strokeLinecap="round" />
            </svg>
        </div>
        <div className={styles.rrThumb} style={{ left: `${clamp(pos, 0, 100)}%`, backgroundColor: color }} />
    </div>
);

const Spark = ({ series, color }: { series: (number | null)[]; color: string }) => {
    const s = series.filter((x): x is number => x !== null), m = Math.max(1, ...s);
    return (
        <div className={styles.fillBox}>
            {s.length > 1 && <svg className={styles.trendSvg} viewBox="0 0 100 100" preserveAspectRatio="none">
                <polyline points={s.map((v, i) => `${(i / (s.length - 1)) * 100},${92 - (v / m) * 84}`).join(" ")} fill="none" style={{ stroke: color }} strokeWidth="3" strokeLinejoin="round" vectorEffect="non-scaling-stroke" />
            </svg>}
        </div>
    );
};

const bigSize = (c: WCtx) => clamp(Math.min(c.w, c.h) * 0.34, 20, 72);

/** Percentage widget: 0 ring, 1 wave bar, 2 number + trend. */
const Meter = ({ v, p, series, sub, c }: { v: number; p: number | null; series?: (number | null)[]; sub: string; c: WCtx }) => {
    const col = availColor(p ?? 0), big = <div className={styles.dBig} style={{ fontSize: `${bigSize(c)}rem` }}>{p === null ? "–" : `${p}%`}</div>;
    if (v === 0) {
        const wide = c.it.w >= 4 && c.it.w >= c.it.h * 1.8, label = c.it.h >= 4;
        return wide
            ? <div className={styles.mWide}><DashRing p={p} size={c.h} color={col} /><div className={styles.mText}>{big}<div className={styles.lbl}>{sub}</div></div></div>
            : <div className={styles.mCol}><DashRing p={p} size={Math.max(40, Math.min(c.w, c.h - (label ? 24 : 0)))} color={col} />{label && <div className={styles.lblCtr}>{sub}</div>}</div>;
    }
    return <div className={styles.mWrap}>{big}<div className={styles.lbl}>{sub}</div>{v === 1 || !series ? <PBar pos={p ?? 0} color={col} /> : <Spark series={series} color={col} />}</div>;
};

const EmptyW = ({ title, text }: { title: string; text: string }) => (
    <div className={styles.emptyW}><NavIcon id="Check" /><b>{title}</b>{text && <span>{text}</span>}</div>
);

const hospColor = (p: number) => (p >= 100 ? "#e8473e" : p >= 80 ? "#f08a24" : "#4fae6a");
const METER_V: [string, string][] = [["Ring", "Ring"], ["Wellenbalken", "Wave bar"], ["Zahl + Verlauf", "Number + trend"]];

const WIDGETS: Record<string, WDef> = {
    response: { de: "Hilfsfrist", en: "Response target", icon: "Gauge", desc: ["Wie viele Einsätze in der Hilfsfrist erreicht werden", "How many calls reach the scene within the target time"],
        w: 3, h: 3, min: [2, 2], max: [6, 6], v: METER_V, render: (v, c) => {
            const k = kpis(c.s, c.win), on = k.resp.filter(x => x <= HILFSFRIST).length;
            return <Meter v={v} p={k.inTime} c={c} series={bucket(k.hist.map(x => x && x.arrived ? pct(x.ok, x.arrived) : null))} sub={k.resp.length ? t(`${on} von ${k.resp.length} in ≤ ${HILFSFRIST} min`, `${on} of ${k.resp.length} within ${HILFSFRIST} min`, `${on} sur ${k.resp.length} en ≤ ${HILFSFRIST} min`, `${on} de ${k.resp.length} en ≤ ${HILFSFRIST} min`) : t("noch kein Einsatz", "no call yet")} />;
        } },
    ambulances: { de: "Freie RTW", en: "Free ambulances", icon: "Resources", desc: ["Anteil der RTW, die gerade frei sind", "Share of ambulances that are free right now"],
        w: 3, h: 3, min: [2, 2], max: [6, 6], v: METER_V, render: (v, c) => {
            const o = c.s.overview, hist = kpis(c.s, c.win).hist;
            return <Meter v={v} p={pct(o.free, o.total)} c={c} series={bucket(hist.map(x => x && pct(x.total - x.onCall - x.returning, x.total)))}
                sub={t(`${o.free} von ${o.total} frei`, `${o.free} of ${o.total} free`, `${o.free} sur ${o.total} libres`, `${o.free} de ${o.total} libres`)} />;
        } },
    beds: { de: "Freie Betten", en: "Available beds", icon: "Bed", desc: ["Freie Spitalbetten in der ganzen Stadt", "Free hospital beds across the city"],
        w: 3, h: 3, min: [2, 2], max: [6, 6], v: METER_V, render: (v, c) => {
            const o = c.s.overview, hist = kpis(c.s, c.win).hist, free = Math.max(0, o.bedsTotal - o.bedsUsed);
            return <Meter v={v} p={pct(free, o.bedsTotal)} c={c} series={bucket(hist.map(x => x && 100 - pct(x.bedsUsed, x.bedsTotal)))}
                sub={tp(`${free} von ${o.bedsTotal} Betten frei`, `${free} of ${o.bedsTotal} beds free`, `${free} von ${o.bedsTotal} Zellen frei`, `${free} of ${o.bedsTotal} cells free`)} />;
        } },
    stats: { de: "Kennzahlen", en: "Key numbers", icon: "Dashboard", desc: ["Laufende Einsätze, Alarmierungen und Spitzenlast", "Active calls, dispatches and peak load at a glance"],
        w: 4, h: 3, min: [2, 2], v: [["Kacheln", "Tiles"], ["Pillen", "Pills"], ["Liste", "List"]], render: (v, c) => {
            const k = kpis(c.s, c.win);
            const rows: [string, string | number, Tone, string][] = [
                [t("Laufende Einsätze", "Active calls"), activeCalls(c.s).length, "Rose", "Dispatch"],
                [t(`Alarmierungen ${winLabel(c.win)}`, `Dispatches ${winLabel(c.win)}`, `Engagements ${winLabel(c.win)}`, `Despachos ${winLabel(c.win)}`), k.callsWin, "Teal", "Resources"],
                [t("Spitzenlast", "Peak load"), `${k.peakOnCall} / ${k.fleetMax}`, "Purple", "Gauge"]];
            if (v === 0) return <div className={styles.nTiles}>{rows.map(([l, x]) => <div key={l} className={styles.nTile}><span className={styles.nv}>{x}</span><span className={styles.lbl}>{l}</span></div>)}</div>;
            if (v === 1) return <div className={styles.pillCol}>{rows.map(([l, x, tone, ic]) => <PillTile key={l} tone={tone} icon={ic} label={l} value={x} />)}</div>;
            return <div className={styles.mWrapTight}>{rows.map(([l, x]) => <div key={l} className={styles.lrow}><span>{l}</span><b>{x}</b></div>)}</div>;
        } },
    severity: { de: "Einsätze nach Stufe", en: "Calls by severity", icon: "Statistics", desc: ["Wie sich die Einsätze auf die Stufen verteilen", "How calls split across the severity levels"],
        w: 3, h: 4, min: [2, 3], v: [["Säulen", "Columns"], ["Zeilen", "Rows"]], render: (v, c) => {
            const counts = kpis(c.s, c.win).levels, total = counts.reduce((n, x) => n + x, 0);
            if (v === 1) return <div className={styles.mWrapTight}>{LEVELS.map((l, k) => polHides(l) ? null : <CountRow key={l} label={levelName(l)} n={pct(counts[k], total)} max={100} unit="%" cls={styles["lv" + l]} pip={styles["lv" + l]} />)}</div>;
            return (
                <div className={styles.sevChart}>
                    {[5, 4, 3, 2, 1, 0].map(k => {
                        const l = LEVELS[k], share = pct(counts[k], total);
                        if (polHides(l)) return null;
                        return (
                            <div key={l} className={styles.sevCol} title={`${levelName(l)}: ${counts[k]}`}>
                                <span className={styles.sevNum}>{share}%</span>
                                <div className={styles.sevTrack}><div className={`${styles.sevBar} ${styles["lv" + l]}`} style={{ transform: `scaleY(${share / 100})` }} /></div>
                                <span className={styles.sevLbl}>{levelShort(l)}</span>
                            </div>
                        );
                    })}
                </div>
            );
        } },
    map: { de: "Einsatzkarte", en: "Live map", icon: "Map", desc: ["Live-Karte mit RTW, Spitälern und Wachen", "Live map with ambulances, hospitals and stations"],
        w: 9, h: 10, min: [4, 4], v: [["Karte", "Map"], ["Karte + Legende", "Map + legend"]], single: true, bleed: true, render: (v, c) => <>
            <KarteTab s={c.s} compact />
            {v === 1 && <div className={styles.wgLegend}>
                {["Anfahrt", "am Einsatzort", "Transport", "Rückfahrt", "frei"].map(st => (
                    <span key={st} className={`${styles.status} ${styles.legendItem}`}><span className={`${styles.dot} ${STATUS_CLASS[st]}`} />{statusText(st)}</span>
                ))}
            </div>}
        </> },
    calls: { de: "Laufende Einsätze", en: "Active calls", icon: "Calls", desc: ["Jeder laufende Einsatz mit Code und Einheit", "Every active call with its code and unit"],
        w: 6, h: 4, min: [2, 2], v: [["Liste", "List"], ["Chips", "Chips"]], render: (v, c) => {
            const cs = activeCalls(c.s);
            if (cs.length === 0) return <EmptyW title={t("Keine laufenden Einsätze", "No active calls")} text={t("Neue Einsätze erscheinen hier", "New calls show up here as they come in")} />;
            return (
                <Scrollable className={styles.wlist} vertical>
                    {v === 0 ? cs.map(x => (
                        <div key={x.key} className={styles.cRow} onClick={() => c.open("calls", x.key)}>
                            {x.code ? <LevelBadge level={x.level} code={x.code} /> : <span className={styles.dim}>–</span>}
                            <span className={styles.clip}>{x.reason || noReason()}</span>
                            <span className={styles.dim}>{x.units[0].callsign}</span>
                            <Status status={x.units[0].status} />
                        </div>
                    )) : <div className={styles.chipsWrap}>{cs.map(x => (
                        <span key={x.key} className={styles.cChip}>{x.code ? <LevelBadge level={x.level} code={x.code} /> : null}<b>{x.units[0].callsign}</b></span>
                    ))}</div>}
                </Scrollable>
            );
        } },
    trend: { de: "Alarmierungsverlauf", en: "Dispatch trend", icon: "Trend", desc: ["Alarmierungen im gewählten Zeitfenster", "Dispatches over the selected time window"],
        w: 4, h: 3, min: [2, 2], v: [["Linie", "Line"], ["Balken", "Bars"]], render: (v, c) => {
            const hist = kpis(c.s, c.win).hist, bars: (number | null)[] = [];
            for (let i = 0; i < hist.length; i += CALL_BAR) {
                const g = hist.slice(i, i + CALL_BAR).filter((x): x is Sample => x !== null);
                bars.push(g.length ? g.reduce((n, x) => n + x.calls, 0) : null);
            }
            const s = bucket(bars, true), m = Math.max(1, ...s.map(x => x ?? 0)), total = bars.reduce<number>((n, x) => n + (x ?? 0), 0);
            return <>
                <div className={styles.dBig} style={{ fontSize: `${clamp(c.h * 0.2, 16, 40)}rem` }}>{total}</div>
                {v === 0 ? <Spark series={s} color="var(--primary)" />
                    : <div className={styles.barsBox}>{s.map((x, i) => <div key={i} style={{ height: `${((x ?? 0) / m) * 100}%` }} />)}</div>}
            </>;
        } },
    hospitals: { de: "Spitäler", en: "Hospitals", icon: "Hospital", desc: ["Bettenlast und Aufnahme je Spital", "Bed load and admission status per hospital"],
        w: 3, h: 4, min: [2, 2], v: [["Zeilen", "Rows"], ["Karten", "Cards"]], render: (v, c) => {
            if (c.s.hospitals.length === 0) return <EmptyW title={tp("Kein Spital gebaut", "No hospital built", "Keine Wache mit Zellen", "No station with cells")} text="" />;
            if (v === 1) return <div className={styles.hCards}>{c.s.hospitals.map(h => {
                const p = pct(h.used, h.beds);
                return <div key={h.name} className={styles.hCard} style={{ borderColor: hospColor(p) }}><span className={styles.nv}>{p}%</span><span className={`${styles.lbl} ${styles.clip}`}>{h.name}</span></div>;
            })}</div>;
            return (
                <Scrollable className={styles.wlist} vertical>
                    {c.s.hospitals.map(h => {
                        const p = pct(h.used, h.beds);
                        return <div key={h.name} className={styles.hRow}><span className={styles.clip}>{h.name}</span><div className={styles.hbar}><PBar pos={p} color={hospColor(p)} /></div><span className={styles.num}>{p}%</span></div>;
                    })}
                </Scrollable>
            );
        } },
    alerts: { de: "Meldungen", en: "Alerts", icon: "Alert", desc: ["Kritische Einsätze, volle Spitäler, wenig freie RTW", "Critical calls, full hospitals and low availability"],
        w: 3, h: 4, min: [2, 2], v: [["Liste", "List"], ["Anzahl", "Count"]], render: (v, c) => {
            const a = alerts(c.s);
            if (v === 1) return <div className={styles.mWrap}><div className={styles.dBig} style={{ fontSize: `${bigSize(c)}rem` }}>{a.length}</div><div className={styles.lbl}>{a.filter(x => x.sev === "high").length} {t("kritisch", "critical")}</div></div>;
            if (a.length === 0) return <EmptyW title={t("Alles ruhig", "All clear")} text={t("Gerade braucht nichts deine Aufmerksamkeit", "Nothing needs your attention right now")} />;
            return (
                <Scrollable className={styles.wlist} vertical>
                    {a.map((x, i) => <div key={i} className={styles.aRow}><span className={`${styles.aDot} ${styles["sev_" + x.sev]}`} /><div className={styles.aBody}><div className={styles.aT}>{x.title}</div><div className={`${styles.aX} ${styles.clip}`}>{x.text}</div></div></div>)}
                </Scrollable>
            );
        } },
};
// POL renders the same widgets on the police snapshot; these titles change with it.
const POL_TITLE: Record<string, [string, string]> = {
    response: ["Interventionszeit", "Response target"], ambulances: ["Freie Streifen", "Free patrol cars"], beds: ["Freie Zellen", "Free cells"], hospitals: ["Zellen", "Cells"],
};
const wName = (id: string) => POL && POL_TITLE[id] ? t(...POL_TITLE[id]) : t(WIDGETS[id].de, WIDGETS[id].en);

const DEFAULT_LAYOUT: Item[] = ([["response", 0, 0, 3, 3], ["severity", 0, 3, 3, 4], ["ambulances", 0, 7, 3, 3], ["map", 3, 0, 9, 10], ["stats", 0, 10, 4, 3], ["beds", 4, 10, 4, 3],
    ["trend", 8, 10, 4, 3], ["calls", 0, 13, 6, 4], ["alerts", 6, 13, 3, 4], ["hospitals", 9, 13, 3, 4]] as const)
    .map(([type, x, y, w, h], i) => ({ id: `${type}-${i}`, type, variant: 0, x, y, w, h }));
const LAYOUT_KEY: Record<App, string> = { amb: "realisticEMS.dashLayout", pol: "realisticEMS.dashLayout.pol" }; // one layout per app
const loadLayout = (key: string): Item[] => {
    try {
        const l = JSON.parse(localStorage.getItem(key) ?? "null");
        if (Array.isArray(l) && l.every((i: Item) => WIDGETS[i.type])) return l;
    } catch { /* ignore */ }
    return DEFAULT_LAYOUT;
};

const hit = (a: Item, b: Item) => a.x < b.x + b.w && a.x + a.w > b.x && a.y < b.y + b.h && a.y + a.h > b.y;
/** Vertical compaction: the moved item keeps its cell, everything else falls to the first free row. */
const settle = (l: Item[], movedId?: string): Item[] => {
    const moved = l.find(i => i.id === movedId), placed: Item[] = moved ? [moved] : [];
    for (const i of l.filter(i => i !== moved).sort((a, b) => a.y - b.y || a.x - b.x)) {
        const it = { ...i, y: 0 };
        while (placed.some(p => hit(it, p))) it.y++;
        placed.push(it);
    }
    return l.map(i => placed.find(p => p.id === i.id)!);
};

const useDash = (app: App) => {
    const [layout, setLayout] = useState<Item[]>(() => loadLayout(LAYOUT_KEY[app]));
    const [editing, setEditing] = useState(false);
    const [creator, setCreator] = useState(false);
    const save = (l: Item[]) => { try { localStorage.setItem(LAYOUT_KEY[app], JSON.stringify(l)); } catch { /* ignore */ } };
    const put = (l: Item[]) => { setLayout(l); save(l); };
    const add = (type: string, variant: number) => {
        const d = WIDGETS[type];
        put(settle([...layout, { id: `${type}-${Date.now()}`, type, variant, x: 0, y: 999, w: d.w, h: d.h }]));
        setCreator(false);
    };
    return { layout, setLayout, save, put, add, editing, setEditing, creator, setCreator };
};
type Dash = ReturnType<typeof useDash>;

interface Drag { id: string; mode: "move" | "resize"; o: Item; dx: number; dy: number; }

const DashboardTab = ({ s, open, win, dash }: { s: State; go: (p: Page) => void; open: (k: OpK, id: string) => void; win: Win; dash: Dash }) => {
    const host = useRef<HTMLDivElement>(null), probe = useRef<HTMLDivElement>(null);
    const [hostW, setHostW] = useState(1260); // rem
    const [drag, setDrag] = useState<Drag | null>(null);
    useEffect(() => {
        const px = probe.current?.offsetWidth ?? 0, w = host.current?.offsetWidth ?? 0;
        if (px > 0 && w > 0) setHostW(Math.round((w / px) * 100));
    });
    const cw = (hostW - (COLS - 1) * GAP) / COLS;
    const geo = (it: Item) => ({ x: it.x * (cw + GAP), y: it.y * (ROW + GAP), w: it.w * cw + (it.w - 1) * GAP, h: it.h * ROW + (it.h - 1) * GAP });

    const start = (e: MouseEvent, it: Item, mode: Drag["mode"]) => {
        if (!dash.editing) return;
        e.preventDefault(); e.stopPropagation();
        const rem = (probe.current?.offsetWidth || 100) / 100, sx = e.clientX, sy = e.clientY, def = WIDGETS[it.type], mx = def.max ?? [COLS, 99];
        const mv = (ev: globalThis.MouseEvent) => {
            const dx = (ev.clientX - sx) / rem, dy = (ev.clientY - sy) / rem;
            setDrag({ id: it.id, mode, o: it, dx, dy });
            dash.setLayout(l => settle(l.map(i => i.id !== it.id ? i : mode === "move"
                ? { ...i, x: clamp(Math.round(dx / (cw + GAP)) + it.x, 0, COLS - it.w), y: Math.max(0, Math.round(dy / (ROW + GAP)) + it.y) }
                : { ...i, w: clamp(Math.round(dx / (cw + GAP)) + it.w, def.min[0], Math.min(COLS - it.x, mx[0])), h: clamp(Math.round(dy / (ROW + GAP)) + it.h, def.min[1], mx[1]) }), it.id));
        };
        const up = () => {
            document.removeEventListener("mousemove", mv); document.removeEventListener("mouseup", up);
            setDrag(null); dash.setLayout(l => { const n = settle(l, it.id); dash.save(n); return n; });
        };
        document.addEventListener("mousemove", mv); document.addEventListener("mouseup", up);
    };
    const cycle = (it: Item) => dash.put(dash.layout.map(i => i.id === it.id ? { ...i, variant: (i.variant + 1) % WIDGETS[it.type].v.length } : i));
    const remove = (it: Item) => dash.put(settle(dash.layout.filter(i => i.id !== it.id)));
    const stop = (e: MouseEvent) => e.stopPropagation();
    const height = Math.max(0, ...dash.layout.map(i => i.y + i.h)) * (ROW + GAP);

    return (
        <div>
            <div ref={probe} style={{ width: "100rem", height: 0 }} />
            {dash.editing && <div className={styles.ndHint}>{t("Kopfzeile ziehen = verschieben · Ecke ziehen = Grösse · ◐ = Stil · ✕ = entfernen",
                "Drag a header to move · drag the corner to resize · ◐ cycles the style · ✕ removes")}</div>}
            <div ref={host} className={`${styles.ndHost} ${dash.editing ? styles.editing : ""}`} style={{ height: `${height}rem` }}>
                {dash.layout.map(it => {
                    const def = WIDGETS[it.type], dragging = drag?.id === it.id;
                    let g = geo(it);
                    if (dragging) { // follow the mouse; the grid cell snaps in on release
                        const o = geo(drag.o);
                        g = drag.mode === "move" ? { ...o, x: o.x + drag.dx, y: o.y + drag.dy } : { ...o, w: Math.max(60, o.w + drag.dx), h: Math.max(60, o.h + drag.dy) };
                    }
                    const head = !def.bleed || dash.editing;
                    const ctx: WCtx = { s, win, it, open, w: def.bleed ? g.w : g.w - 32, h: def.bleed ? g.h : g.h - 24 - 30 };
                    return (
                        <section key={it.id} className={`${styles.wg} ${def.bleed ? styles.wgBleed : ""} ${dragging ? styles.wgDragging : ""}`}
                            style={{ left: `${g.x}rem`, top: `${g.y}rem`, width: `${g.w}rem`, height: `${g.h}rem` }}>
                            {head && <div className={styles.wgHead} onMouseDown={e => start(e, it, "move")}>
                                <span className={styles.wgIcon}><NavIcon id={def.icon} /></span>
                                {it.w > 2 && <h2>{wName(it.type)}</h2>}
                                {dash.editing && <span className={styles.wgTools}>
                                    <button className={styles.wgBtn} onMouseDown={stop} onClick={() => cycle(it)}>◐ {t(...def.v[it.variant % def.v.length])}</button>
                                    <button className={styles.wgBtn} onMouseDown={stop} onClick={() => remove(it)} title={t("Entfernen", "Remove")}>✕</button>
                                </span>}
                            </div>}
                            <div className={styles.wgBody}>{def.render(it.variant % def.v.length, ctx)}</div>
                            {dash.editing && <div className={styles.wgResize} onMouseDown={e => start(e, it, "resize")} />}
                        </section>
                    );
                })}
            </div>
        </div>
    );
};

/** Edit / Add split button with reset and done, top right on the dashboard. */
const DashTools = ({ dash }: { dash: Dash }) => (
    <div className={styles.dashTools}>
        {dash.editing && <button className={styles.dRound} title={t("Layout zurücksetzen", "Reset layout")} onClick={() => dash.put(DEFAULT_LAYOUT)}><NavIcon id="Reset" /></button>}
        <button className={`${styles.dEdit} ${dash.editing ? styles.dEditOn : ""}`} onClick={() => dash.editing ? dash.setCreator(true) : dash.setEditing(true)}>
            <NavIcon id={dash.editing ? "Plus" : "Pen"} /><b>{dash.editing ? t("Hinzufügen", "Add") : t("Bearbeiten", "Edit")}</b>
        </button>
        {dash.editing && <button className={styles.dRound} title={t("Fertig", "Done")} onClick={() => { dash.setEditing(false); dash.setCreator(false); }}><NavIcon id="Close" /></button>}
    </div>
);

/** "Create my widget": pick a category, then a style in a carousel rendered from the real widget. */
const Creator = ({ dash, s, win }: { dash: Dash; s: State | null; win: Win }) => {
    const [k, setK] = useState<string | null>(null);
    const [cur, setCur] = useState(0);
    const [all, setAll] = useState(false); // "Show all": every style side by side instead of the carousel
    const swipe = useRef<number | null>(null), swiped = useRef(false);
    const back = <button className={styles.crBack} onClick={() => k ? setK(null) : dash.setCreator(false)}><NavIcon id="Back" /></button>;
    if (!k) return (
        <div className={styles.creator}>
            {back}
            <h2>{t("Widget erstellen", "Create My Widget")}</h2>
            <p>{t("Wähle zuerst eine Kategorie", "Start by choosing a category")}</p>
            <div className={styles.crGrid}>
                {Object.keys(WIDGETS).map((id, i) => {
                    const w = WIDGETS[id], taken = !!w.single && dash.layout.some(x => x.type === id);
                    return (
                        <button key={id} className={`${styles.crTile} ${styles["crTone" + (i % 6)]}`} disabled={taken} onClick={() => { setK(id); setCur(0); setAll(false); }}>
                            <NavIcon id={w.icon} /><b>{wName(id)}</b><span>{taken ? t("Schon auf deinem Dashboard", "Already on your dashboard") : t(...w.desc)}</span>
                        </button>
                    );
                })}
            </div>
        </div>
    );
    const w = WIDGETS[k];
    // Default grid size at a 90 rem column, scaled into the 640 × 320 hero (300 × 190 per tile in "Show all").
    const pw = w.w * 90 + (w.w - 1) * GAP, ph = w.h * ROW + (w.h - 1) * GAP, f = Math.min(1, (all ? 300 : 640) / pw, (all ? 190 : 320) / ph);
    const go1 = (i: number) => setCur(clamp(i, 0, w.v.length - 1));
    const bw = pw * f, bh = ph * f, it: Item = { id: "preview", type: k, variant: 0, x: 0, y: 0, w: w.w, h: w.h };
    return (
        <div className={styles.creator}>
            {back}
            <h2>{t("Stil wählen", "Choose a style")}</h2>
            <p>{wName(k)}</p>
            <div className={`${styles.carRow} ${all ? styles.carAll : ""}`}
                onMouseDown={e => { swipe.current = e.clientX; }}
                onMouseUp={e => { // drag sideways to move between styles
                    if (swipe.current === null || all) return;
                    const dx = e.clientX - swipe.current; swipe.current = null;
                    if (Math.abs(dx) > 40) { swiped.current = true; go1(cur + (dx < 0 ? 1 : -1)); setTimeout(() => { swiped.current = false; }, 0); }
                }}
                onMouseLeave={() => { swipe.current = null; }}>
                {!all && <button className={styles.carNav} disabled={cur === 0} onClick={() => go1(cur - 1)}><NavIcon id="Prev" /></button>}
                {w.v.map((name, i) => (
                    <div key={i} className={`${styles.cItem} ${i === cur ? styles.cItemCur : Math.abs(i - cur) === 1 ? styles.cItemNear : ""}`} onClick={() => { if (!swiped.current) i === cur || all ? dash.add(k, i) : setCur(i); }}>
                        <div className={styles.cPrev}>
                            <div className={`${styles.pv} ${w.bleed ? styles.wgBleed : ""}`} style={{ width: `${bw}rem`, height: `${bh}rem` }}>
                                {!w.bleed && <div className={styles.wgHead}><span className={styles.wgIcon}><NavIcon id={w.icon} /></span><h2>{wName(k)}</h2></div>}
                                <div className={styles.wgBody}>
                                    {w.bleed || !s ? <div className={styles.mapPrev}><NavIcon id={w.icon} /><b>{wName(k)}</b></div>
                                        : w.render(i, { s, win, open: () => { /* preview */ }, it: { ...it, variant: i }, w: bw - 32, h: bh - 54 })}
                                </div>
                            </div>
                        </div>
                        {(i === cur || all) && <span className={styles.cName}>{t(...name)}</span>}
                    </div>
                ))}
                {!all && <button className={styles.carNav} disabled={cur === w.v.length - 1} onClick={() => go1(cur + 1)}><NavIcon id="Next" /></button>}
            </div>
            <div className={styles.carBar}>
                <span />
                {!all ? <div className={styles.dots}>{w.v.map((_, i) => <i key={i} className={i === cur ? styles.dotOn : ""} />)}</div> : <span />}
                <button className={styles.link} onClick={() => setAll(!all)}>{all ? t("Weniger zeigen", "Show less") : t("Alle zeigen", "Show all")}</button>
            </div>
            {!all && <button className={styles.crAdd} onClick={() => dash.add(k, cur)}><NavIcon id="Plus" /><span>{t("Diesen Stil hinzufügen", "Add this style")}</span></button>}
        </div>
    );
};

// ---- Shared two-pane atoms (Operations + Settings, dashboard-preview/index.html) ----

const PrefSec = ({ head, children }: { head: string; children: ReactNode }) => (
    <div className={styles.prefSec}><div className={styles.prefHead}>{head}</div>{children}</div>
);
const ValRow = ({ l, children }: { l: string; children: ReactNode }) => (
    <div className={styles.pref}><div className={styles.prefText}><div className={styles.settingLabel}>{l}</div></div><span className={styles.prefVal}>{children}</span></div>
);
const LinkRow = ({ title, sub, right, onClick }: { title: string; sub?: string; right?: ReactNode; onClick: () => void }) => (
    <button className={`${styles.pref} ${styles.prefLink}`} onClick={onClick}>
        <div className={styles.prefText}><div className={styles.settingLabel}>{title}</div>{sub && <div className={styles.settingDesc}>{sub}</div>}</div>
        {right && <span className={styles.prefVal}>{right}</span>}
        <span className={styles.chev}>›</span>
    </button>
);
const PrefInfo = ({ children }: { children: ReactNode }) => <div className={styles.prefInfo}><NavIcon id="Info" /><span>{children}</span></div>;
const Dim = () => <span className={styles.dim}>–</span>;

/** Text with a pen; the pen swaps it for a field. Enter / leaving the field saves, Escape cancels. big = page title. */
const PenEdit = ({ text, onSave, max = 14, big }: { text: string; onSave: (v: string) => void; max?: number; big?: boolean }) => {
    const [edit, setEdit] = useState(false);
    const [v, setV] = useState(text);
    const cancelled = useRef(false);
    const done = () => { if (!cancelled.current && v.trim() && v.trim() !== text) onSave(v.trim()); cancelled.current = false; setEdit(false); };
    const start = () => { setV(text); cancelled.current = false; setEdit(true); };
    if (edit) return <input className={big ? styles.titleInp : styles.inl} autoFocus value={v} maxLength={max} onChange={e => setV(e.target.value)} onBlur={done}
        onKeyDown={e => { if (e.key === "Enter") done(); else if (e.key === "Escape") { cancelled.current = true; setEdit(false); } }} />;
    const pen = <button className={`${styles.penBtn} ${big ? "" : styles.penSm}`} title={t("Umbenennen", "Rename")} onClick={start}><NavIcon id="Pen" /></button>;
    return big ? <><span className={styles.tName}>{text}</span>{pen}</> : <span className={styles.inlRow}><span className={styles.inlText}>{text}</span>{pen}</span>;
};

/** Ring-free summary card: big %, wave bar, three small stat tiles. */
const OpCard = ({ p, color, label, tiles }: { p: number; color: string; label: string; tiles: [number | string, string][] }) => (
    <div className={styles.opCard}>
        <div className={styles.opCardTop}><span className={styles.opBig}>{p}%</span><span className={styles.lbl}>{label}</span><div className={styles.opBar}><PBar pos={p} color={color} /></div></div>
        <div className={styles.opStats}>{tiles.map(([n, l]) => <div key={l}><b>{n}</b><span>{l}</span></div>)}</div>
    </div>
);

/** Two-pane frame: list pane left, detail pane right, each scrolling on its own. */
const TwoPane = ({ left, right, rightKey }: { left: ReactNode; right: ReactNode; rightKey: string }) => (
    <div className={styles.sx}>
        <Scrollable className={styles.sxL} vertical>{left}<div style={{ height: "140rem" }} /></Scrollable>
        <Scrollable key={rightKey} className={styles.sxR} vertical><div className={styles.sxRIn}>{right}</div><div style={{ height: "140rem" }} /></Scrollable>
    </div>
);

const SearchField = ({ value, onChange, placeholder }: { value: string; onChange: (v: string) => void; placeholder: string }) => (
    <label className={styles.sxSearch}><NavIcon id="Search" /><input value={value} placeholder={placeholder} onChange={e => onChange(e.target.value)} /></label>
);

// ---- Operations: calls, units and places in one two-pane page, with cross-links ----

type OpK = "calls" | "units" | "places";
interface OpSel { k: OpK; sel: Record<OpK, string | null>; }
type UnitKind = "rtw" | "nef" | "police" | "fire";
interface OpUnit { callsign: string; status: string; station: string; kind: UnitKind; code: string; level: string; reason: string; callNo: string; address: string; destination: string; units: string; call: number; id: number; ver: number; }
const unitKey = (u: { id: number; ver: number }) => `${u.id}:${u.ver}`;
const allUnits = (s: State): OpUnit[] => [
    ...s.vehicles.map(v => ({ ...v, kind: (POL ? "police" : v.nef ? "nef" : "rtw") as UnitKind })),
    ...s.police.map(p => ({ ...p, kind: "police" as UnitKind, code: p.code ?? "", level: p.level ?? "", reason: p.reason ?? "", destination: "", units: "" })),
    ...(s.fire ?? []).map(f => ({ ...f, kind: "fire" as UnitKind, code: f.code ?? "", level: f.level ?? "", reason: f.reason ?? "", destination: "", units: "" })),
];
const KIND_ICON: Record<UnitKind, string> = { rtw: "Resources", nef: "Hospital", police: "Shield", fire: "Fire" };
const KIND_NAME: Record<UnitKind, [string, string]> = { rtw: ["Rettungswagen", "Ambulance"], nef: ["Notarzt", "Doctor"], police: ["Polizei", "Police"], fire: ["Feuerwehr", "Fire"] };
const KIND_GROUP: Record<UnitKind, string> = { rtw: "EMS", nef: "EMS", police: "Police", fire: "Fire" };
const kindPrefix = (k: UnitKind) => k === "rtw" ? t("RTW", "AMB") : k === "nef" ? t("NEF", "DOC") : k === "police" ? "POL" : t("LF", "Engine");
// Icon disc colours: level for calls, status for units, free capacity for places (text colour second).
const LEVEL_TONE: Record<string, [string, string]> = { E: ["#b3122b", "#fff"], D: ["#e8473e", "#fff"], C: ["#f08a24", "#14171a"], B: ["#e8c53a", "#14171a"], A: ["#4fae6a", "#14171a"], O: ["#8c949c", "#14171a"] };
const STATUS_TONE: Record<string, [string, string]> = {
    "verletzt": ["#b3122b", "#fff"],
    "frei": ["#4fae6a", "#14171a"], "alarmiert": ["#f08a24", "#14171a"], "Anfahrt": ["#f08a24", "#14171a"], "am Einsatzort": ["#e8473e", "#fff"],
    "Transport": ["#4a8fe0", "#fff"], "Rückfahrt": ["#8c949c", "#14171a"], "Streife": ["#8a7cf0", "#fff"],
};
const capTone = (p: number, full: boolean): [string, string] => full ? ["#e8473e", "#fff"] : p >= 50 ? ["#4fae6a", "#14171a"] : p >= 20 ? ["#f08a24", "#14171a"] : ["#e8473e", "#fff"];
const Disc = ({ tone, children }: { tone?: [string, string]; children: ReactNode }) => (
    <i className={styles.sxIc} style={tone ? { backgroundColor: tone[0], color: tone[1] } : undefined}>{children}</i>
);

const OP_GROUPS: Record<OpK, [string, string][]> = {
    calls: [["Kritisch", "Critical"], ["Dringend", "Urgent"], ["Routine", "Routine"]],
    units: [["Im Einsatz", "On call"], ["Rückfahrt", "Returning"], ["Frei", "Free"]],
    places: [["Rettungsdienst", "EMS"], ["Polizei", "Police"], ["Feuerwehr", "Fire"], ["Spitäler", "Hospitals"]],
};
const opGroups = (k: OpK): [string, string][] => POL && k === "places" ? [["Rettungsdienst", "EMS"], ["Polizei", "Police"], ["Feuerwehr", "Fire"], ["Zellen", "Cells"]] : OP_GROUPS[k];
const OP_TABS: [OpK, string, string][] = [["calls", "Einsätze", "Calls"], ["units", "Einheiten", "Units"], ["places", "Orte", "Places"]];
interface OpItem { id: string; g: number; ic: ReactNode; t: string; s: string; }

const opItems = (s: State, k: OpK): OpItem[] => {
    if (k === "calls") return activeCalls(s).map(c => ({
        id: c.key, g: c.level === "E" || c.level === "D" ? 0 : c.level === "C" || c.level === "B" ? 1 : 2,
        ic: <Disc tone={LEVEL_TONE[c.level]}><b>{levelShort(c.level)}</b></Disc>,
        t: c.reason || noReason(), s: [c.callNo, c.address].filter(x => x).join(" · "),
    }));
    if (k === "units") return allUnits(s).map(u => ({
        id: unitKey(u), g: isActive(u) ? 0 : u.status === "Rückfahrt" ? 1 : 2,
        ic: <Disc tone={STATUS_TONE[u.status] ?? ["#8c949c", "#14171a"]}><NavIcon id={KIND_ICON[u.kind]} /></Disc>,
        t: u.callsign, s: `${statusText(u.status)} · ${u.reason || u.station}`,
    }));
    return [
        ...s.stations.map(st => ({
            id: `st:${st.kind}:${st.id}`, g: ["EMS", "Police", "Fire"].indexOf(KIND_GROUP[st.kind]),
            ic: <Disc tone={capTone(pct(st.free, st.total), false)}><NavIcon id={KIND_ICON[st.kind]} /></Disc>,
            t: st.name, s: t(`${st.free} von ${st.total} verfügbar · ${KIND_NAME[st.kind][0]}`, `${st.free} of ${st.total} available · ${KIND_NAME[st.kind][1]}`, `${st.free} sur ${st.total} disponibles · ${t(...KIND_NAME[st.kind])}`, `${st.free} de ${st.total} disponibles · ${t(...KIND_NAME[st.kind])}`),
        })),
        ...s.hospitals.map(h => ({
            id: `ho:${h.id}`, g: 3, ic: <Disc tone={capTone(100 - pct(h.used, h.beds), !h.accepts)}><NavIcon id={POL ? "Shield" : "Hospital"} /></Disc>,
            t: h.name, s: tp(`${h.used} von ${h.beds} Betten belegt`, `${h.used} of ${h.beds} beds used`, `${h.used} von ${h.beds} Zellen belegt`, `${h.used} of ${h.beds} cells used`),
        })),
    ];
};

const OpLegend = ({ k }: { k: OpK }) => (
    <div className={styles.opLegend}>
        {k === "calls" ? LEVELS.filter(l => !polHides(l)).map(l => <span key={l}><i style={{ backgroundColor: LEVEL_TONE[l][0] }} />{levelName(l)}</span>)
            : k === "units" ? ["Anfahrt", "am Einsatzort", "Transport", "Rückfahrt", "frei", "Streife"].map(st => <span key={st}><i style={{ backgroundColor: STATUS_TONE[st][0] }} />{statusText(st)}</span>)
            : ([["#4fae6a", "viel frei", "plenty free"], ["#f08a24", "wird knapp", "getting full"], ["#e8473e", "nichts frei / voll", "none free / full"]] as const).map(([c, de, en]) => <span key={c}><i style={{ backgroundColor: c }} />{t(de, en)}</span>)}
    </div>
);

const OperationsPage = ({ s, op, setOp }: { s: State; op: OpSel; setOp: (o: OpSel) => void }) => {
    const [q, setQ] = useState("");
    const query = q.trim().toLowerCase();
    const filtered = (k: OpK) => opItems(s, k).filter(i => !query || `${i.t} ${i.s}`.toLowerCase().includes(query));
    const items = filtered(op.k);
    const selId = items.some(i => i.id === op.sel[op.k]) ? op.sel[op.k] : items[0]?.id ?? null;
    const open = (k: OpK, id: string) => { setQ(""); setOp({ k, sel: { ...op.sel, [k]: id } }); };
    const units = allUnits(s);
    const placeOfStation = (name: string, kind?: UnitKind) => s.stations.find(st => st.name === name && (!kind || st.kind === kind)) ?? s.stations.find(st => st.name === name);
    const hospital = (name: string) => s.hospitals.find(h => h.name === name);
    const rename = (e: { id: number; ver: number }, name: string) => trigger("realisticEMS", "renameEntity", e.id, e.ver, name);

    const left = <>
        <SearchField value={q} onChange={setQ} placeholder={t("Einsätze, Einheiten, Orte suchen", "Search calls, units, places")} />
        <div className={`${styles.seg} ${styles.opSeg}`}>
            {OP_TABS.map(([k, de, en]) => (
                <button key={k} className={`${styles.segBtn} ${k === op.k ? styles.segOn : ""}`} onClick={() => setOp({ ...op, k })}>{t(de, en)}<i className={styles.opCnt}>{opItems(s, k).length}</i></button>
            ))}
        </div>
        <OpLegend k={op.k} />
        {items.length === 0
            ? <div className={styles.emptyBox}><EmptyW title={query ? t("Nichts gefunden", "Nothing found") : op.k === "calls" ? t("Keine laufenden Einsätze", "No active calls") : t("Hier ist nichts", "Nothing here")}
                text={query ? t("Versuch ein anderes Wort", "Try a different word") : t("Neue Einsätze erscheinen hier", "New calls show up here as they come in")} /></div>
            : opGroups(op.k).map(([de, en], g) => {
                const gi = items.filter(i => i.g === g);
                return gi.length === 0 ? null : (
                    <div key={g} className={styles.sxGroup}>
                        <div className={styles.sxGHead}>{t(de, en)}</div>
                        {gi.map(i => (
                            <button key={i.id} className={`${styles.sxItem} ${i.id === selId ? styles.sxItemOn : ""}`} onClick={() => setOp({ ...op, sel: { ...op.sel, [op.k]: i.id } })}>
                                {i.ic}<span className={styles.sxItemText}><b>{i.t}</b><small>{i.s}</small></span>
                            </button>
                        ))}
                    </div>
                );
            })}
    </>;

    const nothing = <>
        <h1 className={styles.sxTitle}>{t(...(OP_TABS.find(x => x[0] === op.k)!.slice(1) as [string, string]))}</h1>
        <div className={styles.emptyBox}><EmptyW title={t("Nichts ausgewählt", "Nothing selected")} text={t("Wähle links einen Eintrag", "Pick an item on the left to see its details")} /></div>
    </>;

    const destRow = (name: string, sub: string) => {
        const h = hospital(name);
        return h ? <LinkRow title={name} sub={sub} onClick={() => open("places", `ho:${h.id}`)} /> : <ValRow l={t("Ziel", "Destination")}>{name || <Dim />}</ValRow>;
    };

    let right: ReactNode = nothing;
    if (selId && op.k === "calls") {
        const c = activeCalls(s).find(x => x.key === selId);
        if (c) right = <>
            <h1 className={styles.sxTitle}>{c.reason || noReason()}</h1>
            <PrefSec head={t("Einsatz", "Call")}>
                <ValRow l={t("Einsatz-Nr.", "Call number")}>{c.callNo || <Dim />}</ValRow>
                <ValRow l={t("Priorität", "Priority")}>{c.code ? <><LevelBadge level={c.level} code={c.code} /> {levelName(c.level)}</> : <Dim />}</ValRow>
                <ValRow l={t("Adresse", "Address")}>{c.address || <Dim />}</ValRow>
                {POL && c.phase && <ValRow l={t("Lage", "Situation")}>{c.phase}</ValRow>}
                {POL && c.need && <ValRow l={t("Benötigte Mittel", "Units needed")}>{c.need}</ValRow>}
                {POL && c.changed && <ValRow l={t("Hinweis", "Note")}>{t("Priorität auf der Anfahrt geändert", "Priority changed on the way")}</ValRow>}
                {c.destination ? destRow(c.destination, t("Spital", "Hospital")) : !POL && <ValRow l={t("Ziel", "Destination")}><Dim /></ValRow>}
            </PrefSec>
            <PrefSec head={`${t("Einheiten", "Units")} · ${c.units.length}`}>
                {c.units.map(u => <LinkRow key={unitKey(u)} title={u.callsign} sub={u.station} right={<Status status={u.status} />} onClick={() => open("units", unitKey(u))} />)}
            </PrefSec>
        </>;
    } else if (selId && op.k === "units") {
        const u = units.find(x => unitKey(x) === selId);
        if (u) {
            const st = placeOfStation(u.station, u.kind), call = u.call ? activeCalls(s).find(c => c.key === String(u.call)) : undefined;
            right = <>
                <h1 className={styles.sxTitle}><span className={styles.tName}>{u.callsign}</span></h1>
                <PrefSec head={t("Einheit", "Unit")}>
                    <ValRow l={t("Funkrufname", "Call sign")}><PenEdit text={u.callsign} onSave={v => rename(u, v)} /></ValRow>
                    <ValRow l={t("Status", "Status")}><Status status={u.status} /></ValRow>
                    <ValRow l={t("Typ", "Type")}>{t(...KIND_NAME[u.kind])}</ValRow>
                    {st ? <LinkRow title={u.station} sub={t("Wache", "Depot")} onClick={() => open("places", `st:${st.kind}:${st.id}`)} /> : <ValRow l={t("Wache", "Depot")}>{u.station}</ValRow>}
                    <LinkRow title={t("Im Spiel zeigen", "Show in game")} sub={t("Kamera folgt dem Fahrzeug", "The camera follows the vehicle")} onClick={() => jumpTo(u)} />
                </PrefSec>
                <PrefSec head={t("Auftrag", "Assignment")}>
                    {call ? <LinkRow title={call.reason || noReason()} sub={[call.callNo, call.address].filter(x => x).join(" · ")}
                        right={call.code ? <LevelBadge level={call.level} code={call.code} /> : undefined} onClick={() => open("calls", call.key)} />
                        : <ValRow l={t("Aktueller Einsatz", "Current call")}><span className={styles.dim}>{t("Keiner · verfügbar", "None · available")}</span></ValRow>}
                    {u.units && <ValRow l={t("Benötigte Mittel", "Units needed")}>{u.units}</ValRow>}
                    {u.destination && destRow(u.destination, t("Transportziel", "Transport destination"))}
                </PrefSec>
            </>;
        }
    } else if (selId && op.k === "places" && selId.startsWith("st:")) {
        const [, kind, id] = selId.split(":"), st = s.stations.find(x => x.kind === kind && String(x.id) === id);
        if (st) {
            const here = units.filter(u => u.station === st.name && u.kind === st.kind), p = pct(st.free, st.total), num = /^\d+$/.test(st.sign) ? Number(st.sign) : 0;
            const sign = (v: string) => trigger("realisticEMS", "setStationSign", st.id, st.ver, v);
            right = <>
                <h1 className={styles.sxTitle}><PenEdit big text={st.name} max={28} onSave={v => rename(st, v)} /></h1>
                <PrefSec head={`${t("Verfügbarkeit", "Availability")} · ${t(...KIND_NAME[st.kind])}`}>
                    <OpCard p={p} color={availColor(p)} label={t(`frei · ${KIND_NAME[st.kind][0]}`, `free · ${KIND_NAME[st.kind][1]}`, `libre · ${t(...KIND_NAME[st.kind])}`, `libre · ${t(...KIND_NAME[st.kind])}`)}
                        tiles={[[st.free, t("Verfügbar", "Available")], [st.onCall, t("Im Einsatz", "On call")], [st.total, t("Gesamt", "Total")]]} />
                </PrefSec>
                <PrefSec head={t("Kennung", "Identity")}>
                    <ValRow l={t("Funkrufpräfix", "Call-sign prefix")}>{kindPrefix(st.kind)}</ValRow>
                    <ValRow l={t("Wachenkennung (1–10 Zeichen)", "Station call sign (1–10 characters)")}>
                        <PenEdit text={st.sign || "–"} max={10} onSave={sign} />
                        <button className={styles.chip} title={t("Kennung aus Ortsnamen erzeugen", "Generate from place name")}
                            onClick={() => trigger("realisticEMS", "generateStationSign", st.id, st.ver)}>{t("Erzeugen", "Generate")}</button>
                        <button className={styles.chip} title={t("Alle Wachen neu benennen (überschreibt eigene Kennungen)", "Rename all stations (overwrites your own call signs)")}
                            onClick={() => trigger("realisticEMS", "renameAllStations")}>{t("Alle", "All")}</button>
                    </ValRow>
                    <ValRow l={t("Wachennummer", "Station number")}>
                        <span className={styles.stepper}>
                            <button className={styles.chip} disabled={num <= 1} onClick={() => sign(String(num - 1))}>−</button>
                            <span className={styles.stepValue}>{num || "–"}</span>
                            <button className={styles.chip} disabled={num >= 9999} onClick={() => sign(String(num + 1))}>+</button>
                        </span>
                    </ValRow>
                    <ValRow l={t("Nächste Einheit heisst", "Next unit gets")}>{`${kindPrefix(st.kind)} ${st.sign.replace(/^(PD|AMB|RTW|FIRE|HLF)-?(?=.)/, "") || "?"}-${String(here.length + 1).padStart(2, "0")}`}</ValRow>
                </PrefSec>
                <PrefSec head={`${t("Hier stationiert", "Units based here")} · ${here.length}`}>
                    {here.length === 0 ? <ValRow l={t("Einheiten", "Units")}><span className={styles.dim}>{t("Noch keine", "None tracked yet")}</span></ValRow> : here.map(u => (
                        <div key={unitKey(u)} className={styles.pref}>
                            <div className={styles.prefText}><div className={styles.settingLabel}><PenEdit text={u.callsign} onSave={v => rename(u, v)} /></div><div className={styles.settingDesc}>{u.reason || t("Verfügbar", "Available")}</div></div>
                            <Status status={u.status} />
                            <button className={styles.goBtn} title={t("Einheit öffnen", "Open unit")} onClick={() => open("units", unitKey(u))}>›</button>
                        </div>
                    ))}
                </PrefSec>
            </>;
        }
    } else if (selId && op.k === "places") {
        const h = s.hospitals.find(x => `ho:${x.id}` === selId);
        if (h) {
            const p = pct(h.used, h.beds), inc = units.filter(u => u.destination === h.name);
            right = <>
                <h1 className={styles.sxTitle}><PenEdit big text={h.name} max={28} onSave={v => rename(h, v)} /></h1>
                <PrefSec head={tp("Betten", "Beds", "Zellen", "Cells")}>
                    <OpCard p={p} color={hospColor(p)} label={h.accepts ? t("nimmt auf", "admitting") : t("voll", "full")}
                        tiles={[[h.used, t("Belegt", "Used")], [Math.max(0, h.beds - h.used), t("Frei", "Free")], [h.beds, t("Gesamt", "Total")]]} />
                </PrefSec>
                {!POL && <PrefSec head={`${t("Ankommende Patienten", "Incoming patients")} · ${inc.length}`}>
                    {inc.length === 0 ? <ValRow l={t("Patienten", "Patients")}><span className={styles.dim}>{t("Keiner unterwegs", "None on the way")}</span></ValRow>
                        : inc.map(u => <LinkRow key={unitKey(u)} title={u.callsign} sub={u.reason} right={<Status status={u.status} />} onClick={() => open("units", unitKey(u))} />)}
                </PrefSec>}
            </>;
        }
    }
    return <TwoPane left={left} right={right} rightKey={`${op.k}/${selId}`} />;
};

// ---- Settings: tablet two-pane, same options as Options › Mods (written back via DispatchUISystem.SetSetting) ----

interface SettingItem { name: string; label: string; desc: string; bool: boolean; value: number; min: number; max: number; step: number; }
const settings$ = bindValue<SettingItem[]>("realisticEMS", "settings", []);
const SX_KEYS = ["Dispatch", "Doctor", "Driving", "Display", "Naming", "Debug"] as const;
type SxKey = typeof SX_KEYS[number];
const SX_CATS: Record<SxKey, { de: string; en: string; subDe: string; subEn: string; icon: string }> = {
    Dispatch: { de: "Disposition", en: "Dispatch", subDe: "Spitäler, Wachen, Betten", subEn: "Hospitals, depots, beds", icon: "Dispatch" },
    Doctor: { de: "Notarzt & Versorgung", en: "Doctor & care", subDe: "Notarzt, Versorgungszeit", subEn: "Doctor unit, treatment time", icon: "Hospital" },
    Driving: { de: "Fahrverhalten", en: "Driving", subDe: "Parken, Verkehr, Sirenen", subEn: "Parking, traffic, sirens", icon: "Resources" },
    Display: { de: "Anzeige", en: "Display", subDe: "Erscheinungsbild, Funkrufnamen", subEn: "Appearance, unit names", icon: "Dashboard" },
    Naming: { de: "Funkkennungen", en: "Callsigns", subDe: "Regeln für Wachennamen", subEn: "Station naming rules", icon: "Pen" },
    Debug: { de: "Debug", en: "Debug", subDe: "Testwerkzeuge", subEn: "Test tools", icon: "Cog" },
};
const SX_GROUPS: SxKey[][] = [["Dispatch", "Doctor"], ["Driving", "Display", "Naming"], ["Debug"]];
const SX_SECTIONS: Record<Exclude<SxKey, "Debug" | "Naming">, [string, string, string[]][]> = {
    Dispatch: [["Spitäler", "Hospitals", ["RejectFullHospitals", "BedCapacityPercent"]], ["Wachen", "Depots", ["AvailableOnlyAtDepot", "OnlyDepotsDispatch", "DepotAmbulances"]]],
    Doctor: [["Notarzt", "Doctor unit", ["EnableNef", "NefPerHospital", "NefMaxWaitMinutes"]], ["Versorgung", "Treatment", ["OnSceneMinutes"]]],
    Driving: [["Parken", "Parking", ["ParkOnSidewalk", "ParkAtCrossing"]],
        ["Verkehr", "Traffic", ["PushBlockers", "EmergencyLaneChange", "ClearRedLight", "ClearRedLightMaxCars", "EmergencyCorridor", "OncomingOvertake", "CarsPullIntoParking", "SirenOnlyWhenNeeded"]]],
    Display: [["Sprache", "Language", ["Language"]], ["Erscheinungsbild", "Appearance", ["ShowUnitNames"]]],
};

// Accent palettes live in ems-panel.module.scss (.t_<id>); purple is the preview's default. `color` = swatch.
const THEMES = [
    { id: "purple", de: "Violett", en: "Purple", color: "#6750a4" },
    { id: "blue", de: "Blau", en: "Blue", color: "#415f91" },
    { id: "red", de: "Rot", en: "Red", color: "#b42318" },
    { id: "green", de: "Grün", en: "Green", color: "#386a20" },
    { id: "teal", de: "Türkis", en: "Teal", color: "#006a6a" },
    { id: "amber", de: "Bernstein", en: "Amber", color: "#8c5000" },
] as const;
type ThemeId = typeof THEMES[number]["id"];

// Setting.Language (ModLanguage in I18n.cs), by index; 0 = follow the game.
const LANG_NAMES = ["Game", "English", "Deutsch", "Français", "Español"];
const SettingRow = ({ it }: { it: SettingItem }) => {
    const { translate } = useLocalization();
    const set = (v: number) => trigger("realisticEMS", "setSetting", it.name, v);
    const desc = translate(it.desc) ?? "";
    return (
        <div className={styles.pref}>
            <div className={styles.prefText}><div className={styles.settingLabel}>{translate(it.label) ?? it.name}</div>{desc && <div className={styles.settingDesc}>{desc}</div>}</div>
            {it.name === "Language" ? <span className={styles.seg}>{LANG_NAMES.map((n, i) =>
                <button key={n} className={`${styles.segBtn} ${it.value === i ? styles.segOn : ""}`} onClick={() => set(i)}>{i ? n : t("Spiel", "Game")}</button>)}</span>
                : it.bool ? <button className={`${styles.sw} ${it.value ? styles.swOn : ""}`} onClick={() => set(it.value ? 0 : 1)}><span /></button>
                : <span className={styles.stepper}>
                    <button className={styles.stepBtn} onClick={() => set(it.value - it.step)} disabled={it.value <= it.min}>−</button>
                    <span className={styles.stepValue}>{it.value}</span>
                    <button className={styles.stepBtn} onClick={() => set(it.value + it.step)} disabled={it.value >= it.max}>+</button>
                </span>}
        </div>
    );
};

// ---- Callsigns: Scratch-style block builder for station naming rules (UnitNamingSystem.Apply evaluates them) ----

interface NameRule { rule: string; type: string; preview: string; }
const naming$ = bindValue<NameRule[]>("realisticEMS", "naming", []);
type Blk = { k: string; a: string };
// cat = block colour role; arg = default argument (place blocks: length, text: the text)
const BLOCKS: { k: string; de: string; en: string; cat: "type" | "place" | "text" | "num"; arg?: string }[] = [
    { k: "type", de: "Typ", en: "Type", cat: "type" },
    { k: "place", de: "Ort", en: "Place", cat: "place", arg: "5" },
    { k: "district", de: "Bezirk", en: "District", cat: "place", arg: "5" },
    { k: "street", de: "Straße", en: "Street", cat: "place", arg: "5" },
    { k: "text", de: "Text", en: "Text", cat: "text", arg: "-" },
    { k: "num", de: "Nummer", en: "Number", cat: "num" },
];
const BLOCK_HELP: Record<string, [string, string]> = {
    type: ["PD, RTW oder HLF", "PD, AMB or FIRE"], place: ["Bezirk, sonst Straße", "District, else street"],
    district: ["Name des Bezirks", "District name"], street: ["Name der Straße", "Street name"],
    text: ["Fester Text", "Fixed text"], num: ["Zählt hoch, bis frei", "Counts up until free"],
};
const KINDS: [string, string][] = [["Polizei", "Police"], ["Rettungsdienst & Spitäler", "Ambulance & hospitals"], ["Feuerwehr", "Fire"]];
const MAX_BLOCKS = 8;
const parseRule = (r: string): Blk[] => r.split("|").filter(Boolean).map(x => { const i = x.indexOf(":"); return i < 0 ? { k: x, a: "" } : { k: x.slice(0, i), a: x.slice(i + 1) }; });
const ruleStr = (bs: Blk[]) => bs.map(b => (b.a ? `${b.k}:${b.a}` : b.k)).join("|");
const blockDef = (k: string) => BLOCKS.find(b => b.k === k) ?? BLOCKS[0];

const NameBlock = ({ b, type, lifted, onArg, onRemove, onGrab, el }: {
    b: Blk; type: string; lifted: boolean; onArg: (a: string) => void; onRemove: () => void; onGrab: (e: MouseEvent) => void; el: (n: HTMLDivElement | null) => void;
}) => {
    const def = blockDef(b.k), [txt, setTxt] = useState(b.a);
    useEffect(() => setTxt(b.a), [b.a]);
    const stop = (e: MouseEvent) => e.stopPropagation();
    const len = Number(b.a) || 5;
    return (
        <div ref={el} className={`${styles.nb} ${styles["nb_" + def.cat]} ${lifted ? styles.nbLift : ""}`} onMouseDown={onGrab} title={t(...BLOCK_HELP[b.k])}>
            <span className={styles.nbLabel}>{b.k === "type" ? type : t(def.de, def.en)}</span>
            {def.cat === "place" && <span className={styles.nbArg} onMouseDown={stop}>
                <button disabled={len <= 1} onClick={() => onArg(String(len - 1))} aria-label={t("Kürzer", "Shorter")}>−</button>
                <b>{len}</b>
                <button disabled={len >= 10} onClick={() => onArg(String(len + 1))} aria-label={t("Länger", "Longer")}>+</button>
            </span>}
            {b.k === "text" && <input className={styles.nbInput} value={txt} maxLength={6} onMouseDown={stop} aria-label={t("Text", "Text")}
                onChange={e => setTxt(e.target.value.toUpperCase().replace(/[^A-Z0-9-]/g, ""))}
                onBlur={() => txt !== b.a && onArg(txt)} onKeyDown={e => e.key === "Enter" && onArg(txt)} />}
            <button className={styles.nbX} onMouseDown={stop} onClick={onRemove} aria-label={t("Entfernen", "Remove")}><NavIcon id="Close" /></button>
        </div>
    );
};

// One station kind: palette (click adds), script row (drag to reorder, snaps like Scratch), live preview from C#.
const RuleEditor = ({ kind, r }: { kind: number; r: NameRule }) => {
    const [blocks, setBlocks] = useState<Blk[]>(() => parseRule(r.rule));
    const [drag, setDrag] = useState<number | null>(null);
    const els = useRef<(HTMLDivElement | null)[]>([]);
    useEffect(() => { if (drag === null) setBlocks(parseRule(r.rule)); }, [r.rule]);
    const save = (bs: Blk[]) => { setBlocks(bs); trigger("realisticEMS", "setNameRule", kind, ruleStr(bs)); };
    const add = (k: string) => blocks.length < MAX_BLOCKS && save([...blocks, { k, a: blockDef(k).arg ?? "" }]);
    const grab = (i: number) => (e: MouseEvent) => {
        e.preventDefault();
        let cur = i, list = blocks;
        setDrag(i);
        const mv = (ev: globalThis.MouseEvent) => {
            // nearest block centre wins: the dragged block hops there (Scratch-style snap, no free floating)
            let best = cur, bd = Infinity;
            els.current.forEach((n, j) => {
                if (!n) return;
                const rc = n.getBoundingClientRect(), dx = ev.clientX - (rc.left + rc.width / 2), dy = ev.clientY - (rc.top + rc.height / 2), d = dx * dx + dy * dy * 4;
                if (d < bd) { bd = d; best = j; }
            });
            if (best === cur) return;
            const next = [...list]; const [m] = next.splice(cur, 1); next.splice(best, 0, m);
            list = next; cur = best; setBlocks(next); setDrag(best);
        };
        const up = () => {
            document.removeEventListener("mousemove", mv); document.removeEventListener("mouseup", up);
            setDrag(null);
            if (cur !== i) trigger("realisticEMS", "setNameRule", kind, ruleStr(list));
        };
        document.addEventListener("mousemove", mv); document.addEventListener("mouseup", up);
    };
    return (
        <PrefSec head={t(...KINDS[kind])}>
            <div className={styles.nbCard}>
                <div className={styles.nbPreview}>
                    <span className={styles.nbPrevLabel}>{t("Beispiel", "Example")}</span>
                    <b>{r.preview}</b>
                    <button className={styles.nbReset} onClick={() => save(parseRule("type|text:-|place:5"))} title={t("Standard wiederherstellen", "Restore default")}>
                        <NavIcon id="Reset" /></button>
                </div>
                <div className={styles.nbScript}>
                    <span className={styles.nbHat}>{t("Name =", "Name =")}</span>
                    {blocks.map((b, i) => <NameBlock key={i} b={b} type={r.type} lifted={drag === i} el={n => (els.current[i] = n)} onGrab={grab(i)}
                        onArg={a => save(blocks.map((x, j) => (j === i ? { ...x, a } : x)))} onRemove={() => save(blocks.filter((_, j) => j !== i))} />)}
                    {blocks.length === 0 && <span className={styles.nbEmpty}>{t("Block unten antippen", "Tap a block below")}</span>}
                </div>
                <div className={styles.nbPalette}>
                    {BLOCKS.map(d => <button key={d.k} className={`${styles.nbChip} ${styles["nb_" + d.cat]}`} disabled={blocks.length >= MAX_BLOCKS}
                        title={t(...BLOCK_HELP[d.k])} onClick={() => add(d.k)}><NavIcon id="Plus" />{d.k === "type" ? r.type : t(d.de, d.en)}</button>)}
                </div>
            </div>
        </PrefSec>
    );
};

const NamingBuilder = () => {
    const rules = useValue(naming$);
    useEffect(() => trigger("realisticEMS", "refreshNaming"), []); // preview from the current city and language
    return <>
        {rules.length === 0 ? <Empty>{t("Lade …", "Loading …")}</Empty> : rules.map((r, k) => <RuleEditor key={k} kind={k} r={r} />)}
        <PrefSec head={t("Anwenden", "Apply")}>
            <div className={styles.pref}>
                <div className={styles.prefText}><div className={styles.settingLabel}>{t("Alle Wachen neu benennen", "Rename all stations")}</div>
                    <div className={styles.settingDesc}>{t("Neue Wachen bekommen die Regel automatisch. Das hier überschreibt auch bestehende und eigene Kennungen.", "New stations get the rule automatically. This also overwrites existing and hand-typed callsigns.")}</div></div>
                <button className={styles.nbApply} onClick={() => trigger("realisticEMS", "renameAllStations")}>{t("Umbenennen", "Rename")}</button>
            </div>
        </PrefSec>
        <PrefInfo>{t("Blöcke ziehen, um die Reihenfolge zu ändern. Höchstens 10 Zeichen; doppelte Namen bekommen eine Ziffer.", "Drag blocks to reorder. At most 10 characters; duplicates get a digit.")}</PrefInfo>
    </>;
};

const SettingsPage = ({ cat, go, debug, dark, setDark, theme, setTheme }: {
    cat: SxKey; go: (k: SxKey) => void; debug: boolean; dark: boolean; setDark: () => void; theme: ThemeId; setTheme: (t: ThemeId) => void;
}) => {
    const all = useValue(settings$);
    const { translate } = useLocalization();
    const [q, setQ] = useState("");
    const query = q.trim().toLowerCase();
    const find = (n: string) => all.find(x => x.name === n);
    const left = <>
        <SearchField value={q} onChange={setQ} placeholder={t("Einstellungen suchen", "Search settings")} />
        {SX_GROUPS.map((g, i) => {
            const keys = g.filter(k => k !== "Debug" || debug);
            return keys.length === 0 ? null : (
                <div key={i} className={styles.sxGroup}>
                    {keys.map(k => (
                        <button key={k} className={`${styles.sxItem} ${!query && k === cat ? styles.sxItemOn : ""}`} onClick={() => { setQ(""); go(k); }}>
                            <i className={styles.sxIc}><NavIcon id={SX_CATS[k].icon} /></i>
                            <span className={styles.sxItemText}><b>{t(SX_CATS[k].de, SX_CATS[k].en)}</b><small>{t(SX_CATS[k].subDe, SX_CATS[k].subEn)}</small></span>
                        </button>
                    ))}
                </div>
            );
        })}
    </>;
    let right: ReactNode;
    if (query) {
        const hits = (Object.keys(SX_SECTIONS) as (keyof typeof SX_SECTIONS)[]).map(k => [k, SX_SECTIONS[k].flatMap(x => x[2]).map(find)
            .filter((it): it is SettingItem => !!it && `${translate(it.label) ?? it.name} ${translate(it.desc) ?? ""}`.toLowerCase().includes(query))] as const).filter(h => h[1].length);
        right = <>
            <h1 className={styles.sxTitle}>{t("Suchergebnisse", "Search results")}</h1>
            {hits.length === 0 ? <div className={styles.emptyBox}><EmptyW title={t("Keine Einstellung gefunden", "No settings found")} text={t("Versuch ein anderes Wort", "Try a different word")} /></div>
                : hits.map(([k, its]) => <PrefSec key={k} head={t(SX_CATS[k].de, SX_CATS[k].en)}>{its.map(it => <SettingRow key={it.name} it={it} />)}</PrefSec>)}
        </>;
    } else if (cat === "Debug") {
        right = <><h1 className={styles.sxTitle}>Debug</h1>{debug && <DebugTab />}</>;
    } else if (cat === "Naming") {
        right = <><h1 className={styles.sxTitle}>{t(SX_CATS.Naming.de, SX_CATS.Naming.en)}</h1><NamingBuilder /></>;
    } else {
        right = <>
            <h1 className={styles.sxTitle}>{t(SX_CATS[cat].de, SX_CATS[cat].en)}</h1>
            {all.length === 0 ? <Empty>{t("Lade Einstellungen …", "Loading settings …")}</Empty> : SX_SECTIONS[cat].map(([de, en, names]) => (
                <PrefSec key={en} head={t(de, en)}>
                    {cat === "Display" && <>
                        <div className={styles.pref}>
                            <div className={styles.prefText}><div className={styles.settingLabel}>{t("Dunkelmodus", "Dark mode")}</div><div className={styles.settingDesc}>{t("Dunkles Farbschema verwenden.", "Use the dark colour scheme.")}</div></div>
                            <button className={`${styles.sw} ${dark ? styles.swOn : ""}`} onClick={setDark}><span /></button>
                        </div>
                        <div className={styles.pref}>
                            <div className={styles.prefText}><div className={styles.settingLabel}>{t("Farbthema", "Colour theme")}</div><div className={styles.settingDesc}>{t("Akzentfarbe der Leitstelle.", "Accent colour of the dispatch panel.")}</div></div>
                            <span className={styles.swatches}>
                                {THEMES.map(th => <button key={th.id} title={t(th.de, th.en)} className={th.id === theme ? styles.swatchOn : styles.swatch} style={{ backgroundColor: th.color }} onClick={() => setTheme(th.id)} />)}
                            </span>
                        </div>
                    </>}
                    {names.map(find).filter((x): x is SettingItem => !!x).map(it => <SettingRow key={it.name} it={it} />)}
                </PrefSec>
            ))}
            <PrefInfo>{t("Änderungen werden sofort gespeichert. Auch unter Optionen › Mods verfügbar.", "Changes are saved immediately. Also available under Options › Mods.")}</PrefInfo>
        </>;
    }
    return <TwoPane left={left} right={right} rightKey={query ? "q" : cat} />;
};

// ---- Shell: top bar (title, time window, dashboard edit, cog), floating dock ----

type Page = "Home" | "Dashboard" | "Operations" | "Karte" | "Brandschutz" | "Rettungsplanung" | "Statistik" | "Streifen" | SxKey;
const NAV: { de: string; en: string; icon: string; items: { id: Page; de: string; en: string }[] }[] = [
    { de: "Übersicht", en: "Dashboard", icon: "Dashboard", items: [{ id: "Dashboard", de: "Übersicht", en: "Dashboard" }] },
    { de: "Einsatzlage", en: "Operations", icon: "Calls", items: [{ id: "Operations", de: "Einsatzlage", en: "Operations" }] },
    { de: "Karte", en: "Map", icon: "Map", items: [{ id: "Karte", de: "Karte", en: "Map" }] }, // fire cover ("Brandschutz", PlanTab) and depot planner ("Rettungsplanung", DepotPlanTab) hidden for this release: re-add their items here to show the switcher again
    { de: "Statistik", en: "Statistics", icon: "Statistics", items: [{ id: "Statistik", de: "Statistik", en: "Statistics" }] },
];
// POL only: patrol routes page (RoutesTab).
const NAV_POL = [...NAV, { de: "Streifen", en: "Routes", icon: "Shield", items: [{ id: "Streifen" as Page, de: "Streifen", en: "Routes" }] }];
const nav = () => (POL ? NAV_POL : NAV);
const isSx = (p: Page): p is SxKey => (SX_KEYS as readonly string[]).includes(p);

// Google Material Icons (filled, 24 grid), Apache License 2.0, https://github.com/google/material-design-icons
// Inlined as SVG paths: nothing is loaded from Google at runtime.
const ICONS: Record<string, string> = {
    Dashboard: "M3 13h8V3H3v10zm0 8h8v-6H3v6zm10 0h8V11h-8v10zm0-18v6h8V3h-8z",
    Map: "M20.5 3l-.16.03L15 5.1 9 3 3.36 4.9c-.21.07-.36.25-.36.48V20.5c0 .28.22.5.5.5l.16-.03L9 18.9l6 2.1 5.64-1.9c.21-.07.36-.25.36-.48V3.5c0-.28-.22-.5-.5-.5zM15 19l-6-2.11V5l6 2.11V19z",
    Statistics: "M5 9.2h3V19H5zM10.6 5h2.8v14h-2.8zm5.6 8H19v6h-2.8z",
    Resources: "M20 8h-3V4H3c-1.1 0-2 .9-2 2v11h2c0 1.66 1.34 3 3 3s3-1.34 3-3h6c0 1.66 1.34 3 3 3s3-1.34 3-3h2v-5l-3-4zM6 18.5c-.83 0-1.5-.67-1.5-1.5s.67-1.5 1.5-1.5 1.5.67 1.5 1.5-.67 1.5-1.5 1.5zm13.5-9l1.96 2.5H17V9.5h2.5zm-1.5 9c-.83 0-1.5-.67-1.5-1.5s.67-1.5 1.5-1.5 1.5.67 1.5 1.5-.67 1.5-1.5 1.5z",
    Dispatch: "M6.62 10.79c1.44 2.83 3.76 5.14 6.59 6.59l2.2-2.2c.27-.27.67-.36 1.02-.24 1.12.37 2.33.57 3.57.57.55 0 1 .45 1 1V20c0 .55-.45 1-1 1-9.39 0-17-7.61-17-17 0-.55.45-1 1-1h3.5c.55 0 1 .45 1 1 0 1.25.2 2.45.57 3.57.11.35.03.74-.25 1.02l-2.2 2.2z",
    Calls: "M6.62 10.79c1.44 2.83 3.76 5.14 6.59 6.59l2.2-2.2c.27-.27.67-.36 1.02-.24 1.12.37 2.33.57 3.57.57.55 0 1 .45 1 1V20c0 .55-.45 1-1 1-9.39 0-17-7.61-17-17 0-.55.45-1 1-1h3.5c.55 0 1 .45 1 1 0 1.25.2 2.45.57 3.57.11.35.03.74-.25 1.02l-2.2 2.2z",
    Search: "M15.5 14h-.79l-.28-.27A6.471 6.471 0 0 0 16 9.5 6.5 6.5 0 1 0 9.5 16c1.61 0 3.09-.59 4.23-1.57l.27.28v.79l5 4.99L20.49 19l-4.99-5zm-6 0C7.01 14 5 11.99 5 9.5S7.01 5 9.5 5 14 7.01 14 9.5 11.99 14 9.5 14z",
    Clock: "M11.99 2C6.47 2 2 6.48 2 12s4.47 10 9.99 10C17.52 22 22 17.52 22 12S17.52 2 11.99 2zM12 20c-4.42 0-8-3.58-8-8s3.58-8 8-8 8 3.58 8 8-3.58 8-8 8zm.5-13H11v6l5.25 3.15.75-1.23-4.5-2.67z",
    Gauge: "M20.38 8.57l-1.23 1.85a8 8 0 0 1-.22 7.58H5.07A8 8 0 0 1 15.58 6.85l1.85-1.23A10 10 0 0 0 3.35 19a2 2 0 0 0 1.72 1h13.85a2 2 0 0 0 1.74-1 10 10 0 0 0-.27-10.44zm-9.79 6.84a2 2 0 0 0 2.83 0l5.66-8.49-8.49 5.66a2 2 0 0 0 0 2.83z",
    Bed: "M7 13c1.66 0 3-1.34 3-3S8.66 7 7 7s-3 1.34-3 3 1.34 3 3 3zm12-6h-8v7H3V5H1v15h2v-3h18v3h2v-9c0-2.21-1.79-4-4-4z",
    Hospital: "M19 3H5c-1.1 0-1.99.9-1.99 2L3 19c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2zm-1 11h-4v4h-4v-4H6v-4h4V6h4v4h4v4z",
    Alert: "M1 21h22L12 2 1 21zm12-3h-2v-2h2v2zm0-4h-2v-4h2v4z",
    Info: "M11 7h2v2h-2zm0 4h2v6h-2zm1-9C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm0 18c-4.41 0-8-3.59-8-8s3.59-8 8-8 8 3.59 8 8-3.59 8-8 8z",
    Shield: "M12 1 3 5v6c0 5.55 3.84 10.74 9 12 5.16-1.26 9-6.45 9-12V5l-9-4z",
    Fire: "M13.5.67s.74 2.65.74 4.8c0 2.06-1.35 3.73-3.41 3.73-2.07 0-3.63-1.67-3.63-3.73l.03-.36C5.21 7.51 4 10.62 4 14c0 4.42 3.58 8 8 8s8-3.58 8-8C20 8.61 17.41 3.8 13.5.67zM11.71 19c-1.78 0-3.22-1.4-3.22-3.14 0-1.62 1.05-2.76 2.81-3.12 1.77-.36 3.6-1.21 4.62-2.58.39 1.29.59 2.65.59 4.04 0 2.65-2.15 4.8-4.8 4.8z",
    Calendar: "M19 4h-1V2h-2v2H8V2H6v2H5c-1.11 0-1.99.9-1.99 2L3 20c0 1.1.89 2 2 2h14c1.1 0 2-.9 2-2V6c0-1.1-.9-2-2-2zm0 16H5V10h14v10zM9 14H7v-2h2v2zm4 0h-2v-2h2v2zm4 0h-2v-2h2v2z",
    Trend: "M3.5 18.49l6-6.01 4 4L22 6.92l-1.41-1.41-7.09 7.97-4-4L2 16.99z",
    Check: "M9 16.17 4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41z",
    Pen: "M3 17.25V21h3.75L17.81 9.94l-3.75-3.75L3 17.25zM20.71 7.04a.996.996 0 0 0 0-1.41l-2.34-2.34a.996.996 0 0 0-1.41 0l-1.83 1.83 3.75 3.75 1.83-1.83z",
    Plus: "M19 13h-6v6h-2v-6H5v-2h6V5h2v6h6v2z",
    Back: "M20 11H7.83l5.59-5.59L12 4l-8 8 8 8 1.41-1.41L7.83 13H20v-2z",
    Home: "M10 20v-6h4v6h5v-8h3L12 3 2 12h3v8z",
    Prev: "M15.41 7.41 14 6l-6 6 6 6 1.41-1.41L10.83 12z",
    Next: "M10 6 8.59 7.41 13.17 12l-4.58 4.59L10 18l6-6z",
    Reset: "M13 3a9 9 0 0 0-9 9H1l3.89 3.89.07.14L9 12H6c0-3.87 3.13-7 7-7s7 3.13 7 7-3.13 7-7 7c-1.93 0-3.68-.79-4.94-2.06l-1.42 1.42A8.954 8.954 0 0 0 13 21a9 9 0 0 0 0-18z",
    Close: "M19 6.41 17.59 5 12 10.59 6.41 5 5 6.41 10.59 12 5 17.59 6.41 19 12 13.41 17.59 19 19 17.59 13.41 12z",
    Cog: "M19.14 12.94c.04-.3.06-.61.06-.94 0-.32-.02-.64-.07-.94l2.03-1.58a.49.49 0 0 0 .12-.61l-1.92-3.32a.488.488 0 0 0-.59-.22l-2.39.96c-.5-.38-1.03-.7-1.62-.94l-.36-2.54a.484.484 0 0 0-.48-.41h-3.84c-.24 0-.43.17-.47.41l-.36 2.54c-.59.24-1.13.57-1.62.94l-2.39-.96c-.22-.08-.47 0-.59.22L2.74 8.87c-.12.21-.08.47.12.61l2.03 1.58c-.05.3-.09.63-.09.94s.02.64.07.94l-2.03 1.58a.49.49 0 0 0-.12.61l1.92 3.32c.12.22.37.29.59.22l2.39-.96c.5.38 1.03.7 1.62.94l.36 2.54c.05.24.24.41.48.41h3.84c.24 0 .44-.17.47-.41l.36-2.54c.59-.24 1.13-.56 1.62-.94l2.39.96c.22.08.47 0 .59-.22l1.92-3.32c.12-.22.07-.47-.12-.61l-2.01-1.58zM12 15.6c-1.98 0-3.6-1.62-3.6-3.6s1.62-3.6 3.6-3.6 3.6 1.62 3.6 3.6-1.62 3.6-3.6 3.6z",
    Moon: "M12 3a9 9 0 1 0 9 9c0-.46-.04-.92-.1-1.36a5.389 5.389 0 0 1-4.4 2.26 5.403 5.403 0 0 1-3.14-9.8c-.44-.06-.9-.1-1.36-.1z",
    Sun: "M12 7c-2.76 0-5 2.24-5 5s2.24 5 5 5 5-2.24 5-5-2.24-5-5-5zM2 13h2c.55 0 1-.45 1-1s-.45-1-1-1H2c-.55 0-1 .45-1 1s.45 1 1 1zm18 0h2c.55 0 1-.45 1-1s-.45-1-1-1h-2c-.55 0-1 .45-1 1s.45 1 1 1zM11 2v2c0 .55.45 1 1 1s1-.45 1-1V2c0-.55-.45-1-1-1s-1 .45-1 1zm0 18v2c0 .55.45 1 1 1s1-.45 1-1v-2c0-.55-.45-1-1-1s-1 .45-1 1zM5.99 4.58a.996.996 0 0 0-1.41 0 .996.996 0 0 0 0 1.41l1.06 1.06c.39.39 1.03.39 1.41 0s.39-1.03 0-1.41L5.99 4.58zm12.37 12.37a.996.996 0 0 0-1.41 0 .996.996 0 0 0 0 1.41l1.06 1.06c.39.39 1.03.39 1.41 0a.996.996 0 0 0 0-1.41l-1.06-1.06zm1.06-10.96a.996.996 0 0 0 0-1.41.996.996 0 0 0-1.41 0l-1.06 1.06c-.39.39-.39 1.03 0 1.41s1.03.39 1.41 0l1.06-1.06zM7.05 18.36a.996.996 0 0 0 0-1.41.996.996 0 0 0-1.41 0l-1.06 1.06c-.39.39-.39 1.03 0 1.41s1.03.39 1.41 0l1.06-1.06z",
};
const NavIcon = ({ id }: { id: string }) => (
    <svg viewBox="0 0 24 24" width="24" height="24" fill="currentColor"><path d={ICONS[id]} /></svg>
);

// Slot widths of the two dock pills; the sliding indicators move by whole slots.
const GROUP_W = 190, SUB_W = 136;

// ---- Tablet home screen: one icon per app; settings are global (same page from every app) ----

const APPS: { id: App | "fire"; label: string; de: string; en: string; icon: string; color: string }[] = [
    { id: "amb", label: "AMB", de: "Rettungsdienst", en: "Ambulance", icon: "Hospital", color: "#1f8a70" },
    // police overhaul off for now (Mod.PoliceOverhaul):     { id: "pol", label: "POL", de: "Polizei", en: "Police", icon: "Shield", color: "#2f5fb3" },
    { id: "fire", label: "FIRE", de: "Feuerwehr", en: "Fire brigade", icon: "Fire", color: "#c8372d" },
];

const Home = ({ open, settings, badges }: { open: (a: App) => void; settings: () => void; badges: Record<App, number> }) => (
    <div className={styles.home}>
        <div className={styles.homeHead}>
            <h1>{t("Leitstelle", "Dispatch")}</h1>
            <span className={styles.note}>{t("Wähle eine App", "Choose an app")}</span>
        </div>
        <div className={styles.homeGrid}>
            {APPS.map(a => {
                const soon = a.id === "fire", n = soon ? 0 : badges[a.id as App];
                return (
                    <button key={a.id} className={`${styles.appTile} ${soon ? styles.appSoon : ""}`} disabled={soon}
                        title={soon ? t("Feuerwehr kommt bald", "Fire brigade is coming soon") : t(a.de, a.en)} onClick={() => !soon && open(a.id as App)}>
                        <span className={styles.appIcon} style={{ backgroundColor: a.color }}>
                            <NavIcon id={a.icon} />
                            {n > 0 && <span className={styles.appBadge}>{n}</span>}
                        </span>
                        <b>{a.label}</b>
                        <small>{t(a.de, a.en)}</small>
                        {soon && <span className={styles.appChip}>{t("Demnächst", "Coming soon")}</span>}
                    </button>
                );
            })}
            <button className={styles.appTile} title={t("Einstellungen für alle Apps", "Settings for all apps")} onClick={settings}>
                <span className={`${styles.appIcon} ${styles.appIconSettings}`}><NavIcon id="Cog" /></span>
                <b>{t("Einstellungen", "Settings")}</b>
                <small>{t("Für alle Apps", "For all apps")}</small>
            </button>
        </div>
    </div>
);

export const EmsPanel = () => {
    const open = useValue(open$);
    const ambState = useValue(state$), polState = useValue(polState$);
    const debug = useValue(debug$);
    const [app, setApp] = useState<App>("amb");
    POL = app === "pol";
    const s = POL ? polState : ambState;
    const [page, setPageRaw] = useState<Page>("Home");
    const [prev, setPrev] = useState<Page>("Home"); // back button target (last page outside the settings)
    const lastPage = useRef<Record<App, Page>>({ amb: "Dashboard", pol: "Dashboard" }); // each app reopens where it was left
    const [lastSx, setLastSx] = useState<SxKey>("Dispatch");
    const [searching, setSearching] = useState(false);
    const [dark, setDarkState] = useState(() => { try { return localStorage.getItem("realisticEMS.dark") === "1"; } catch { return false; } });
    const toggleDark = () => { setDarkState(!dark); try { localStorage.setItem("realisticEMS.dark", dark ? "0" : "1"); } catch { /* ignore */ } };
    const [theme, setThemeState] = useState<ThemeId>(() => { try { const v = localStorage.getItem("realisticEMS.theme"); return THEMES.find(x => x.id === v)?.id ?? "purple"; } catch { return "purple"; } });
    const setTheme = (v: ThemeId) => { setThemeState(v); try { localStorage.setItem("realisticEMS.theme", v); } catch { /* ignore */ } };
    const [win, setWin] = useState<Win>(24);
    const [q, setQ] = useState("");
    const [op, setOp] = useState<OpSel>({ k: "calls", sel: { calls: null, units: null, places: null } });
    const dashAmb = useDash("amb"), dashPol = useDash("pol"), dash = POL ? dashPol : dashAmb;
    const planSeq = useValue(firePlan$)?.seq ?? 0;
    const setPage = (p: Page) => {
        if (isSx(p)) setLastSx(p);
        else { setPrev(p); if (p !== "Home") lastPage.current[app] = p; }
        setPageRaw(p);
    };
    const openApp = (a: App) => {
        trigger("realisticEMS", "setApp", a); // C# builds the police snapshot only while POL shows
        setApp(a); setOp({ k: "calls", sel: { calls: null, units: null, places: null } }); setSearching(false); setQ("");
        setPrev(lastPage.current[a]); setPageRaw(lastPage.current[a]);
    };
    const goHome = () => { trigger("realisticEMS", "setApp", "home"); setSearching(false); setQ(""); setPage("Home"); };
    useEffect(() => { if (planSeq > 0) { setApp("amb"); setPageRaw("Brandschutz"); } }, [planSeq]); // "Plan fire cover" button
    useLang();
    if (!open) return null;
    if (!debug && page === "Debug") setPageRaw("Dispatch");
    const active = s ? s.vehicles.filter(isActive).length : 0;
    const sx = isSx(page), home = page === "Home";
    const docked = !home && !(sx && prev === "Home"); // settings opened from the home screen belong to no app
    const openOp = (k: OpK, id: string) => { setOp({ k, sel: { ...op.sel, [k]: id } }); setPage("Operations"); };
    const query = q.trim().replace(/^#/, "").toLowerCase();
    const hits = s && query ? activeCalls(s).filter(c => c.key.includes(query) || c.callNo.toLowerCase().includes(query) || c.address.toLowerCase().includes(query) || c.reason.toLowerCase().includes(query) || c.code.toLowerCase().includes(query)
        || c.units.some(u => u.callsign.toLowerCase().includes(query))).slice(0, 5) : [];
    const pick = (c: Call) => { openOp("calls", c.key); setSearching(false); setQ(""); };
    const gi = nav().findIndex(g => g.items.some(i => i.id === page)), group = gi >= 0 ? nav()[gi] : null;
    const si = group ? Math.max(0, group.items.findIndex(i => i.id === page)) : 0;
    const current = group?.items.find(i => i.id === page);
    const showTitle = !!current && page !== "Dashboard" && page !== "Operations";
    const showWin = page === "Dashboard" || page === "Statistik";
    const fit = sx || home || page === "Operations" || page === "Karte"; // these fill the content area and scroll inside
    const view = (
        <div key={home ? page : `${app}/${page}`} className={`${styles.page} ${fit ? styles.pageFit : ""}`}>
            {home ? <Home open={openApp} settings={() => setPage(lastSx)}
                badges={{ amb: ambState ? activeCalls(ambState).length : 0, pol: polState ? activeCalls(polState).length : 0 }} />
                : sx ? <SettingsPage cat={page as SxKey} go={setPage} debug={debug} dark={dark} setDark={toggleDark} theme={theme} setTheme={setTheme} />
                : !s ? <Empty>{t("Warte auf Daten aus der Simulation …", "Waiting for simulation data …")}</Empty>
                : page === "Dashboard" ? <DashboardTab s={s} go={setPage} open={openOp} win={win} dash={dash} />
                : page === "Statistik" ? <LageTab s={s} win={win} />
                : page === "Operations" ? <OperationsPage s={s} op={op} setOp={setOp} />
                : page === "Karte" ? <KarteTab s={s} />
                : page === "Streifen" ? <RoutesTab s={s} />
                : page === "Brandschutz" ? <PlanTab />
                : <KarteTab s={s} />} {/* DepotPlanTab disabled; stale "Rettungsplanung" page falls back to the map */}
        </div>
    );
    return (
        <Panel draggable initialPosition={{ x: 0.5, y: 0.5 }} className={styles.panel} header={t("Leitstelle", "Dispatch") + (home || sx ? "" : POL ? " · POL" : " · AMB")} onClose={toggle}>
            <div className={`${styles.shell} ${dark ? styles.dark : ""} ${styles["t_" + theme] ?? ""}`}>
                <div className={styles.main}>
                    {!home && <div className={`${styles.topRow} ${sx ? styles.topRowBack : ""}`}>
                        {sx && <button className={styles.backBtn} title={t("Zurück", "Back")} onClick={() => setPage(prev)}><NavIcon id="Back" /></button>}
                        <div key={page} className={styles.pageHead}>
                            <div className={styles.titleRow}>
                                {showTitle && <h1>{t(current!.de, current!.en)}</h1>}
                                {showWin && (
                                    <div className={`${styles.seg} ${styles.winSeg}`}>
                                        {WINDOWS.map(w => (
                                            <button key={w} className={`${styles.segBtn} ${w === win ? styles.segOn : ""}`} onClick={() => setWin(w)}>
                                                <NavIcon id={w === WEEK ? "Calendar" : "Clock"} /><span>{w === WEEK ? t("7 Tage", "7 days") : `${w} h`}</span>
                                            </button>
                                        ))}
                                    </div>
                                )}
                            </div>
                            {showTitle && <span className={styles.note}>{tp("Einsätze und Rettungsmittel in Echtzeit", "Calls and units in real time", "Einsätze und Streifen in Echtzeit", "Calls and patrol cars in real time")}</span>}
                        </div>
                        <div className={styles.topRight}>
                            {page === "Dashboard" && s && <DashTools dash={dash} />}
                            {!sx && page !== "Operations" && (
                                <button className={styles.cogTile} title={t("Einstellungen", "Settings")} onClick={() => setPage(lastSx)}><NavIcon id="Cog" /></button>
                            )}
                        </div>
                        {group && group.items.length > 1 && (
                            <div className={styles.topCenter}>
                                <div key={group.en} className={styles.subPill}>
                                    <div className={styles.subInd} style={{ width: `${SUB_W - 8}rem`, transform: `translateX(${si * SUB_W}rem)` }} />
                                    {group.items.map(it => (
                                        <button key={it.id} className={`${styles.subBtn} ${it.id === page ? styles.subBtnOn : ""}`} style={{ width: `${SUB_W}rem` }} onClick={() => setPage(it.id)}>
                                            {t(it.de, it.en)}
                                        </button>
                                    ))}
                                </div>
                            </div>
                        )}
                    </div>}
                    {fit && s || sx || home
                        ? <div className={styles.content}>{view}</div>
                        : <Scrollable className={styles.content} vertical>
                            {view}
                            <div style={{ height: "150rem" }} />
                        </Scrollable>}
                </div>
                {docked && <div className={styles.dockFade} />}
                {docked && <nav className={styles.dock}>
                    {searching && query && (
                        <div className={styles.results}>
                            {hits.length === 0 ? <div className={styles.hitEmpty}>{t(`Kein laufender Einsatz für „${q.trim()}“`, `No active call matches “${q.trim()}”`, `Aucune intervention en cours ne correspond à « ${q.trim()} »`, `Ningún aviso activo coincide con «${q.trim()}»`)}</div> : hits.map(c => (
                                <button key={c.key} className={styles.hit} onClick={() => pick(c)}>
                                    {c.code ? <LevelBadge level={c.level} code={c.code} /> : <span className={styles.dim}>–</span>}
                                    <span>{c.callNo && <b>{c.callNo} · </b>}{c.reason || noReason()}{c.address && <span className={styles.dim}> · {c.address}</span>}</span>
                                    <span className={styles.dim}>{c.units.map(u => u.callsign).join(", ")}</span>
                                </button>
                            ))}
                        </div>
                    )}
                    <div className={styles.dockRow}>
                        <button className={`${styles.searchBtn} ${styles.homeBtn}`} title={t("Startseite", "Home")} onClick={goHome}><NavIcon id="Home" /></button>
                        {searching ? (
                            <div className={styles.searchPill}>
                                <NavIcon id="Search" />
                                <input autoFocus value={q} placeholder={t("Einsatz-ID oder Grund suchen", "Search call ID or reason")} onChange={e => setQ(e.target.value)}
                                    onKeyDown={e => { if (e.key === "Escape") { setSearching(false); setQ(""); } else if (e.key === "Enter" && hits[0]) pick(hits[0]); }} />
                            </div>
                        ) : (
                            <div className={styles.groupPill}>
                                <div className={styles.groupInd} style={{ opacity: gi < 0 ? 0 : 1, width: `${GROUP_W - 16}rem`, transform: `translateX(${Math.max(0, gi) * GROUP_W}rem)` }} />
                                {nav().map((g, i) => (
                                    <button key={g.en} className={`${styles.groupBtn} ${i === gi ? styles.groupBtnOn : ""}`} style={{ width: `${GROUP_W}rem` }}
                                        onClick={() => (i !== gi || page !== g.items[0].id && !g.items.some(x => x.id === page)) && setPage(g.items[0].id)}>
                                        {i === gi && <NavIcon id={g.icon} />}
                                        <span>{t(g.de, g.en)}</span>
                                        {g.en === "Operations" && active > 0 && <span className={styles.navBadge}>{active}</span>}
                                    </button>
                                ))}
                            </div>
                        )}
                        <button className={styles.searchBtn} title={t("Einsatz suchen", "Search calls")} onClick={() => { setSearching(!searching); setQ(""); }}>
                            <NavIcon id={searching ? "Close" : "Search"} />
                        </button>
                    </div>
                </nav>}
                {dash.creator && page === "Dashboard" && <Creator dash={dash} s={s} win={win} />}
            </div>
        </Panel>
    );
};
