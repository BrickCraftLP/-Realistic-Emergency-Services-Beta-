import { trigger } from "cs2/api";
import { PanelSection } from "cs2/ui";
import { useEffect, useState } from "react";
import { tr, useLang } from "./i18n";
import { M3, Switch } from "./station-section";

// Rendered for RealisticEMS.PatrolRouteSection (C#, PatrolRouteUI.cs): patrol routes of a police station, like transit lines.
export interface Route {
    id: number; name: string; color: string; mode: number; cars: number; nightCars: number; want: number; calls: number; style: number; from: number; to: number; interval: number; stop: number; enabled: boolean;
    shape: number; waypoints: number; stops: number; lengthM: number; lapMin: number; running: number; laps: number; missed: number; interrupts: number;
    lastLapMin: number; coverage: number; trend: number[]; warn: string; costDay: number; nextDep: string; covers: number; gaps: { idx: number; name: string; crime: number }[];
}

const G = "PatrolRouteSection";
const set = (id: number, field: string, v: number) => trigger(G, "set", id, field, v);
const hh = (h: number) => `${String(h).padStart(2, "0")}:00`;
export const duration = (min: number) => (min >= 60 ? `${Math.floor(min / 60)} h ${min % 60} min` : `${min} min`);
const money = (n: number) => "₡" + n.toLocaleString();
/** Departure hours of a timetable route: from, from+interval, ... inside [from, to) (all day when from == to). Same rule as C# PatrolRoutes.IntoSlot. */
export const departures = (from: number, to: number, interval: number) => {
    const span = from === to ? 24 : (to - from + 24) % 24, out: number[] = [];
    for (let h = 0; h < span; h += Math.max(1, interval)) out.push((from + h) % 24);
    return out;
};

const Chip = ({ on, children, onClick }: { on: boolean; children: string; onClick: () => void }) => (
    <button onClick={onClick} style={{ flex: 1, margin: "0 3rem", height: "32rem", fontSize: "14rem", fontWeight: 600, border: `1rem solid ${M3.outline}`,
        backgroundColor: on ? M3.primary : "transparent", color: on ? M3.onPrimary : M3.ink, borderRadius: "8rem" }}>{children}</button>
);

// − value + ; wraps for hours.
const Stepper = ({ label, value, text, onChange }: { label: string; value: number; text?: string; onChange: (v: number) => void }) => (
    <div style={{ display: "flex", alignItems: "center", justifyContent: "space-between", padding: "3rem 0" }}>
        <span style={{ fontSize: "14rem", color: M3.ink2 }}>{label}</span>
        <div style={{ display: "flex", alignItems: "center" }}>
            {[["−", -1], ["+", 1]].map(([s, d], i) => (
                <button key={s} aria-label={`${label} ${s}`} onClick={() => onChange(value + (d as number))}
                    style={{ order: i * 2, width: "30rem", height: "30rem", borderRadius: "15rem", border: `1rem solid ${M3.outline}`,
                        backgroundColor: "transparent", color: M3.primary, fontSize: "18rem", fontWeight: 700 }}>{s}</button>
            ))}
            <span style={{ order: 1, minWidth: "70rem", textAlign: "center", fontSize: "15rem", fontWeight: 700, color: M3.ink }}>{text ?? value}</span>
        </div>
    </div>
);

const Spark = ({ values, color }: { values: number[]; color: string }) => {
    if (values.length < 2) return null;
    const max = Math.max(10, ...values);
    const pts = values.map((v, i) => `${(i / (values.length - 1)) * 100},${100 - (v / max) * 100}`).join(" ");
    return (
        <svg viewBox="0 0 100 100" preserveAspectRatio="none" style={{ width: "100%", height: "28rem" }}>
            <polyline points={pts} fill="none" style={{ stroke: color }} strokeWidth="3" vectorEffect="non-scaling-stroke" />
        </svg>
    );
};

