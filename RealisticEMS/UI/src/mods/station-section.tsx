import { trigger } from "cs2/api";
import { tr, useLang } from "./i18n";
import { PanelSection, PanelSectionRow } from "cs2/ui";
import { useEffect, useRef, useState } from "react";

// Rendered for RealisticEMS.StationCallsignSection (C#): station callsign, 1-8 letters/digits, empty = number.
// slots > 0 adds the ambulance slider (StationFleetSystem): fire station = ambulances vs. fire engines, depot = ambulances on duty.
// Material 3 dark scheme, same tokens as .shell.dark in ems-panel.module.scss (the game's info panel is dark).
export const M3 = { primary: "#aac7ff", onPrimary: "#0a305f", track: "#3e4759", ink: "#e2e2e9", ink2: "#c4c6d0", outline: "#8e9099", error: "#ffb4ab", onError: "#690005" };

// M3 outlined text field: label notched into the top border, primary outline while focused.
const CallsignField = ({ label, value, onSave }: { label: string; value: string; onSave: (v: string) => void }) => {
    const [v, setV] = useState(value);
    const [focus, setFocus] = useState(false);
    useEffect(() => setV(value), [value]);
    const latest = useRef(value); latest.current = value;
    // C# ignores a callsign another station already has: show the real value again after the round trip
    const save = () => { if (v !== value) { onSave(v); setTimeout(() => setV(latest.current), 300); } };
    return (
        <div style={{ position: "relative", padding: "10rem 0 6rem" }}>
            <span style={{ position: "absolute", left: "12rem", top: "2rem", padding: "0 4rem", fontSize: "12rem", lineHeight: "16rem",
                color: focus ? M3.primary : M3.ink2, backgroundColor: "rgba(30,34,39,1)" }}>{label}</span>
            <input value={v} maxLength={10} placeholder="1-10" aria-label={label}
                style={{ width: "100%", height: "48rem", padding: "0 16rem", borderRadius: "4rem", fontSize: "18rem", fontWeight: 700,
                    letterSpacing: "2rem", textTransform: "uppercase", color: M3.ink, backgroundColor: "transparent",
                    border: focus ? `2rem solid ${M3.primary}` : `1rem solid ${M3.outline}` }}
                onFocus={() => setFocus(true)} onBlur={() => { setFocus(false); save(); }}
                onChange={e => setV(e.target.value.toUpperCase().replace(/[^A-Z0-9-]/g, "").slice(0, 10))}
                onKeyDown={e => e.key === "Enter" && save()} />
        </div>
    );
};

