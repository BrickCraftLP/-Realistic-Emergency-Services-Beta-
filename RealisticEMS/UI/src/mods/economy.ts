import { useEffect, useState } from "react";
import { bindValue, trigger } from "cs2/api";

// Hospital upgrade economy shared by the Wards editor and the skill tree. In the game WardSystem (Wards.cs) owns the balances.
// A ward needs two things: the skill that unlocks it (paid in research points, which completed calls earn) and money (build cost per bed, then running cost per bed and day).
export interface Skill { id: string; de: string; en: string; dde: string; den: string; wards: string[]; req: string[]; cost: number; /* research points */ col: number; row: number; branch: string; eff?: [string, string, string, string]; /* effect of a skill that unlocks no ward */ }

export const SKILLS: Skill[] = [
    // columns are tiers (foundation, core, advanced, specialist); every requirement sits exactly one column to the left, so the connectors stay short and readable
    { id: "base", de: "Notfallversorgung", en: "Emergency care", dde: "Grundausstattung jeder Klinik: Notaufnahme, leichte Fälle, Normalstation, OP, Geburtshilfe, Isolation, Intensivstation und Kinderklinik mit Kindernotaufnahme.", den: "What every hospital starts with: emergency department, minor injuries, general ward, operating theatre, maternity, isolation, intensive care and paediatrics with a children's emergency.", wards: ["ed", "acc", "emu", "min", "gen", "sur", "mat", "iso", "icu", "ped", "kid"], req: [], cost: 0, col: 0, row: 1.5, branch: "core" },
    { id: "resus", de: "Schockraum", en: "Resuscitation", dde: "Schockräume für Schwerverletzte und akut Erkrankte. Voraussetzung für Kardiologie und die Spezialstationen.", den: "Resuscitation rooms for the severely injured and acutely ill. The gate to cardiology and the specialist units.", wards: ["tra", "res"], req: ["base"], cost: 60, col: 1, row: 0, branch: "acute" },
    { id: "tele", de: "Telemedizin", en: "Telemedicine", dde: "Besatzungen bekommen unterwegs ärztlichen Rat und stabilisieren Patienten schon auf der Fahrt.", den: "Crews get advice on the way, so patients are stabilised on the road.", wards: [], req: ["base"], cost: 80, col: 1, row: 1, branch: "crew", eff: ["−10 % Notarzt-Nachforderungen von Besatzungen vor Ort", "−10% emergency doctor calls from crews already on scene", "−10 % de demandes de médecin urgentiste par les équipages sur place", "−10 % de llamadas al médico de urgencias desde equipos ya en el lugar"] },
    { id: "card", de: "Kardiologie", en: "Cardiology", dde: "Überwachung und Behandlung bei Brustschmerz und Herzinfarkt.", den: "Monitoring and treatment for chest pain and heart attacks.", wards: ["car"], req: ["resus"], cost: 90, col: 2, row: 1, branch: "heart" },
    { id: "micu", de: "Internistische ITS", en: "Medical ICU", dde: "Intensivstation für internistische Patienten, etwa bei Sepsis.", den: "Intensive care for medical patients, for example sepsis.", wards: ["micu"], req: ["resus"], cost: 160, col: 2, row: 0, branch: "critical" },
    { id: "imc", de: "Intermediate Care", en: "Step-down care", dde: "Überwachungsstation zwischen Intensiv- und Normalstation. Hält Intensivbetten frei.", den: "Step-down unit between intensive and normal care. Keeps ICU beds free.", wards: ["imc"], req: ["resus"], cost: 70, col: 2, row: 2, branch: "critical" },
    { id: "burn", de: "Verbrennungsmedizin", en: "Burn care", dde: "Spezialstation für Brandverletzte, aufbauend auf dem Schockraum.", den: "Specialist unit for burn patients, building on resuscitation.", wards: ["bur"], req: ["resus"], cost: 180, col: 2, row: 3, branch: "acute" },
    { id: "neuro", de: "Neurologie", en: "Neurology", dde: "Stroke Unit für Schlaganfälle, aufbauend auf der Kardiologie.", den: "Stroke unit for strokes, building on cardiology.", wards: ["str"], req: ["card"], cost: 110, col: 3, row: 1, branch: "heart" },
];
// fr / es: [name fr, name es, description fr, description es]
export const SK_X: Record<string, [string, string, string, string]> = {
    base: ["Soins d'urgence", "Atención de urgencias", "Ce que tout hôpital possède au départ : urgences, petits blessés, médecine générale, bloc opératoire, maternité, isolement, réanimation et pédiatrie avec urgences pédiatriques.", "Lo que tiene todo hospital al empezar: urgencias, heridos leves, planta general, quirófano, maternidad, aislamiento, UCI y pediatría con urgencias infantiles."],
    resus: ["Déchocage", "Reanimación", "Salles de déchocage pour les blessés graves et les malades aigus. Condition pour la cardiologie et les unités spécialisées.", "Boxes vitales para heridos graves y enfermos agudos. Requisito para cardiología y las unidades especializadas."],
    tele: ["Télémédecine", "Telemedicina", "Les équipages reçoivent des conseils en route et stabilisent les patients sur la route.", "Los equipos reciben consejo por el camino y estabilizan a los pacientes en la carretera."],
    card: ["Cardiologie", "Cardiología", "Surveillance et traitement des douleurs thoraciques et des infarctus.", "Monitorización y tratamiento del dolor torácico y del infarto."],
    micu: ["Réanimation médicale", "UCI médica", "Réanimation pour les patients médicaux, par exemple en cas de sepsis.", "Cuidados intensivos para pacientes médicos, por ejemplo sepsis."],
    imc: ["Soins continus", "Cuidados intermedios", "Unité de surveillance entre la réanimation et les soins normaux. Libère des lits de réanimation.", "Unidad intermedia entre cuidados intensivos y planta normal. Mantiene libres las camas de UCI."],
    burn: ["Brûlologie", "Quemados", "Unité spécialisée pour les brûlés, en complément du déchocage.", "Unidad especializada para quemados, sobre la base de reanimación."],
    neuro: ["Neurologie", "Neurología", "Unité neurovasculaire pour les AVC, en complément de la cardiologie.", "Unidad de ictus, sobre la base de cardiología."],
};
// fr / es: [branch fr, branch es]
export const BR_X: Record<string, [string, string]> = { core: ["Base", "Base"], acute: ["Médecine aiguë", "Medicina aguda"], critical: ["Soins intensifs", "Cuidados intensivos"], heart: ["Cœur et cerveau", "Corazón y cerebro"], crew: ["Équipages", "Equipos"] };
// each branch of the tree has its own colour (nodes, connectors, legend); the root keeps the theme colour
export const BRANCHES: Record<string, [string, string, string]> = { core: ["Basis", "Foundation", ""], acute: ["Akutmedizin", "Acute care", "#e0523f"], critical: ["Intensiv", "Critical care", "#7b61d9"], heart: ["Herz und Hirn", "Heart and brain", "#1fa2b8"], crew: ["Besatzung", "Crews", "#d9901f"] };
export const TIERS: [string, string, string, string][] = [["Grundlage", "Foundation", "Fondation", "Base"], ["Kern", "Core", "Cœur", "Núcleo"], ["Ausbau", "Advanced", "Avancé", "Avanzado"], ["Spezial", "Specialist", "Spécialiste", "Especialista"]];
// per bed: build cost once, running cost per day (CS2 money, ₡)
export const BUILD: Record<string, number> = { ed: 15000, acc: 14000, emu: 13000, min: 6000, gen: 5000, tra: 35000, res: 32000, icu: 30000, micu: 28000, imc: 14000, str: 22000, car: 20000, bur: 26000, sur: 40000, ped: 9000, mat: 10000, iso: 12000, kid: 11000 };
export const RUN: Record<string, number> = { ed: 180, acc: 170, emu: 160, min: 80, gen: 60, tra: 300, res: 280, icu: 400, micu: 380, imc: 160, str: 220, car: 200, bur: 260, sur: 350, ped: 120, mat: 130, iso: 150, kid: 140 };
export const REFUND = 0.6; // share of the build cost back when a bed is removed