const RouteCard = ({ r, t, limit, full }: { full: boolean; r: Route; t: (de: string, en: string, fr?: string, es?: string) => string; limit: number }) => {
    const [open, setOpen] = useState(false);
    const [name, setName] = useState(r.name);
    useEffect(() => setName(r.name), [r.name]);
    const [hex, setHex] = useState(r.color);
    useEffect(() => setHex(r.color), [r.color]);
    const pick = (v: string) => {
        setHex(v);
        const m = /^#?([0-9a-f]{6})$/i.exec(v.trim());
        if (m) set(r.id, "rgb", parseInt(m[1], 16));
    };
    const allDay = r.from === r.to;
    const last = r.lastLapMin < 0 ? t("noch keine", "none yet") : t(`vor ${duration(r.lastLapMin)}`, `${duration(r.lastLapMin)} ago`, `il y a ${duration(r.lastLapMin)}`, `hace ${duration(r.lastLapMin)}`);
    const crime = r.trend.length ? r.trend[r.trend.length - 1] : -1;
    return (
        <div style={{ borderLeft: `6rem solid ${r.color}`, borderRadius: "8rem", backgroundColor: "rgba(255,255,255,0.05)", padding: "8rem 10rem", margin: "6rem 0", opacity: r.enabled ? 1 : 0.6 }}>
            <div style={{ display: "flex", alignItems: "center" }}>
                <div onClick={() => setOpen(!open)} style={{ minWidth: "34rem", height: "26rem", padding: "0 6rem", borderRadius: "6rem", backgroundColor: r.color,
                    color: "white", fontSize: "15rem", fontWeight: 800, display: "flex", alignItems: "center", justifyContent: "center", marginRight: "10rem" }}>{r.id}</div>
                <div style={{ flex: 1, fontSize: "16rem", fontWeight: 700, color: M3.ink }} onClick={() => setOpen(!open)}>{r.name}</div>
                <Switch on={r.enabled} label={t("Route aktiv", "Route active")} onClick={() => set(r.id, "enabled", r.enabled ? 0 : 1)} />
            </div>
            <div style={{ fontSize: "13rem", color: M3.ink2, marginTop: "4rem" }} onClick={() => setOpen(!open)}>
                {r.mode === 0
                    ? t(`Dauerstreife · ${r.running}/${r.want} Wagen`, `Continuous · ${r.running}/${r.want} cars`, `Patrouille continue · ${r.running}/${r.want} voitures`, `Patrulla continua · ${r.running}/${r.want} coches`)
                    : t(`Fahrplan alle ${r.interval} h · nächste ${r.nextDep}`, `Every ${r.interval} h · next ${r.nextDep}`, `Toutes les ${r.interval} h · prochain ${r.nextDep}`, `Cada ${r.interval} h · próxima ${r.nextDep}`)}
                {" · "}{allDay ? t("ganztags", "all day") : `${hh(r.from)}–${hh(r.to)}`}
                {" · "}{(r.lengthM / 1000).toFixed(1)} km · {t("Runde", "Lap")} ≈ {duration(r.lapMin)}
            </div>
            <div style={{ fontSize: "13rem", color: M3.ink2 }} onClick={() => setOpen(!open)}>
                {t(`Abdeckung ${r.coverage} % · Kriminalität ${crime < 0 ? "–" : crime + " %"} · Runden ${r.laps} · letzte ${last}`,
                    `Coverage ${r.coverage}% · crime ${crime < 0 ? "–" : crime + "%"} · laps ${r.laps} · last ${last}`,
                    `Couverture ${r.coverage} % · criminalité ${crime < 0 ? "–" : crime + " %"} · tours ${r.laps} · dernier ${last}`,
                    `Cobertura ${r.coverage} % · criminalidad ${crime < 0 ? "–" : crime + " %"} · vueltas ${r.laps} · última ${last}`)}
            </div>
            {r.warn && <div role="alert" style={{ fontSize: "13rem", fontWeight: 700, color: M3.error, marginTop: "3rem" }}>⚠ {r.warn}</div>}
            {r.waypoints === 0 && <div style={{ fontSize: "13rem", color: M3.error, marginTop: "3rem" }}>{t("Noch keine Wegpunkte: auf der Karte zeichnen", "No waypoints yet: draw it on the map")}</div>}
            <Stepper label={r.mode === 0 ? t("Wagen gleichzeitig", "Cars at once") : t("Wagen pro Abfahrt", "Cars per departure")}
                value={r.cars} text={`${r.cars} / ${limit}`} onChange={v => set(r.id, "cars", v)} />
            <Stepper label={t("Wagen nachts (22–06)", "Cars at night (22–06)")} value={r.nightCars}
                text={r.nightCars === 0 ? t("wie tags", "as by day") : `${r.nightCars} / ${limit}`} onChange={v => set(r.id, "nightCars", v)} />
            {open && <div style={{ marginTop: "8rem" }}>
                <div style={{ display: "flex", alignItems: "center" }}>
                <input value={name} maxLength={40} aria-label={t("Name", "Name")} onChange={e => setName(e.target.value)}
                    onBlur={() => name !== r.name && trigger(G, "rename", r.id, name)} onKeyDown={e => e.key === "Enter" && trigger(G, "rename", r.id, name)}
                    style={{ width: "100%", height: "36rem", padding: "0 10rem", borderRadius: "4rem", border: `1rem solid ${M3.outline}`, backgroundColor: "transparent", color: M3.ink, fontSize: "15rem", flex: 1 }} />
                    <button onClick={() => trigger(G, "autoname", r.id)} title={t("Name aus den Strassen der Route", "Name from the route's streets")}
                        style={{ marginLeft: "6rem", height: "36rem", padding: "0 12rem", borderRadius: "18rem", border: `1rem solid ${M3.outline}`, backgroundColor: "transparent", color: M3.primary, fontSize: "14rem", fontWeight: 700 }}>
                        {t("Auto-Name", "Auto name")}</button>
                </div>
                <div role="radiogroup" aria-label={t("Farbe", "Colour")} style={{ display: "flex", alignItems: "center", margin: "8rem 0 2rem" }}>
                    {PALETTE.map((c, i) => <button key={c} role="radio" aria-checked={c === r.color.toLowerCase()} aria-label={c} onClick={() => set(r.id, "color", i)}
                        style={{ width: "26rem", height: "26rem", marginRight: "6rem", borderRadius: "6rem", backgroundColor: c,
                            border: c === r.color.toLowerCase() ? "3rem solid white" : "1rem solid rgba(255,255,255,0.25)" }} />)}
                    <input value={hex} maxLength={7} aria-label={t("Eigene Farbe (#RRGGBB)", "Custom colour (#RRGGBB)")} onChange={e => pick(e.target.value)}
                        style={{ width: "96rem", height: "26rem", padding: "0 8rem", borderRadius: "4rem", border: `1rem solid ${M3.outline}`, backgroundColor: "transparent", color: M3.ink, fontSize: "13rem" }} />
                </div>
                <div style={{ display: "flex", margin: "8rem -3rem 4rem" }}>
                    <Chip on={r.mode === 0} onClick={() => set(r.id, "mode", 0)}>{t("Dauerstreife", "Continuous")}</Chip>
                    <Chip on={r.mode === 1} onClick={() => set(r.id, "mode", 1)}>{t("Fahrplan", "Timetable")}</Chip>
                </div>
                <div style={{ display: "flex", margin: "0 -3rem 4rem" }}>
                    <Chip on={r.shape === 0} onClick={() => set(r.id, "shape", 0)}>{t("Rundkurs", "Loop")}</Chip>
                    <Chip on={r.shape === 1} onClick={() => set(r.id, "shape", 1)}>{t("Hin und zurück", "There and back")}</Chip>
                    <Chip on={r.shape === 2} onClick={() => set(r.id, "shape", 2)}>{t("Endet an der Wache", "Ends at station")}</Chip>
                </div>
                <div style={{ fontSize: "13rem", color: M3.ink2 }}>{t("Streifenart", "Patrol style")}</div>
                <div style={{ display: "flex", margin: "2rem -3rem 4rem" }}>
                    <Chip on={r.style === 0} onClick={() => set(r.id, "style", 0)}>{t("Normal", "Normal")}</Chip>
                    <Chip on={r.style === 1} onClick={() => set(r.id, "style", 1)}>{t("Langsam", "Slow")}</Chip>
                    <Chip on={r.style === 2} onClick={() => set(r.id, "style", 2)}>{t("Blaulicht (Dauerlicht)", "Steady blue lights")}</Chip>
                </div>
                <div style={{ fontSize: "13rem", color: M3.ink2 }}>{t("Für Einsätze abziehen", "Can be pulled to calls")}</div>
                <div style={{ display: "flex", margin: "2rem -3rem 4rem" }}>
                    <Chip on={r.calls === 0} onClick={() => set(r.id, "calls", 0)}>{t("Alle", "Any")}</Chip>
                    <Chip on={r.calls === 1} onClick={() => set(r.id, "calls", 1)}>{t("Nur dringend", "Urgent only")}</Chip>
                    <Chip on={r.calls === 2} onClick={() => set(r.id, "calls", 2)}>{t("Nie", "Never")}</Chip>
                </div>
                {r.mode === 1 && <Stepper label={t("Abfahrt alle", "Departure every")} value={r.interval} text={`${r.interval} h`} onChange={v => set(r.id, "interval", v)} />}
                {r.mode === 1 && <div style={{ fontSize: "13rem", color: M3.ink2, padding: "2rem 0 4rem" }}>
                    {t("Fahrplan: ", "Timetable: ")}{departures(r.from, r.to, r.interval).map(hh).join(" · ")}</div>}
                <Stepper label={t("Betrieb ab", "Runs from")} value={r.from} text={hh(r.from)} onChange={v => set(r.id, "from", v)} />
                <Stepper label={t("Betrieb bis", "Runs until")} value={r.to} text={allDay ? t("ganztags", "all day") : hh(r.to)} onChange={v => set(r.id, "to", v)} />
                <Stepper label={t(`Standard-Haltezeit (${r.stops} Halte)`, `Default stop time (${r.stops} stops)`, `Arrêt par défaut (${r.stops} arrêts)`, `Parada por defecto (${r.stops} paradas)`)}
                    value={r.stop} text={`${r.stop} min`} onChange={v => set(r.id, "stop", r.stop + (v - r.stop) * 5)} />
                <div style={{ fontSize: "13rem", color: M3.ink2, margin: "4rem 0" }}>
                    {t(`Unterbrochen ${r.interrupts}× · ausgefallen ${r.missed}× · Kosten ${money(r.costDay)}/Tag`, `Interrupted ${r.interrupts}× · missed ${r.missed}× · cost ${money(r.costDay)}/day`,
                        `Interrompue ${r.interrupts}× · annulée ${r.missed}× · coût ${money(r.costDay)}/jour`, `Interrumpida ${r.interrupts}× · perdida ${r.missed}× · coste ${money(r.costDay)}/día`)}
                </div>
                {<div style={{ fontSize: "13rem", color: M3.ink2, margin: "4rem 0" }}>
                    <div style={{ fontWeight: 700, color: M3.ink }}>{t(`Deckt ${r.covers} Brennpunkte ab`, `Covers ${r.covers} hotspots`, `Couvre ${r.covers} points chauds`, `Cubre ${r.covers} puntos calientes`)}</div>
                    {r.gaps.map(g => <div key={g.idx} style={{ display: "flex", alignItems: "center", justifyContent: "space-between", padding: "2rem 0" }}>
                        <span onClick={() => trigger(G, "jump", g.idx)} style={{ cursor: "pointer", color: "#ffb4ab" }}>{t("Nicht abgedeckt: ", "Missed: ", "Manqué : ", "Sin cubrir: ")}{`${g.name} · ${g.crime} %`}</span>
                        <button onClick={() => trigger(G, "addStop", r.id, g.idx)} style={{ height: "26rem", padding: "0 10rem", borderRadius: "13rem", border: `1rem solid ${M3.outline}`, backgroundColor: "transparent", color: M3.primary, fontSize: "12rem", fontWeight: 700 }}>
                            + {t("Halt", "Stop", "Arrêt", "Parada")}</button>
                    </div>)}
                </div>}
                {r.trend.length > 1 && <div style={{ fontSize: "12rem", color: M3.ink2 }}>{t("Kriminalität entlang der Route, letzte 24 h", "Crime along the route, last 24 h")}<Spark values={r.trend} color={r.color} /></div>}
                <div style={{ display: "flex", marginTop: "8rem" }}>
                    <button onClick={() => trigger(G, "edit", r.id)} style={{ flex: 2, marginRight: "8rem", height: "36rem", borderRadius: "18rem", border: "none", backgroundColor: M3.primary, color: M3.onPrimary, fontSize: "14rem", fontWeight: 700 }}>
                        {t("Auf Karte bearbeiten", "Edit on map")}</button>
                    <button disabled={full} onClick={() => trigger(G, "duplicate", r.id)} style={{ flex: 1, marginRight: "8rem", height: "36rem", borderRadius: "18rem", border: `1rem solid ${M3.outline}`, backgroundColor: "transparent", color: full ? M3.ink2 : M3.primary, fontSize: "14rem", fontWeight: 700 }}>
                        {t("Duplizieren", "Duplicate")}</button>
                    <button onClick={() => trigger(G, "remove", r.id)} style={{ flex: 1, height: "36rem", borderRadius: "18rem", border: `1rem solid ${M3.error}`, backgroundColor: "transparent", color: M3.error, fontSize: "14rem", fontWeight: 700 }}>
                        {t("Löschen", "Delete")}</button>
                </div>
            </div>}
        </div>
    );
};