export const StationSection = (p: {
    callsign: string; ambCallsign: string; slots: number; ambulances: number; fire: boolean; livery: number; volunteer: boolean; volunteerCut: number; ambCost: number; nawOk: boolean; naw: number; nefOk: boolean;
    bedMax: number; beds: number; nefMax: number; nef: number; carMax: number; cars: number;
    areas: string; heliDebug: boolean; heliStatus: string;
}) => {
    const lang = useLang(), t = (de: string, en: string, fr?: string, es?: string) => tr(lang, de, en, fr, es);
    return (
        <PanelSection>
            <CallsignField label={t("Funkkennung", "Callsign")} value={p.callsign} onSave={v => trigger("StationCallsignSection", "set", v)} />
            <div style={{ display: "flex", padding: "2rem 0 6rem" }}>
                {[["generate", t("Kennung erzeugen", "Generate callsign")], ["generateAll", t("Alle Wachen benennen", "Rename all stations")]].map(([a, l], i) =>
                    <button key={a} onClick={() => trigger("StationCallsignSection", a)}
                        style={{ flex: 1, marginLeft: i ? "8rem" : 0, height: "36rem", borderRadius: "18rem", border: `1rem solid ${M3.outline}`, fontSize: "14rem", fontWeight: 600,
                            backgroundColor: "transparent", color: M3.primary }}>{l}</button>)}
            </div>
            {p.fire && p.slots > 0 && <CallsignField label={t("Funkkennung RTW", "Ambulance callsign")} value={p.ambCallsign}
                onSave={v => trigger("StationCallsignSection", "setAmb", v)} />}
            {p.slots > 0 && <FleetSlider slots={p.slots} value={p.ambulances} action="setAmbulances"
                labels={[t("Rettungswagen", "Ambulances"), p.fire ? t("Löschfahrzeuge", "Fire engines") : t("Außer Dienst", "Off duty")]} />}
            {p.bedMax > 0 && <FleetSlider slots={p.bedMax} value={p.beds} action="setBeds" h={28}
                labels={[t("Betten", "Beds"), t("Gesperrt", "Closed")]} />}
            {p.nefMax > 0 && <FleetSlider slots={p.nefMax} value={p.nef} action="setNef"
                labels={[t("Notarzt (NEF)", "Emergency doctors"), t("Außer Dienst", "Off duty")]} />}
            {p.carMax > 0 && <FleetSlider slots={p.carMax} value={p.cars} action="setCars"
                labels={[t("Streifenwagen", "Patrol cars"), t("Außer Dienst", "Off duty")]} />}
            <AreaPicker data={p.areas} />
            {p.fire && <PanelSectionRow left={t("Freiwillige Feuerwehr", "Volunteer fire station")}
                right={<Switch on={p.volunteer} label={t("Freiwillige Feuerwehr", "Volunteer fire station")}
                    onClick={() => trigger("StationCallsignSection", "setVolunteer", !p.volunteer)} />} />}
            {p.fire && p.volunteer && <div style={{ fontSize: "14rem", opacity: 0.8, padding: "0 0 8rem" }}>
                {t(`Unterhalt −${p.volunteerCut} % · rückt verzögert aus`, `Upkeep −${p.volunteerCut}% · delayed turnout`, `Entretien −${p.volunteerCut} % · départ retardé`, `Mantenimiento −${p.volunteerCut} % · salida retrasada`)}
                {p.ambCost > 0 && <div>{t(`RTW hauptamtlich: je +${p.ambCost} % Unterhalt, rückt sofort aus`, `Ambulances have paid crews: +${p.ambCost}% upkeep each, leave at once`,
                    `Ambulances avec équipages salariés : +${p.ambCost} % d'entretien chacune, départ immédiat`, `Ambulancias con dotación profesional: +${p.ambCost} % de mantenimiento cada una, salen al momento`)}</div>}</div>}
            {(p.slots > 0 || p.nefMax > 0) && <SchemePicker value={p.livery} fire={p.fire && p.slots > 0} />}
            {p.nawOk && <PanelSectionRow left="NAW (Notarzt-RTW)"
                right={<Switch on={p.naw === 1} label="NAW (Notarzt-RTW)"
                    onClick={() => trigger("StationCallsignSection", "setNaw", p.naw === 1 ? 0 : 1)} />} />}
            {p.nawOk && p.nefOk && <PanelSectionRow left="NEF (Notarzt-Fahrzeug)"
                right={<Switch on={p.naw === 2} label="NEF (Notarzt-Fahrzeug)"
                    onClick={() => trigger("StationCallsignSection", "setNaw", p.naw === 2 ? 0 : 2)} />} />}
            {p.heliDebug && <div style={{ padding: "8rem 0" }}>
                <button onClick={() => trigger("StationCallsignSection", "heliCritical")}
                    style={{ width: "100%", height: "40rem", borderRadius: "20rem", border: "none", fontSize: "16rem", fontWeight: 700,
                        backgroundColor: M3.error, color: M3.onError }}>
                    {t("Debug: Patient kritisch → RTH-Verlegung", "Debug: patient critical → helicopter transfer")}
                </button>
                {p.heliStatus && <div style={{ fontSize: "14rem", opacity: 0.8, marginTop: "6rem" }}>{p.heliStatus}</div>}
            </div>}
        </PanelSection>
    );
};

