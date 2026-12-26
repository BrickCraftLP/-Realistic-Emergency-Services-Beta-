import { trigger } from "cs2/api";
import { useEffect, useRef, useState } from "react";
import styles from "./detail.module.scss";
import { Tiles } from "./detail-sections";
import { Lang, tr, useLang } from "./i18n";
import { M3, Switch } from "./station-section";

// City drawn with the city tool (CityAreaSection.cs): statistics, sharing of ambulances, color.
type City = {
    stations: number; free: number; total: number; hospitals: number; beds: number; bedsFree: number; calls: number;
    id: number; share: boolean; shareHospitals: boolean; receive: boolean; reserve: number; maxReserve: number; color: number;
    others: { index: number; version: number; name: string; on: boolean; receives: boolean }[];
};
const send = (action: string, ...args: any[]) => trigger("CityAreaSection", action, ...args);

const Row = ({ label, hint, on, action }: { label: string; hint: string; on: boolean; action: string }) => (
    <div className={styles.row} style={{ padding: "8rem 4rem" }}>
        <div className={styles.grow} style={{ marginRight: "12rem" }}>
            <div style={{ fontSize: "14rem", fontWeight: 700 }}>{label}</div>
            <div className={styles.support}>{hint}</div>
        </div>
        <Switch on={on} label={label} onClick={() => send(action, !on)} />
    </div>
);

const Step = ({ sign, label, off, onClick }: { sign: string; label: string; off: boolean; onClick: () => void }) => (
    <button aria-label={label} disabled={off} onClick={onClick}
        style={{ width: "36rem", height: "36rem", borderRadius: "18rem", fontSize: "18rem", fontWeight: 700, border: `1rem solid ${M3.outline}`,
            backgroundColor: "transparent", color: M3.primary, opacity: off ? 0.4 : 1 }}>{sign}</button>
);

// Material colors, five a row.
const SWATCHES = [
    [0xf44336, 0xe91e63, 0x9c27b0, 0x673ab7, 0x3f51b5],
    [0x4caf50, 0x009688, 0x00bcd4, 0x03a9f4, 0x2196f3],
    [0x8bc34a, 0xcddc39, 0xffeb3b, 0xffc107, 0xff9800],
    [0x000000, 0x607d8b, 0x9e9e9e, 0x795548, 0xff5722],
];
const hex = (c: number) => "#" + (0x1000000 + c).toString(16).slice(1);

const hueOf = (c: number) => {
    const r = c >> 16, g = (c >> 8) & 255, b = c & 255, max = Math.max(r, g, b), d = max - Math.min(r, g, b);
    if (!d) return 0;
    const h = max === r ? (g - b) / d : max === g ? 2 + (b - r) / d : 4 + (r - g) / d;
    return (h * 60 + 360) % 360;
};
// Full color at this hue, as bright as the swatches.
const fromHue = (h: number) => {
    const part = (n: number) => { const k = (n + h / 30) % 12; return Math.round(255 * (0.55 - 0.36 * Math.max(-1, Math.min(k - 3, 9 - k, 1)))); };
    return (part(0) << 16) | (part(8) << 8) | part(4);
};

const HueSlider = ({ color, label, onPick }: { color: number; label: string; onPick: (c: number) => void }) => {
    const track = useRef<HTMLDivElement>(null);
    const drag = useRef(false);
    const [hue, setHue] = useState(hueOf(color));
    useEffect(() => { if (!drag.current) setHue(hueOf(color)); }, [color]);
    const at = (x: number) => {
        const r = track.current!.getBoundingClientRect();
        const h = Math.round(Math.max(0, Math.min(1, (x - r.left) / r.width)) * 359);
        setHue(h);
        onPick(fromHue(h));
    };
    useEffect(() => {
        const move = (e: MouseEvent) => { if (drag.current) at(e.clientX); };
        const up = () => { drag.current = false; };
        window.addEventListener("mousemove", move);
        window.addEventListener("mouseup", up);
        return () => { window.removeEventListener("mousemove", move); window.removeEventListener("mouseup", up); };
    });
    return (
        <div ref={track} role="slider" aria-label={label} aria-valuemin={0} aria-valuemax={359} aria-valuenow={hue}
            onMouseDown={e => { drag.current = true; at(e.clientX); }}
            style={{ position: "relative", height: "16rem", margin: "12rem 12rem", borderRadius: "8rem",
                backgroundImage: "linear-gradient(to right, #f22, #ff2 17%, #2f2 33%, #2ff 50%, #22f 67%, #f2f 83%, #f22)" }}>
            <div style={{ position: "absolute", left: `${hue / 3.59}%`, top: "-4rem", width: "24rem", height: "24rem", marginLeft: "-12rem",
                borderRadius: "12rem", border: `3rem solid ${M3.ink}`, backgroundColor: hex(fromHue(hue)) }} />
        </div>
    );
};

const TextButton = ({ label, onClick }: { label: string; onClick: () => void }) => (
    <button onClick={onClick} style={{ height: "32rem", padding: "0 12rem", marginLeft: "8rem", borderRadius: "16rem", border: "none",
        backgroundColor: "transparent", color: M3.primary, fontSize: "14rem", fontWeight: 700 }}>{label}</button>
);

