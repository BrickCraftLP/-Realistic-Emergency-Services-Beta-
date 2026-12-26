import { Entity, selectedInfo } from "cs2/bindings";
import styles from "./detail.module.scss";
import { Lang, tr, useLang } from "./i18n";
import { openWards, useWardsOn } from "./wards-link";

// Selected-vehicle and selected-hospital windows (CallInfoSection.cs, HospitalSection.cs), Material 3 Expressive on a dark tonal surface.
type Unit = { entity: Entity; callsign: string; status: string; self?: boolean; progress: number; eta: string };
type Stat = { label: string; value: string };
type CallProps = { code: string; level: string; info: string; phase: string; bars: (Stat & { progress: number })[]; stats: Stat[]; units: Unit[] };
type Ward = { name: string; beds: number; patients: number; used: number; limit: number };
type HospitalProps = { id: number; beds: number; used: number; byAmbulance: number; ambulances: number; ambulancesHome: number; accepts: boolean; onRoad: number; roadLimit: number; incoming: Unit[]; wards: Ward[] };

const pct = (p: number) => `${Math.round(Math.max(0, Math.min(1, p)) * 100)}%`;

const Bar = ({ p, hot }: { p: number; hot?: boolean }) => (
    <div className={styles.track} role="progressbar" aria-valuenow={Math.round(p * 100)} aria-valuemin={0} aria-valuemax={100}>
        <div className={hot ? styles.fillHot : styles.fill} style={{ width: pct(p) }} />
    </div>
);

const UnitCard = ({ u, lang }: { u: Unit; lang: Lang }) => (
    <button className={u.self ? styles.unitSelf : styles.unit} onClick={() => selectedInfo.selectEntity(u.entity)}>
        <div className={styles.row}>
            <span className={styles.title}>{u.callsign}</span>
            <span className={styles.meta}>{u.progress >= 1 ? u.status || tr(lang, "Vor Ort", "On scene", "Sur place", "En el lugar") : u.eta}</span>
        </div>
        {u.progress < 1 && u.status && <div className={styles.support}>{u.status}</div>}
        {u.progress >= 0 && u.progress < 1 && <Bar p={u.progress} />}
    </button>
);

export const Tiles = ({ items }: { items: Stat[] }) => (
    <div className={styles.tiles}>{items.map(s => <div key={s.label} className={styles.tile}><b>{s.value}</b><span>{s.label}</span></div>)}</div>
);

export const CallSection = ({ stats = [], bars = [], ...p }: CallProps) => {
    const lang = useLang();
    const lines = p.info ? p.info.split("\n") : [];
    return <div className={styles.window}>
        <div className={styles.hero}>
            <div className={styles.row}>
                <span className={styles.headline}>{p.phase}</span>
                {p.code && <span className={`${styles.code} ${styles["lv" + p.level] ?? ""}`}>{p.code}</span>}
            </div>
            {lines.map((l, i) => <div key={i} className={styles.support}>{l}</div>)}
            {bars.map(b => <div key={b.label} className={styles.step}>
                <div className={styles.row}><span className={styles.grow}>{b.label}</span><b>{b.value}</b></div>
                <Bar p={b.progress} />
            </div>)}
        </div>
        {stats.length > 0 && <Tiles items={stats} />}
        {p.units.length > 0 && <>
            <div className={styles.head}>{tr(lang, "Einheiten im Einsatz", "Units on this call", "Unités engagées", "Unidades en el servicio")}</div>
            {p.units.map(u => <UnitCard key={u.entity.index} u={u} lang={lang} />)}
        </>}
    </div>;
};

export const HospitalSection = (p: HospitalProps) => {
    const lang = useLang(), t = (de: string, en: string, fr: string, es: string) => tr(lang, de, en, fr, es);
    const load = p.used / Math.max(1, p.beds), wardsOn = useWardsOn();
    return <div className={styles.window}>
        <div className={styles.hero}>
            <div className={styles.row}>
                <span className={styles.display}>{pct(load)}</span>
                <span className={p.accepts ? styles.open : styles.closed}>{p.accepts ? t("Nimmt auf", "Admitting", "Admet", "Admite") : t("Voll", "Full", "Complet", "Lleno")}</span>
            </div>
            <div className={styles.support}>{`${p.used} / ${p.beds} ${t("Betten belegt", "beds in use", "lits occupés", "camas ocupadas")}`}</div>
            <Bar p={load} hot={load >= 0.9} />
            <div className={styles.step}>
                <div className={styles.row}><span className={styles.grow}>{t("RTW auf dem Weg", "Ambulances on the way", "Ambulances en route", "Ambulancias en camino")}</span><b>{`${p.onRoad} / ${p.roadLimit}`}</b></div>
                <Bar p={p.onRoad / Math.max(1, p.roadLimit)} hot={p.onRoad >= p.roadLimit} />
            </div>
        </div>
        <Tiles items={[
            { label: t("Betten frei", "Beds free", "Lits libres", "Camas libres"), value: `${Math.max(0, p.beds - p.used)}` },
            { label: t("Per RTW gebracht", "Came by ambulance", "Venus en ambulance", "Llegados en ambulancia"), value: `${p.byAmbulance}` },
            { label: t("RTW in der Wache", "Ambulances home", "Ambulances à la base", "Ambulancias en base"), value: `${p.ambulancesHome} / ${p.ambulances}` },
            { label: t("Unterwegs hierher", "On the way here", "En route vers ici", "De camino aquí"), value: `${p.incoming.length}` },
        ]} />
        {wardsOn && <button className={styles.button} onClick={() => openWards(p.id)}>{t("Stationsplaner öffnen", "Open ward planner", "Ouvrir le plan des services", "Abrir el plan de unidades")}</button>}
        {p.incoming.length > 0 && <>
            <div className={styles.head}>{t("Ankommende Patienten", "Incoming patients", "Patients en route", "Pacientes en camino")}</div>
            {p.incoming.map(u => <UnitCard key={u.entity.index} u={u} lang={lang} />)}
        </>}
        {p.wards.length > 0 && <>
            <div className={styles.head}>{t("Stationen · belegte Betten", "Wards · beds in use", "Services · lits occupés", "Unidades · camas ocupadas")}</div>
            <div className={styles.list}>
                {p.wards.map(w => <div key={w.name} className={styles.ward}>
                    <div className={styles.row}><span className={styles.grow}>{w.name}</span><b>{`${w.patients} / ${w.beds}`}</b><span className={styles.meta}>{`${t("RTW", "Amb.", "Amb.", "Amb.")} ${w.used} / ${w.limit}`}</span></div>
                    <Bar p={w.patients / Math.max(1, w.beds)} hot={w.patients >= w.beds} />
                </div>)}
            </div>
        </>}
    </div>;
};