// Vehicle colour scheme dropdown. Value = index; swatches and order as StationFleetSystem.Schemes (C#). The list opens
// inline: the info panel clips popups, and Gameface has no native <select>.
const SchemePicker = ({ value, fire }: { value: number; fire: boolean }) => {
    const lang = useLang(), t = (de: string, en: string, fr?: string, es?: string) => tr(lang, de, en, fr, es);
    const [open, setOpen] = useState(false);
    const SCHEMES: [string, string[]][] = [
        [t("Standard", "Standard", "Standard", "Estándar"), []],
        [t("Feuerwehr-Rot", "Fire brigade red"), ["#c7120f", "#f2f2f2", "#f2bf1a"]],
        [t("Wiener Farben", "Vienna ambulance colours", "Couleurs des ambulances de Vienne", "Colores de ambulancia de Viena"), ["#f2f2f2", "#e61a14", "#1a33a6"]],
        [t("Weiß-Orange", "White-Orange"), ["#f2f2f2", "#ff5a14", "#1c2f6b"]],
        [t("Weiß-Rot", "White-Red"), ["#f2f2f2", "#c8102e", "#6e7276"]],
        [t("Weiß-Neongelb", "White-Lime"), ["#f2f2f2", "#c8e600", "#a3141e"]],
        [t("Gelb-Rot", "Yellow-Red"), ["#f5e600", "#e32119", "#007a3d"]],
        [t("Gelb-Grün", "Yellow-Green"), ["#d2eb1e", "#00703c", "#f2f2f2"]],
        [t("Weiß-Grün", "White-Green"), ["#f2f2f2", "#0b5130", "#0b5130"]],
    ];
    const label = t("Fahrzeugfarben", "Vehicle colours");
    const row = (i: number) => <>
        <span style={{ flex: 1, textAlign: "left" }}>{SCHEMES[i][0]}</span>
        {SCHEMES[i][1].map((c, n) => <span key={n} style={{ width: "16rem", height: "16rem", marginLeft: "4rem", borderRadius: "8rem", backgroundColor: c, border: `1rem solid ${M3.outline}` }} />)}
    </>;
    const style: React.CSSProperties = { display: "flex", alignItems: "center", width: "100%", height: "36rem", padding: "0 12rem", fontSize: "14rem", fontWeight: 600, color: M3.ink };
    return (
        <div style={{ padding: "4rem 0 8rem" }}>
            <div style={{ fontSize: "14rem", color: M3.ink2, marginBottom: "4rem" }}>{label}</div>
            <button aria-label={label} aria-expanded={open} onClick={() => setOpen(!open)}
                style={{ ...style, borderRadius: "4rem", border: `1rem solid ${open ? M3.primary : M3.outline}`, backgroundColor: "transparent" }}>
                {row(SCHEMES[value] ? value : 0)}
                <span style={{ marginLeft: "12rem" }}>{open ? "▲" : "▼"}</span>
            </button>
            {open && <div role="listbox" aria-label={label}>
                {SCHEMES.map((_, i) => (i !== 1 || fire) && <button key={i} role="option" aria-selected={i === value}
                    onClick={() => { trigger("StationCallsignSection", "setLivery", i); setOpen(false); }}
                    style={{ ...style, border: "none", backgroundColor: i === value ? M3.track : "transparent" }}>{row(i)}</button>)}
            </div>}
        </div>
    );
};

// Emergency service area of the station (C#: EmsAreas), picked per service: a fire station can run its ambulances for another
// area than its engines. "Automatic" = the area the station stands in. Hidden while no area is drawn.
type AreaData = { areas: { index: number; version: number; name: string; here: boolean }[]; services: { id: number; index: number; version: number }[] };
const AreaPicker = ({ data }: { data: string }) => {
    const lang = useLang(), t = (de: string, en: string) => tr(lang, de, en);
    if (!data) return null;
    const { areas, services } = JSON.parse(data) as AreaData;
    const labels = [t("Einsatzgebiet Rettungswagen", "Service area: ambulances"), t("Einsatzgebiet Löschfahrzeuge", "Service area: fire engines"), t("Einsatzgebiet Polizei", "Service area: police")];
    const here = areas.find(a => a.here);
    const auto = `${t("Automatisch", "Automatic")} (${here ? here.name : t("kein Gebiet", "no area")})`;
    return <>{services.map(s => (
        <div key={s.id} style={{ padding: "4rem 0 8rem" }}>
            <div style={{ fontSize: "14rem", color: M3.ink2, marginBottom: "2rem" }}>{labels[s.id]}</div>
            <div role="radiogroup" aria-label={labels[s.id]} style={{ display: "flex", flexWrap: "wrap" }}>
                {[{ index: 0, version: 0, name: auto }, ...areas].map(a => {
                    const on = a.index === s.index && a.version === s.version;
                    return <button key={`${a.index}:${a.version}`} role="radio" aria-checked={on}
                        onClick={() => trigger("StationCallsignSection", "setArea", s.id, a.index, a.version)}
                        style={{ height: "32rem", padding: "0 12rem", margin: "4rem 8rem 0 0", borderRadius: "8rem", fontSize: "14rem", fontWeight: 600,
                            border: `1rem solid ${on ? M3.primary : M3.outline}`, backgroundColor: on ? M3.primary : "transparent", color: on ? M3.onPrimary : M3.ink }}>{a.name}</button>;
                })}
            </div>
        </div>))}</>;
};

