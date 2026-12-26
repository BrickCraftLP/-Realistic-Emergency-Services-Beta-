import { useState } from "react";
import { BR_X, BRANCHES, SK_X, BUILD, RP_W, RUN, SKILLS, TIERS, Skill, callsDone, canUnlock, fmt, hasSkill, lastGain, level, missingReq, money, rp, unlock, useEco } from "./economy";
import { BY, hospitalRunning, wardAb, wardName } from "./wards";
import { Lang, tr, useLang } from "./i18n";
import ems from "./ems-panel.module.scss";
import styles from "./skills.module.scss";

// Skill tree of the AMB tablet: unlocking a skill costs research points (earned by completing calls); building its wards then costs money per bed, and every bed costs money per day.
// Balances come from economy.ts, which mirrors WardSystem (Wards.cs).

let LANG: Lang = "en";
const t = (de: string, en: string, fr?: string, es?: string) => tr(LANG, de, en, fr, es);
const NW = 208, NH = 116, CG = 52, RG = 10, PAD = 6, HY = 22, R = 10; // node size, column / row gap, padding, header strip, corner radius of the connectors
const nx = (s: Skill) => PAD + s.col * (NW + CG), ny = (s: Skill) => PAD + HY + s.row * (NH + RG);
const TW_ = PAD * 2 + 4 * NW + 3 * CG, TH_ = PAD * 2 + HY + 4 * NH + 3 * RG;
const sName = (s: Skill) => t(s.de, s.en, SK_X[s.id][0], SK_X[s.id][1]);
const sDesc = (s: Skill) => t(s.dde, s.den, SK_X[s.id][2], SK_X[s.id][3]);
const effTxt = (s: Skill) => s.eff ? t(s.eff[0], s.eff[1], s.eff[2], s.eff[3]) : "";
const bName = (k: string) => t(BRANCHES[k][0], BRANCHES[k][1], BR_X[k][0], BR_X[k][1]);
const rgba = (hex: string, a: number) => { const n = parseInt(hex.slice(1), 16); return `rgba(${n >> 16},${(n >> 8) & 255},${n & 255},${a})`; };
const hue = (s: Skill) => BRANCHES[s.branch][2]; // "" = the root, which uses the theme colours
const byId = (id: string) => SKILLS.find(s => s.id === id)!;
const tagline = (s: Skill) => sDesc(s).split(". ")[0].replace(/\.$/, "");
const LV: [string, string, string][] = [["E", "Echo", "#c62828"], ["D", "Delta", "#ef6c00"], ["C", "Charlie", "#f9a825"], ["B", "Bravo", "#7cb342"], ["A", "Alpha", "#29b6f6"], ["Ω", "Omega", "#9e9e9e"]];

const ic = (d: string) => <svg viewBox="0 0 24 24" className={styles.ic}><path d={d} /></svg>;
const SvgCheck = ic("M9 16.17 4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41z");
const SvgLock = ic("M18 8h-1V6c0-2.76-2.24-5-5-5S7 3.24 7 6v2H6c-1.1 0-2 .9-2 2v10c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V10c0-1.1-.9-2-2-2zm-6 9c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2zm3.1-9H8.9V6c0-1.71 1.39-3.1 3.1-3.1 1.71 0 3.1 1.39 3.1 3.1v2z");
const SvgOpen = ic("M12 17c1.1 0 2-.9 2-2s-.9-2-2-2-2 .9-2 2 .9 2 2 2zm6-9h-1V6c0-2.76-2.24-5-5-5S7 3.24 7 6h1.9c0-1.71 1.39-3.1 3.1-3.1 1.71 0 3.1 1.39 3.1 3.1v2H6c-1.1 0-2 .9-2 2v10c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V10c0-1.1-.9-2-2-2zm0 12H6V10h12v10z");
const SvgBeds = ic("M19 3H5c-1.1 0-1.99.9-1.99 2L3 19c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2zm-1 11h-4v4h-4v-4H6v-4h4V6h4v4h4v4z");
const SvgSci = ic("M19.8 18.4 14 10.67V6.5l1.35-1.69c.26-.33.03-.81-.39-.81H9.04c-.42 0-.65.48-.39.81L10 6.5v4.17L4.2 18.4c-.49.66-.02 1.6.8 1.6h14c.82 0 1.29-.94.8-1.6z");