// completed calls needed for 1 research point by AMPDS level, in the order of Stats.levels: E D C B A O (so points grow with the call volume of the city)
export const RP_W = [5, 7, 10, 15, 25, 40];
const S = { money: 1500000, rp: 100, done: 0, last: "", seen: null as number | null, lv: [] as number[], frac: 0, got: new Set<string>(["base"]), ls: new Set<() => void>() };
const emit = () => S.ls.forEach(f => f());
export const money = () => S.money;
export const hasSkill = (id: string) => S.got.has(id);
export const wardUnlocked = (ward: string) => SKILLS.some(s => s.wards.includes(ward) && S.got.has(s.id));
export const missingReq = (s: Skill) => s.req.filter(r => !S.got.has(r));
export const rp = () => S.rp;
export const callsDone = () => S.done;
export const lastGain = () => S.last;
export const canUnlock = (s: Skill) => !S.got.has(s.id) && missingReq(s).length === 0 && S.rp >= s.cost;
export const unlock = (s: Skill) => { if (!canUnlock(s)) return false; S.rp -= s.cost; S.got.add(s.id); if (live) trigger("realisticEMS", "wardsUnlock", s.id, s.cost); emit(); return true; };

// In the game WardSystem (Wards.cs) owns money, research points, skills and the saved ward plans; this mirror is overwritten by every update.
// Without the binding (HTML prototype) the mock values above stay and everything runs locally.
let live = false, plans: Record<string, string> = {}, loads: Record<string, [number, number]> = {}, closed: Record<string, number> = {};
const wards$ = bindValue<string>("realisticEMS", "wards", "");
const load = (j: string) => {
    if (!j) return;
    try { const d = JSON.parse(j); live = true; S.money = d.money; S.rp = d.rp; S.done = d.calls; S.last = d.last; S.got = new Set(["base", ...String(d.skills).split(",").filter(Boolean)]); plans = d.plans ?? {}; loads = d.loads ?? {}; closed = d.closed ?? {}; emit(); } catch { }
};
load(wards$.value);
wards$.subscribe(load);
export const isLive = () => live;
/** City-wide ambulance patients and their limit per built ward: [ward id, used, limit], fullest first. */
export const wardLoads = () => Object.entries(loads).map(([id, [used, limit]]) => ({ id, used, limit })).sort((a, b) => b.used / Math.max(1, b.limit) - a.used / Math.max(1, a.limit));
/** Ward plan closed for ambulances ("index:version" key): 0 = no, 1 = by hand, 2 = overcrowded. */
export const closedWhy = (key: string) => closed[key] ?? 0;
/** Cheapest skill whose requirements are met, null when the tree is complete. */
export const nextSkill = () => SKILLS.filter(s => !S.got.has(s.id) && missingReq(s).length === 0).sort((a, b) => a.cost - b.cost)[0] ?? null;
/** Saved plan of a hospital ("index:version" key), if any. */
export const savedPlan = (id: number, ver: number | undefined) => plans[`${id}:${ver ?? 1}`];
export const sendPlan = (id: number, ver: number | undefined, plan: string) => { if (live) trigger("realisticEMS", "wardsSetPlan", id, ver ?? 1, plan); };
/** Called with the call statistics of the panel: every newly completed call earns research points by its priority mix. */
export const trackCalls = (st: { calls: number; levels: number[] } | undefined) => {
    if (!st || live) return; // the game counts calls itself (WardSystem.AddCall)
    const prev = S.lv; S.lv = st.levels.slice();
    if (S.seen === null || st.calls < S.seen || prev.length === 0) { S.seen = st.calls; return; }
    const d = st.calls - S.seen; S.seen = st.calls; if (d <= 0) return;
    S.frac += st.levels.reduce((n, x, i) => n + Math.max(0, x - (prev[i] ?? x)) / (RP_W[i] ?? 40), 0);
    const gain = Math.floor(S.frac); S.frac -= gain; S.done += d;
    if (gain > 0) { S.rp += gain; S.last = `+${gain}`; }
    emit();
};
export const spend = (n: number) => { if (S.money < n) return false; S.money -= n; emit(); return true; };
export const refund = (n: number) => { S.money += n; emit(); };
export const level = () => 1 + Math.floor((S.got.size - 1) / 3);
export const fmt = (n: number) => `₡${Math.round(n).toLocaleString()}`;
export const useEco = () => { const [, b] = useState(0); useEffect(() => { const f = () => b(n => n + 1); S.ls.add(f); return () => { S.ls.delete(f); }; }, []); };