// Palette order matches PatrolRoutes.Palette (C#); the C# side wraps the index.
const PALETTE = ["#2f6fde", "#d23c3c", "#1f9d55", "#e08a00", "#8e44ad", "#00a5a8", "#d6338a", "#6b7280"];

export const PatrolSection = (p: { maxRoutes: number; carLimit: number; assigned: number; costDay: number; editing: boolean; hotspots: boolean; alerts: { idx: number; name: string; crime: number }[]; routes: Route[] }) => {
    const [night, setNight] = useState(false);
    const lang = useLang(), t = (de: string, en: string, fr?: string, es?: string) => tr(lang, de, en, fr, es);
    const full = p.routes.length >= p.maxRoutes;
    return (
        <PanelSection>
            <div style={{ display: "flex", alignItems: "center", padding: "4rem 0" }}>
                <div style={{ flex: 1 }}>
                    <div style={{ fontSize: "16rem", fontWeight: 700, color: M3.ink }}>{t("Streifenrouten", "Patrol routes")}</div>
                    <div style={{ fontSize: "13rem", color: M3.ink2 }}>
                        {t(`${p.routes.length}/${p.maxRoutes} Routen · ${p.assigned}/${p.carLimit} Wagen · ${money(p.costDay)}/Tag`,
                            `${p.routes.length}/${p.maxRoutes} routes · ${p.assigned}/${p.carLimit} cars · ${money(p.costDay)}/day`,
                            `${p.routes.length}/${p.maxRoutes} itinéraires · ${p.assigned}/${p.carLimit} voitures · ${money(p.costDay)}/jour`,
                            `${p.routes.length}/${p.maxRoutes} rutas · ${p.assigned}/${p.carLimit} coches · ${money(p.costDay)}/día`)}
                    </div>
                </div>
                <button disabled={full || p.editing} onClick={() => trigger(G, "add")}
                    title={full ? t("Maximale Anzahl Routen für diese Wache erreicht", "This station has reached its route limit") : ""}
                    style={{ height: "36rem", padding: "0 16rem", borderRadius: "18rem", border: "none", fontSize: "14rem", fontWeight: 700,
                        backgroundColor: full ? M3.track : M3.primary, color: full ? M3.ink2 : M3.onPrimary }}>+ {t("Neue Route", "New route")}</button>
            </div>
            <div style={{ display: "flex", alignItems: "center", justifyContent: "space-between", padding: "4rem 0" }}>
                <span style={{ fontSize: "14rem", color: M3.ink }}>{t("Brennpunkte auf der Karte", "Hotspots on the map")}</span>
                <Switch on={p.hotspots} label={t("Brennpunkte", "Hotspots")} onClick={() => trigger(G, "hotspots", !p.hotspots)} />
            </div>
            <div style={{ fontSize: "12rem", color: M3.ink2 }}>{t("Automatische Route aus Brennpunkten:", "Auto route from hotspots:")}</div>
            <div style={{ display: "flex", margin: "4rem -3rem 6rem" }}>
                <Chip on={false} onClick={() => !full && !p.editing && trigger(G, "auto", 0 + (night ? 10 : 0))}>{t("Bahnhöfe", "Stations")}</Chip>
                <Chip on={false} onClick={() => !full && !p.editing && trigger(G, "auto", 1 + (night ? 10 : 0))}>{t("Firmen", "Firms")}</Chip>
                <Chip on={false} onClick={() => !full && !p.editing && trigger(G, "auto", 2 + (night ? 10 : 0))}>{t("Schlimmste", "Worst crime")}</Chip>
                <Chip on={false} onClick={() => !full && !p.editing && trigger(G, "auto", 3 + (night ? 10 : 0))}>{t("Posten Bahnhof", "Station post")}</Chip>
            </div>
            <div style={{ display: "flex", alignItems: "center", justifyContent: "space-between", padding: "0 0 6rem" }}>
                <span style={{ fontSize: "13rem", color: M3.ink2 }}>{t("Nur nachts (22–06 Uhr)", "Night only (22–06)")}</span>
                <Switch on={night} label={t("Nachts", "Night")} onClick={() => setNight(!night)} />
            </div>
            {p.alerts.length > 0 && <div role="alert" style={{ padding: "6rem 8rem", marginBottom: "6rem", borderRadius: "8rem", backgroundColor: "rgba(255,180,171,0.12)" }}>
                <div style={{ fontSize: "13rem", fontWeight: 700, color: M3.error }}>{t("Brennpunkte ohne Streife", "Hotspots without patrol")}</div>
                {p.alerts.map(a => <div key={a.idx} onClick={() => trigger(G, "jump", a.idx)} style={{ fontSize: "13rem", color: M3.ink, cursor: "pointer" }}>{`${a.name} · ${a.crime} %`}</div>)}
            </div>}
            {p.routes.length === 0 && <div style={{ fontSize: "13rem", color: M3.ink2, padding: "4rem 0 8rem" }}>
                {t("Ohne Route fährt diese Wache keine Streife: Wagen warten auf Einsätze und die Kriminalität steigt.",
                    "Without a route this station does not patrol: cars wait for calls and crime goes up.")}</div>}
            {p.assigned > p.carLimit && <div role="alert" style={{ fontSize: "13rem", fontWeight: 700, color: M3.error }}>
                {t("Mehr Wagen eingeplant als die Wache hat", "More cars planned than the station has")}</div>}
            {p.routes.map(r => <RouteCard key={r.id} r={r} t={t} limit={p.carLimit} full={full || p.editing} />)}
        </PanelSection>
    );
};