/** Orthogonal connector parent -> child with rounded corners. Each parent in a column gets its own vertical lane in the gutter, so edges of different parents never run on top of each other. */
const edgePath = (a: Skill, b: Skill) => {
    const x1 = nx(a) + NW, y1 = ny(a) + NH / 2, x2 = nx(b), y2 = ny(b) + NH / 2;
    if (Math.abs(y1 - y2) < 1) return `M${x1} ${y1} H${x2}`;
    const lane = SKILLS.filter(s => s.col === a.col && SKILLS.some(c => c.req.includes(s.id))).sort((p, q) => p.row - q.row).indexOf(a);
    const vx = x1 + 14 + lane * 12, s = y2 > y1 ? 1 : -1;
    return `M${x1} ${y1} H${vx - R} Q${vx} ${y1} ${vx} ${y1 + s * R} V${y2 - s * R} Q${vx} ${y2} ${vx + R} ${y2} H${x2}`;
};

export const SkillsPage = ({ hospitals, onWards }: { hospitals: { id: number; name: string; beds: number }[]; onWards: () => void }) => {
    LANG = useLang(); useEco();
    const [sel, setSel] = useState("resus"), [fresh, setFresh] = useState("");
    const cur = byId(sel), have = hasSkill(cur.id), miss = missingReq(cur), can = canUnlock(cur), pts = rp();
    const run = hospitals.reduce((n, h) => n + hospitalRunning(h as never), 0);
    const state = (s: Skill) => hasSkill(s.id) ? 0 : missingReq(s).length === 0 ? 1 : 2; // unlocked, available, locked
    const got = SKILLS.filter(s => hasSkill(s.id)).length - 1, toNext = 3 - got % 3;
    const doUnlock = () => { if (unlock(cur)) { setFresh(cur.id); setTimeout(() => setFresh(""), 900); } };
    const edges = SKILLS.flatMap(s => s.req.map(r => ({ a: byId(r), b: s, k: hasSkill(r) && hasSkill(s.id) ? 2 : hasSkill(r) ? 1 : 0 }))).sort((p, q) => p.k - q.k); // active edges last, on top
    const btn = have ? t("Freigeschaltet", "Unlocked", "Débloqué", "Desbloqueado") : miss.length ? t("Voraussetzung fehlt", "Requirement missing", "Condition manquante", "Falta un requisito") : !can ? t(`Es fehlen ${cur.cost - pts} FP`, `${cur.cost - pts} RP short`, `Il manque ${cur.cost - pts} PR`, `Faltan ${cur.cost - pts} PI`) : t(`Freischalten · ${cur.cost} FP`, `Unlock · ${cur.cost} RP`, `Débloquer · ${cur.cost} PR`, `Desbloquear · ${cur.cost} PI`);
    const edgeStyle = (e: { b: Skill; k: number }) => hue(e.b) ? { color: hue(e.b), opacity: e.k === 2 ? 1 : e.k === 1 ? .6 : .35 } : undefined;
    return (
        <div className={styles.wrap}>
            <div className={styles.top}>
                <div className={styles.stats}>
                    <div className={styles.statP}><span>{t("Forschungspunkte", "Research points", "Points de recherche", "Puntos de investigación")}</span><b>{SvgSci}{`${pts} ${t("FP", "RP", "PR", "PI")}`}</b><em>{lastGain() ? t(`Zuletzt ${lastGain()} FP`, `Last ${lastGain()} RP`, `Dernier ${lastGain()} PR`, `Último ${lastGain()} PI`) : t("Durch abgeschlossene Einsätze", "From completed calls", "Issus des interventions terminées", "Por intervenciones completadas")}</em></div>
                    <div className={styles.stat}><span>{t("Kasse", "Funds", "Fonds", "Fondos")}</span><b>{fmt(money())}</b></div>
                    <div className={styles.stat}><span>{t("Betrieb pro Tag", "Running a day", "Coût par jour", "Coste por día")}</span><b>{fmt(run)}</b></div>
                    <div className={styles.stat}><span>{t(`Klinikstufe ${level()}`, `Hospital level ${level()}`, `Niveau d'hôpital ${level()}`, `Nivel de hospital ${level()}`)}</span><b className={styles.lvlTxt}>{t(`noch ${toNext} bis Stufe ${level() + 1}`, `${toNext} more for level ${level() + 1}`, `encore ${toNext} pour le niveau ${level() + 1}`, `${toNext} más para el nivel ${level() + 1}`)}</b>
                        <div className={styles.lvl}><div className={styles.lvlFill} style={{ width: `${(got % 3) / 3 * 100 + (got % 3 === 0 ? 4 : 0)}%` }} /></div></div>
                </div>
                <button className={styles.tonal} onClick={onWards}>{SvgBeds}{t("Stationen", "Wards", "Services", "Unidades")}</button>
            </div>
            <div className={styles.cols}>
                <div className={`${ems.card} ${styles.tree}`}>
                    <div className={styles.canvas} style={{ width: `${TW_}rem`, height: `${TH_}rem` }}>
                        {TIERS.map((tr_, i) => <div key={i} className={styles.tier} style={{ left: `${PAD + i * (NW + CG)}rem`, top: `${PAD}rem`, width: `${NW}rem` }}>{t(tr_[0], tr_[1], tr_[2], tr_[3])}</div>)}
                        <svg viewBox={`0 0 ${TW_} ${TH_}`} width={TW_} height={TH_} className={styles.edges}>
                            {edges.map(e => <path key={e.a.id + e.b.id} d={edgePath(e.a, e.b)} fill="none" stroke="currentColor" strokeWidth={e.k === 2 ? 3 : 2} strokeLinecap="round" strokeLinejoin="round" className={[styles.edge, styles.edgeNext, styles.edgeOn][e.k]} style={edgeStyle(e)} />)}
                            {edges.map(e => <circle key={"d" + e.a.id + e.b.id} cx={nx(e.b) - 1} cy={ny(e.b) + NH / 2} r={4} fill="currentColor" className={[styles.edge, styles.edgeNext, styles.edgeOn][e.k]} style={edgeStyle(e)} />)}
                        </svg>
                        {SKILLS.map(s => { const k = state(s), c = hue(s), pct = Math.min(100, Math.round(pts / Math.max(1, s.cost) * 100));
                            return <div key={s.id} className={`${[styles.nOn, styles.nAvail, styles.nLock][k]} ${sel === s.id ? styles.nSel : ""} ${fresh === s.id ? styles.nFresh : ""}`}
                                style={{ left: `${nx(s)}rem`, top: `${ny(s)}rem`, width: `${NW - 28}rem`, height: `${NH - 24}rem`, ...(c ? { backgroundColor: k === 0 ? rgba(c, .3) : k === 1 ? rgba(c, .12) : undefined, borderColor: sel === s.id ? c : k === 1 ? rgba(c, .55) : k === 2 ? rgba(c, .28) : "transparent" } : {}) }} onClick={() => setSel(s.id)}>
                                <div className={styles.nHead}><span className={styles.nIcon} style={c ? { backgroundColor: k === 0 ? c : rgba(c, .22), color: k === 0 ? "#ffffff" : undefined } : undefined}>{k === 0 ? SvgCheck : k === 1 ? SvgOpen : SvgLock}</span><span className={styles.nName}>{sName(s)}</span></div>
                                <div className={styles.nDesc}>{tagline(s)}</div>
                                <div className={styles.nWards}>{s.eff && <span className={styles.nTag}>{t("−10 % Notarzt", "−10% doctor calls", "−10 % médecin", "−10 % médico")}</span>}{s.wards.slice(0, 4).map(w => <span key={w} className={styles.nTag}><i style={{ backgroundColor: BY[w].c }} />{wardAb(BY[w], LANG)}</span>)}{s.wards.length > 4 && <span className={styles.nTag}>{`+${s.wards.length - 4}`}</span>}</div>
                                <div className={styles.nFoot}>
                                    {k === 0 ? <span className={styles.nDone}>{SvgCheck}{s.cost ? t("Freigeschaltet", "Unlocked", "Débloqué", "Desbloqueado") : t("Von Anfang an", "From the start", "Dès le début", "Desde el inicio")}</span>
                                        : <><span className={styles.nRp}>{SvgSci}{`${s.cost} ${t("FP", "RP", "PR", "PI")}`}</span><div className={styles.nBar}><div className={styles.nBarFill} style={{ width: `${pct}%`, backgroundColor: c || "var(--primary)" }} /></div></>}
                                </div>
                            </div>; })}
                    </div>
                    <div className={styles.legend}><i className={styles.lOn} />{t("Frei", "Unlocked", "Débloqué", "Desbloqueado")}<i className={styles.lAvail} />{t("Verfügbar", "Available", "Disponible", "Disponible")}<i className={styles.lLock} />{t("Gesperrt", "Locked", "Verrouillé", "Bloqueado")}
                        {Object.keys(BRANCHES).map(k => <span key={k} className={styles.bLeg}><i style={{ backgroundColor: BRANCHES[k][2] || "var(--primary)" }} />{bName(k)}</span>)}</div>
                </div>

                <div className={styles.side}>
                    <div className={ems.card}>
                        <div className={styles.dHead}><h2 className={styles.title}>{sName(cur)}</h2><span className={[styles.stOn, styles.stAvail, styles.stLock][state(cur)]}>{[t("Freigeschaltet", "Unlocked", "Débloqué", "Desbloqueado"), t("Verfügbar", "Available", "Disponible", "Disponible"), t("Gesperrt", "Locked", "Verrouillé", "Bloqueado")][state(cur)]}</span></div>
                        <div className={styles.branch}><i style={{ backgroundColor: hue(cur) || "var(--primary)" }} />{bName(cur.branch)}</div>
                        <p className={styles.desc}>{sDesc(cur)}</p>
                        {cur.req.length > 0 && <div className={styles.reqRow}><span className={styles.group}>{t("Braucht", "Requires", "Nécessite", "Requiere")}</span>
                            {cur.req.map(r => <button key={r} className={hasSkill(r) ? styles.reqOn : styles.reqOff} onClick={() => setSel(r)}>{hasSkill(r) ? SvgCheck : SvgLock}{sName(byId(r))}</button>)}</div>}
                        {cur.eff && <div className={styles.cost}><span>{t("Wirkung", "Effect", "Effet", "Efecto")}</span><b>{effTxt(cur)}</b></div>}
                        {cur.wards.length > 0 && <div className={styles.thead}><span className={styles.group}>{t("Schaltet frei", "Unlocks", "Débloque", "Desbloquea")}</span><span>{t("Bau / Tag je Bett", "Build / day per bed", "Constr. / jour par lit", "Constr. / día por cama")}</span></div>}
                        {cur.wards.map(w => { const wd = BY[w]; return <div key={w} className={styles.wr}>
                            <i className={styles.dot} style={{ backgroundColor: wd.c }} /><div className={styles.wn}>{wardName(wd, LANG)}</div>
                            <span className={styles.wc}>{`${fmt(BUILD[w])} / ${fmt(RUN[w])}`}</span></div>; })}
                        <div className={styles.cost}><span>{t("Forschung", "Research", "Recherche", "Investigación")}</span><b>{`${cur.cost} ${t("FP", "RP", "PR", "PI")}`}</b></div>
                        {!have && <div className={styles.cost}><span>{t("Punkte danach", "Points after", "Points après", "Puntos después")}</span><b className={pts >= cur.cost ? "" : styles.neg}>{`${pts - cur.cost} ${t("FP", "RP", "PR", "PI")}`}</b></div>}
                        <button className={can ? styles.filled : styles.disabled} disabled={!can} onClick={doUnlock}>{btn}</button>
                    </div>
                    <div className={ems.card}>
                        <div className={styles.dHead}><span className={styles.group}>{t("Forschungspunkte verdienen", "Earning research points", "Gagner des points de recherche", "Ganar puntos de investigación")}</span><span className={styles.group}>{t(`${callsDone()} Einsätze`, `${callsDone()} calls`, `${callsDone()} interventions`, `${callsDone()} intervenciones`)}</span></div>
                        <p className={styles.note}>{t("Jeder abgeschlossene Einsatz bringt Punkte, je nach Priorität.", "Every completed call earns points, by priority.", "Chaque intervention terminée rapporte des points, selon la priorité.", "Cada intervención completada da puntos, según la prioridad.")}</p>
                        <div className={styles.lvRow}>{LV.map((l, i) => <span key={l[0]} className={styles.lvChip}><i style={{ backgroundColor: l[2] }}>{l[0]}</i>{`1 / ${RP_W[i]}`}</span>)}</div>
                    </div>
                </div>
            </div>
        </div>
    );
};