// Material 3 expressive slider: two rounded tracks split by a thin bar handle with a gap on each side.
// No CSS gap/calc in Gameface, so the gaps are margins and the tracks share the rest by flex-grow.
const BAR = 4, GAP = 6, INNER = 6; // rem; track height h is per slider, corner radius h/2
const track = (grow: number, left: boolean, on: boolean, h: number): React.CSSProperties => { const R = h / 2; return {
    flexGrow: grow, flexBasis: 0, height: `${h}rem`, display: "flex", alignItems: "center", overflow: "hidden",
    justifyContent: left ? "flex-start" : "flex-end", padding: `0 ${R / 1.5}rem`,
    backgroundColor: on ? M3.primary : M3.track, color: on ? M3.onPrimary : M3.ink,
    fontSize: h < 36 ? "15rem" : "18rem", fontWeight: 700,
    borderRadius: left ? `${R}rem ${INNER}rem ${INNER}rem ${R}rem` : `${INNER}rem ${R}rem ${R}rem ${INNER}rem`,
}; };

const FleetSlider = ({ slots, value, labels, action, h = 40 }: { slots: number; value: number; labels: string[]; action: string; h?: number }) => {
    const [v, setV] = useState(value);
    const ref = useRef<HTMLDivElement>(null);
    const dragging = useRef(false);
    useEffect(() => { if (!dragging.current) setV(value); }, [value]);
    const at = (x: number) => {
        const r = ref.current!.getBoundingClientRect();
        return Math.round(Math.max(0, Math.min(1, (x - r.left) / r.width)) * slots);
    };
    const down = (e: React.MouseEvent) => {
        dragging.current = true;
        let cur = at(e.clientX);
        setV(cur);
        const move = (ev: MouseEvent) => { cur = at(ev.clientX); setV(cur); };
        const up = () => {
            dragging.current = false;
            window.removeEventListener("mousemove", move);
            window.removeEventListener("mouseup", up);
            trigger("StationCallsignSection", action, cur);
        };
        window.addEventListener("mousemove", move);
        window.addEventListener("mouseup", up);
    };
    const rest = slots - v;
    return (
        <div style={{ padding: "8rem 0 12rem" }}>
            <div style={{ display: "flex", justifyContent: "space-between", fontSize: "14rem", opacity: 0.8, marginBottom: "8rem" }}>
                <span>{labels[0]}</span><span>{labels[1]}</span>
            </div>
            <div ref={ref} onMouseDown={down} role="slider" aria-valuemin={0} aria-valuemax={slots} aria-valuenow={v} aria-label={labels[0]}
                style={{ display: "flex", alignItems: "center", height: `${h + 16}rem` }}>
                {v > 0 && <div style={track(v, true, true, h)}>{v}</div>}
                <div style={{ width: `${BAR}rem`, height: `${h + 16}rem`, borderRadius: `${BAR / 2}rem`, backgroundColor: M3.primary,
                    marginLeft: v > 0 ? `${GAP}rem` : 0, marginRight: rest > 0 ? `${GAP}rem` : 0 }} />
                {rest > 0 && <div style={track(rest, false, false, h)}>{rest}</div>}
            </div>
        </div>
    );
};

// Material 3 switch: primary track + on-primary handle when on, outlined when off.
export const Switch = ({ on, label, onClick }: { on: boolean; label: string; onClick: () => void }) => (
    <div role="switch" aria-checked={on} aria-label={label} onClick={onClick}
        style={{ width: "52rem", height: "32rem", borderRadius: "16rem", display: "flex", alignItems: "center",
            justifyContent: on ? "flex-end" : "flex-start", padding: "0 4rem",
            backgroundColor: on ? M3.primary : M3.track, border: on ? "none" : `2rem solid ${M3.outline}` }}>
        <div style={{ width: on ? "24rem" : "16rem", height: on ? "24rem" : "16rem", margin: on ? 0 : "0 4rem",
            borderRadius: "12rem", backgroundColor: on ? M3.onPrimary : M3.outline }} />
    </div>
);