// Swatches and hue slider. Picks show on the map at once; Cancel brings the color from before back.
const ColorPicker = ({ color, lang }: { color: number; lang: Lang }) => {
    const t = (de: string, en: string) => tr(lang, de, en);
    const [before, setBefore] = useState<number | null>(null); // null = closed
    const pick = (c: number) => send("setColor", c);
    if (before === null)
        return (
            <div className={styles.row} style={{ padding: "8rem 4rem" }}>
                <div className={styles.grow} style={{ marginRight: "12rem", fontSize: "14rem", fontWeight: 700 }}>{t("Farbe", "Color")}</div>
                <button aria-label={t("Farbe wählen:", "Choose a color:")} onClick={() => setBefore(color)}
                    style={{ width: "32rem", height: "32rem", borderRadius: "16rem", backgroundColor: hex(color), border: `3rem solid ${M3.ink}` }} />
            </div>
        );
    return (
        <div style={{ padding: "12rem", marginTop: "8rem", borderRadius: "8rem", border: `1rem solid ${M3.outline}` }}>
            <div style={{ fontSize: "16rem", fontWeight: 700, marginBottom: "12rem" }}>{t("Farbe wählen:", "Choose a color:")}</div>
            <div role="radiogroup" aria-label={t("Farbe", "Color")}>
                {SWATCHES.map(row => <div key={row[0]} style={{ display: "flex", justifyContent: "space-between", marginBottom: "8rem" }}>
                    {row.map(x => <button key={x} role="radio" aria-checked={x === color} aria-label={hex(x)} onClick={() => pick(x)}
                        style={{ width: "40rem", height: "40rem", borderRadius: "20rem", backgroundColor: hex(x), border: `3rem solid ${x === color ? M3.ink : "transparent"}` }} />)}
                </div>)}
            </div>
            <HueSlider color={color} label={t("Farbton", "Hue")} onPick={c => { if (c !== color) pick(c); }} />
            <div style={{ display: "flex", justifyContent: "flex-end" }}>
                <TextButton label={t("Abbrechen", "Cancel")} onClick={() => { pick(before); setBefore(null); }} />
                <TextButton label={t("Fertig", "Done")} onClick={() => setBefore(null)} />
            </div>
        </div>
    );
};

export const CitySection = ({ data }: { data: string }) => {
    const lang = useLang(), t = (de: string, en: string) => tr(lang, de, en);
    if (!data) return null;
    const c = JSON.parse(data) as City;
    const all = c.others.every(o => !o.on);
    return <div className={styles.window}>
        <Tiles items={[
            { label: t("RTW frei", "Ambulances free"), value: `${c.free} / ${c.total}` },
            { label: t("Offene Einsätze", "Open calls"), value: `${c.calls}` },
            { label: t("Rettungswachen", "Ambulance stations"), value: `${c.stations}` },
            { label: t("Krankenhäuser", "Hospitals"), value: `${c.hospitals}` },
            { label: t("Betten frei", "Beds free"), value: `${c.bedsFree} / ${c.beds}` },
        ]} />
        <Row label={t("RTW teilen", "Share ambulances")} hint={t("RTW helfen in Städten, die Hilfe annehmen.", "Ambulances help in cities that receive.")} on={c.share} action="setShare" />
        {c.share && <>
            <div className={styles.row} style={{ padding: "4rem" }}>
                <div className={styles.grow} style={{ marginRight: "12rem" }}>
                    <div style={{ fontSize: "14rem", fontWeight: 700 }}>{t("Reserve", "Reserve")}</div>
                    <div className={styles.support}>{t("So viele freie RTW bleiben immer hier.", "This many free ambulances always stay here.")}</div>
                </div>
                <Step sign="−" label={t("Weniger Reserve", "Smaller reserve")} off={c.reserve <= 0} onClick={() => send("setReserve", c.reserve - 1)} />
                <b style={{ width: "36rem", textAlign: "center", fontSize: "16rem" }}>{`${c.reserve}`}</b>
                <Step sign="+" label={t("Mehr Reserve", "Larger reserve")} off={c.reserve >= c.maxReserve} onClick={() => send("setReserve", c.reserve + 1)} />
            </div>
        </>}
        <Row label={t("Krankenhäuser teilen", "Share hospitals")} hint={t("RTW anderer Städte dürfen Patienten in unsere Krankenhäuser bringen.", "Ambulances of other cities may bring patients to our hospitals.")} on={c.shareHospitals} action="setShareHospitals" />
        {(c.share || c.shareHospitals) && c.others.length > 0 && <>
                <div className={styles.head}>{t("Teilt mit", "Shares with")}</div>
                <div style={{ display: "flex", flexWrap: "wrap" }}>
                    {c.others.map(o => <button key={`${o.index}:${o.version}`} role="checkbox" aria-checked={o.on} onClick={() => send("togglePartner", o.index, o.version)}
                        style={{ height: "32rem", padding: "0 12rem", margin: "0 8rem 8rem 0", borderRadius: "8rem", fontSize: "14rem", fontWeight: 600, opacity: o.receives || !c.share ? 1 : 0.6,
                            border: `1rem solid ${o.on ? M3.primary : M3.outline}`, backgroundColor: o.on ? M3.primary : "transparent", color: o.on ? M3.onPrimary : M3.ink }}>
                        {o.receives || !c.share ? o.name : `${o.name} (${t("nimmt nichts an", "not receiving")})`}</button>)}
                </div>
                {all && <div className={styles.support}>{t("Nichts gewählt: alle Städte.", "None chosen: every city.")}</div>}
        </>}
        <Row label={t("Hilfe annehmen", "Receive help")} hint={t("RTW anderer Städte dürfen hier fahren.", "Ambulances of other cities may work here.")} on={c.receive} action="setReceive" />
        <ColorPicker key={c.id} color={c.color} lang={lang} />
    </div>;
};
