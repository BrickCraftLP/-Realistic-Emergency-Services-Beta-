import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { BUILD, RUN, REFUND, fmt, isLive, money, refund, savedPlan, sendPlan, spend, useEco, wardUnlocked } from "./economy";
import { Lang, tr, useLang } from "./i18n";
import { suggestTypes } from "./ward-suggest";
import { wardsLink } from "./wards-link";
import { Scrollable } from "cs2/ui";
import ems from "./ems-panel.module.scss";
import styles from "./wards.module.scss";

// Hospital wards page of the tablet (AMB app). Port of prototype/wards.html: hand-drawn isometric cutaway, drag a ward chip onto a floor
// or drag across the floor to draw a room (one square = 2 beds), walk-in / ambulance share per ward, closing for ambulances.
// cohtml notes: no canvas text and no setLineDash (labels are DOM overlays), mouse events instead of pointer/drag events, no gap/grid.
// The plan is kept here per hospital id and saved by WardSystem (Wards.cs).

let LANG: Lang = "en";
const t = (de: string, en: string, fr?: string, es?: string) => tr(LANG, de, en, fr, es);

interface Hosp { name: string; used: number; beds: number; id: number; ver?: number; cap?: number; full?: number; x?: number; z?: number; }
const capOf = (h: Hosp) => h.cap ?? h.beds; // bed slider of the building panel (game), else the building's beds
export interface Ward { id: string; de: string; en: string; c: string; w: number; h: number; amb: number; g: number; }

export const WARDS: Ward[] = [
    { id: "ed", de: "Zentrale Notaufnahme", en: "Emergency dept (A&E)", c: "#ef6f4c", w: 3, h: 3, amb: 40, g: 0 },
    { id: "acc", de: "Unfallambulanz", en: "Accident unit", c: "#e0884f", w: 2, h: 3, amb: 40, g: 0 },
    { id: "emu", de: "Internistische Notaufnahme", en: "Emergency unit (medical)", c: "#b57bd1", w: 2, h: 3, amb: 40, g: 0 },
    { id: "min", de: "Erstversorgung leicht", en: "Minor injuries", c: "#f6b86b", w: 2, h: 2, amb: 20, g: 0 },
    { id: "gen", de: "Normalstation", en: "General ward", c: "#a8d5ba", w: 3, h: 2, amb: 60, g: 0 },
    { id: "tra", de: "Schockraum Trauma", en: "Trauma bay", c: "#d64550", w: 2, h: 2, amb: 90, g: 1 },
    { id: "res", de: "Schockraum Innere", en: "Medical resus", c: "#4f8fd6", w: 2, h: 2, amb: 90, g: 1 },
    { id: "icu", de: "Intensivstation", en: "ICU", c: "#2d3e8c", w: 2, h: 2, amb: 80, g: 1 },
    { id: "micu", de: "Internistische ITS", en: "MICU (medical ICU)", c: "#5b4b9a", w: 2, h: 2, amb: 80, g: 1 },
    { id: "imc", de: "Intermediate Care", en: "IMC step-down", c: "#8fbf5a", w: 3, h: 2, amb: 60, g: 1 },
    { id: "str", de: "Stroke Unit", en: "Stroke unit", c: "#3fb8c9", w: 2, h: 2, amb: 80, g: 2 },
    { id: "car", de: "Chest Pain Unit", en: "Cardiac unit", c: "#e0527f", w: 2, h: 2, amb: 80, g: 2 },
    { id: "bur", de: "Brandverletzte", en: "Burns unit", c: "#f08a24", w: 3, h: 2, amb: 70, g: 2 },
    { id: "sur", de: "OP / Chirurgie", en: "Surgery / OR", c: "#6c8ea4", w: 3, h: 2, amb: 50, g: 2 },
    { id: "ped", de: "Kinderklinik", en: "Paediatrics", c: "#f4d35e", w: 3, h: 2, amb: 40, g: 2 },
    { id: "mat", de: "Geburtshilfe", en: "Maternity", c: "#f7b6d2", w: 3, h: 2, amb: 30, g: 2 },
    { id: "iso", de: "Isolation", en: "Isolation", c: "#9aa0a6", w: 2, h: 2, amb: 50, g: 2 },
    { id: "kid", de: "Kindernotaufnahme", en: "Children's emergency", c: "#ff9f6b", w: 2, h: 2, amb: 50, g: 0 }, // appended: plan letters of older saves stay valid
];
// short names on the floor plan and in the tree, per language: de, en, fr, es (other languages use the English one)
const AB: Record<string, [string, string, string, string]> = {
    ed: ["ZNA", "EMU", "URG", "URG"], acc: ["UNF", "AU", "URT", "UTR"], emu: ["INN", "MEU", "URM", "UME"], min: ["MIN", "MIU", "URL", "UML"], gen: ["NOR", "ACU", "MED", "PLN"], tra: ["SRT", "TRA", "SAUT", "BXT"], res: ["SRI", "RES", "SAUM", "BXM"],
    icu: ["ITS", "ICU", "REA", "UCI"], micu: ["MITS", "MICU", "REAM", "UCIM"], imc: ["IMC", "HDU", "USC", "UCIN"], str: ["SU", "STU", "UNV", "UIC"], car: ["CPU", "CCU", "USIC", "UCO"],
    bur: ["BRV", "BU", "CTB", "UGQ"], sur: ["OP", "OR", "BO", "QUI"], ped: ["KIN", "PED", "PED", "PED"], mat: ["GEB", "MAT", "MAT", "OBS"], iso: ["ISO", "ISO", "ISO", "AIS"], kid: ["KNA", "CED", "URP", "UPE"],
};
// full names in French and Spanish (German and English sit in WARDS)
const NAMES: Record<string, [string, string]> = {
    ed: ["Urgences (SAU)", "Urgencias"], acc: ["Urgences traumatologiques", "Urgencias de trauma"], emu: ["Urgences médicales", "Urgencias médicas"], min: ["Urgences légères", "Urgencias menores"], gen: ["Médecine générale", "Planta general"], tra: ["Déchocage traumatologie", "Box vital trauma"], res: ["Déchocage médical", "Box vital médico"],
    icu: ["Réanimation", "UCI"], micu: ["Réanimation médicale", "UCI médica"], imc: ["Soins continus", "Cuidados intermedios"], str: ["Unité neurovasculaire", "Unidad de ictus"], car: ["Cardiologie (USIC)", "Unidad coronaria"],
    bur: ["Centre des brûlés", "Unidad de quemados"], sur: ["Bloc opératoire", "Quirófano"], ped: ["Pédiatrie", "Pediatría"], mat: ["Maternité", "Maternidad"], iso: ["Isolement", "Aislamiento"], kid: ["Urgences pédiatriques", "Urgencias pediátricas"],
};
export const wardAb = (w: Ward, lang: Lang) => tr(lang, AB[w.id][0], AB[w.id][1], AB[w.id][2], AB[w.id][3]);
export const wardName = (w: Ward, lang: Lang) => tr(lang, w.de, w.en, NAMES[w.id][0], NAMES[w.id][1]);
export const BY: Record<string, Ward> = Object.fromEntries(WARDS.map(w => [w.id, w]));
// what each ward is for: [description de, description en, takes de, takes en]
const INFO: Record<string, [string, string, string, string]> = {
    acc: ["Nur für Verletzte: Unfälle, Stürze, Brüche. Teilt die Notaufnahme auf, damit Verletzte und Erkrankte getrennt versorgt werden. Eine Zentrale Notaufnahme übernimmt beides. Muss im Erdgeschoss liegen.", "Injuries only: crashes, falls, fractures. Splits the emergency department so injured and sick patients are treated separately. An A&E covers both. Must be on the ground floor.", "Verletzte aller Stufen, Rettungsdienst und Selbstkommer", "Injured patients of every level, ambulance and walk-in"],
    emu: ["Nur für Erkrankte: Herz, Atmung, Infekte, Vergiftungen. Teilt die Notaufnahme auf, damit Erkrankte und Verletzte getrennt versorgt werden. Eine Zentrale Notaufnahme übernimmt beides. Muss im Erdgeschoss liegen.", "Illness only: heart, breathing, infections, poisoning. Splits the emergency department so sick and injured patients are treated separately. An A&E covers both. Must be on the ground floor.", "Erkrankte aller Stufen, Rettungsdienst und Selbstkommer", "Sick patients of every level, ambulance and walk-in"],
    ed: ["Erste Anlaufstelle für alle Patienten. Hier wird gesichtet: Leichte Fälle gehen nach Hause, die übrigen werden auf die passende Station verlegt. Muss im Erdgeschoss liegen, wegen der Rettungszufahrt.", "First stop for every patient. Patients are triaged here: minor cases go home, the rest move on to the right ward. Must be on the ground floor because of the ambulance entrance.", "Alle Selbstkommer und Rettungsdienst-Patienten", "All walk-ins and ambulance patients"],
    min: ["Schnelle Versorgung für Prellungen, Schnitte und kleine Brüche. Entlastet die Notaufnahme.", "Quick treatment for bruises, cuts and small fractures. Takes pressure off the emergency department.", "Verletzte der Stufen Alpha und Bravo", "Injured patients, Alpha and Bravo"],
    gen: ["Normale Bettenstation für stabile Patienten, die nach der Erstversorgung noch bleiben müssen.", "Regular beds for stable patients who need to stay after first treatment.", "Alpha und Bravo, Verlegungen von höheren Stationen", "Alpha and Bravo, transfers from higher wards"],
    tra: ["Schockraum für Schwerverletzte. Ein Team stabilisiert den Patienten, danach geht es in den OP oder auf die Intensivstation. Ohne Schockraum gibt es in der Stadt keine Traumaversorgung.", "Resuscitation room for the severely injured. A team stabilises the patient, then they go to surgery or intensive care. Without one the city has no trauma care.", "Verletzte der Stufen Delta und Echo: Unfälle, Brände, Einstürze", "Injured patients, Delta and Echo: crashes, fires, collapses"],
    res: ["Schockraum für akut Erkrankte, zum Beispiel bei Herzstillstand oder Atemversagen. Ohne ihn fehlt der Stadt die internistische Notfallversorgung. Höchstens 2 Patienten pro Spital, jedes Bett bleibt mindestens 2 Stunden belegt.", "Resuscitation room for the acutely ill, for example cardiac arrest or respiratory failure. Without one the city has no medical emergency care. At most 2 patients per hospital, each bed stays blocked for at least 2 hours.", "Erkrankte der Stufen Delta und Echo", "Sick patients, Delta and Echo"],
    icu: ["Intensivstation mit Beatmung und Dauerüberwachung für kritische Patienten nach Schockraum oder OP.", "Intensive care with ventilation and constant monitoring for critical patients after the trauma bay or surgery.", "Bringt nur zusätzliche Betten", "Adds beds only"],
    micu: ["Intensivstation für internistische Patienten, etwa bei Sepsis oder schwerer Herzschwäche.", "Intensive care for medical patients, for example sepsis or severe heart failure.", "Bringt nur zusätzliche Betten", "Adds beds only"],
    imc: ["Überwachungsstation zwischen Intensiv- und Normalstation. Hält die Intensivbetten frei.", "Step-down unit between intensive and normal care. Keeps ICU beds free.", "Bringt nur zusätzliche Betten", "Adds beds only"],
    str: ["Spezialstation für Schlaganfälle. Je schneller die Behandlung beginnt, desto besser die Prognose.", "Specialist unit for strokes. The sooner treatment starts, the better the outcome.", "Neurologische Notfälle ab Charlie", "Neurological emergencies, Charlie and up"],
    car: ["Überwachung und Behandlung bei Brustschmerz und Herzinfarkt.", "Monitoring and treatment for chest pain and heart attacks.", "Herzpatienten ab Charlie", "Cardiac patients, Charlie and up"],
    bur: ["Spezialstation für Brandverletzte mit Verbandsbädern und Infektionsschutz.", "Specialist unit for burn patients, with dressing baths and infection control.", "Verletzte durch Feuer und Explosionen", "Injuries from fires and explosions"],
    sur: ["Operationssäle für die Weiterbehandlung nach dem Schockraum, zum Beispiel Knochenbrüche und innere Blutungen.", "Operating theatres for follow-up after the trauma bay, such as fractures and internal bleeding.", "Bringt nur zusätzliche Betten", "Adds beds only"],
    ped: ["Kinderklinik mit kleinen Betten und kindgerechter Ausstattung.", "Children's ward with small beds and child-friendly equipment.", "Patienten unter 16 Jahren", "Patients under 16"],
    mat: ["Kreißsaal und Wochenbett für Geburten.", "Delivery and postnatal beds for births.", "Geburten und Schwangerschaftsnotfälle", "Births and pregnancy emergencies"],
    iso: ["Einzelzimmer mit Schleuse bei ansteckenden Krankheiten, damit sich nichts im Haus verbreitet.", "Single rooms with an airlock for infectious disease, so nothing spreads through the building.", "Bringt nur zusätzliche Betten", "Adds beds only"],
    kid: ["Notaufnahme nur für erkrankte Kinder und Jugendliche. Verletzte Kinder brauchen zusätzlich eine Unfallambulanz, einen Schockraum Trauma oder eine ZNA. Muss im Erdgeschoss liegen. Erwachsene, die selbst kommen, werden weiter aufgenommen.", "Emergency unit for sick children and teens only. Injured children also need an accident unit, a trauma bay or an A&E. Must be on the ground floor. Adults who walk in are still admitted.", "Erkrankte Kinder und Jugendliche", "Sick children and teens"],
};
// fr / es: [description fr, description es, takes fr, takes es]
const INFO_X: Record<string, [string, string, string, string]> = {
    acc: ["Uniquement les blessés : accidents, chutes, fractures. Scinde les urgences pour traiter séparément blessés et malades. Un service d'urgences complet couvre les deux. Doit être au rez-de-chaussée.", "Solo heridos: accidentes, caídas, fracturas. Divide urgencias para tratar por separado a heridos y enfermos. Urgencias completas cubre ambos. Debe estar en la planta baja.", "Blessés de tous niveaux, ambulance et venus seuls", "Heridos de todos los niveles, en ambulancia y por su cuenta"],
    emu: ["Uniquement les malades : cœur, respiration, infections, intoxications. Scinde les urgences pour traiter séparément malades et blessés. Un service d'urgences complet couvre les deux. Doit être au rez-de-chaussée.", "Solo enfermos: corazón, respiración, infecciones, intoxicaciones. Divide urgencias para tratar por separado a enfermos y heridos. Urgencias completas cubre ambos. Debe estar en la planta baja.", "Malades de tous niveaux, ambulance et venus seuls", "Enfermos de todos los niveles, en ambulancia y por su cuenta"],
    ed: ["Premier point d'accueil de tous les patients. On y fait le tri : les cas légers rentrent chez eux, les autres sont orientés vers le bon service. Doit se trouver au rez-de-chaussée, à cause de l'entrée des ambulances.", "Primer punto de contacto de todos los pacientes. Aquí se hace el triaje: los casos leves vuelven a casa y el resto pasa a la planta adecuada. Debe estar en la planta baja por la entrada de ambulancias.", "Tous les patients venus seuls et ceux amenés par les secours", "Todos los pacientes que llegan por su cuenta y en ambulancia"],
    min: ["Prise en charge rapide des contusions, coupures et petites fractures. Soulage les urgences.", "Atención rápida de contusiones, cortes y fracturas leves. Alivia la presión sobre urgencias.", "Blessés de niveaux Alpha et Bravo", "Heridos de niveles Alpha y Bravo"],
    gen: ["Lits ordinaires pour les patients stables qui doivent rester après les premiers soins.", "Camas normales para pacientes estables que deben quedarse tras la primera atención.", "Alpha et Bravo, transferts depuis les services supérieurs", "Alpha y Bravo, traslados desde unidades superiores"],
    tra: ["Salle de déchocage pour les blessés graves. Une équipe stabilise le patient, puis il part au bloc ou en réanimation. Sans elle, la ville n'a aucune prise en charge des traumatismes.", "Box de reanimación para heridos graves. Un equipo estabiliza al paciente y luego pasa a quirófano o a la UCI. Sin él, la ciudad no tiene atención al trauma.", "Blessés de niveaux Delta et Echo : accidents, incendies, effondrements", "Heridos de niveles Delta y Echo: accidentes, incendios, derrumbes"],
    res: ["Salle de déchocage pour les malades en urgence vitale, par exemple arrêt cardiaque ou détresse respiratoire. Sans elle, la ville n'a pas de médecine d'urgence. Au plus 2 patients par hôpital, chaque lit reste occupé au moins 2 heures.", "Box de reanimación para enfermos agudos, por ejemplo parada cardiaca o fallo respiratorio. Sin él, la ciudad no tiene urgencias médicas. Como máximo 2 pacientes por hospital; cada cama queda ocupada al menos 2 horas.", "Malades de niveaux Delta et Echo", "Enfermos de niveles Delta y Echo"],
    icu: ["Réanimation avec ventilation et surveillance continue pour les patients critiques après le déchocage ou le bloc.", "Cuidados intensivos con ventilación y monitorización continua para pacientes críticos tras el box vital o la cirugía.", "Ajoute seulement des lits", "Solo añade camas"],
    micu: ["Réanimation pour les patients médicaux, par exemple en cas de sepsis ou d'insuffisance cardiaque sévère.", "Cuidados intensivos para pacientes médicos, por ejemplo sepsis o insuficiencia cardiaca grave.", "Ajoute seulement des lits", "Solo añade camas"],
    imc: ["Unité de surveillance entre la réanimation et les soins normaux. Libère des lits de réanimation.", "Unidad intermedia entre cuidados intensivos y planta normal. Mantiene libres las camas de UCI.", "Ajoute seulement des lits", "Solo añade camas"],
    str: ["Unité spécialisée pour les AVC. Plus le traitement commence tôt, meilleur est le pronostic.", "Unidad especializada en ictus. Cuanto antes empieza el tratamiento, mejor es el pronóstico.", "Urgences neurologiques à partir de Charlie", "Urgencias neurológicas desde Charlie"],
    car: ["Surveillance et traitement des douleurs thoraciques et des infarctus.", "Monitorización y tratamiento del dolor torácico y del infarto.", "Patients cardiaques à partir de Charlie", "Pacientes cardiacos desde Charlie"],
    bur: ["Unité spécialisée pour les grands brûlés, avec bains de pansement et protection contre les infections.", "Unidad especializada para quemados, con baños de curas y control de infecciones.", "Blessés par le feu et les explosions", "Heridos por fuego y explosiones"],
    sur: ["Blocs opératoires pour la suite du déchocage, par exemple fractures et hémorragies internes.", "Quirófanos para continuar tras el box vital, por ejemplo fracturas y hemorragias internas.", "Ajoute seulement des lits", "Solo añade camas"],
    ped: ["Service de pédiatrie avec petits lits et équipement adapté aux enfants.", "Planta infantil con camas pequeñas y equipamiento adaptado a niños.", "Patients de moins de 16 ans", "Pacientes menores de 16 años"],
    mat: ["Salle d'accouchement et lits de suites de couches pour les naissances.", "Paritorio y camas de posparto para los nacimientos.", "Naissances et urgences de grossesse", "Partos y urgencias del embarazo"],
    iso: ["Chambres individuelles avec sas pour les maladies contagieuses, afin que rien ne se propage dans le bâtiment.", "Habitaciones individuales con esclusa para enfermedades infecciosas, para que nada se propague por el edificio.", "Ajoute seulement des lits", "Solo añade camas"],
    kid: ["Urgences réservées aux enfants et adolescents malades. Les enfants blessés ont aussi besoin d'urgences traumatologiques, d'un déchocage ou d'urgences complètes. Doit être au rez-de-chaussée. Les adultes venus seuls restent admis.", "Urgencias solo para niños y adolescentes enfermos. Los niños heridos necesitan además urgencias de trauma, un box vital o urgencias completas. Debe estar en la planta baja. Los adultos que llegan solos siguen siendo admitidos.", "Enfants et adolescents malades", "Niños y adolescentes enfermos"],
};
// expected demand per ward: share of occupied beds in a typical hospital, and average stay in hours (patients present / stay = arrivals per hour)
const DEM: Record<string, [number, number]> = { ed: [.12, 4], acc: [.06, 4], emu: [.06, 4], min: [.05, 2], gen: [.35, 96], tra: [.03, 2], res: [.03, 2], icu: [.05, 120], micu: [.04, 96], imc: [.06, 72], str: [.03, 96], car: [.04, 48], bur: [.01, 240], sur: [.06, 3], ped: [.05, 48], mat: [.05, 36], iso: [.03, 120], kid: [.05, 4] };
const GROUPS: [string, string, string, string][] = [["Basis", "Core", "Base", "Base"], ["Intensiv & Schockraum", "Critical care", "Soins critiques", "Cuidados críticos"], ["Spezialisiert", "Specialist", "Spécialisé", "Especializado"]];
const FLOOR_N: [string, string, string, string][] = [["EG", "Ground", "RDC", "Baja"], ["1. OG", "1st floor", "1er étage", "1.ª planta"], ["2. OG", "2nd floor", "2e étage", "2.ª planta"], ["3. OG", "3rd floor", "3e étage", "3.ª planta"]];
const COVER: [string, string, string][] = [["tra", "Schockraum Trauma", "Trauma bay"], ["res", "Schockraum Innere", "Medical resus"], ["icu", "Intensivstation", "ICU"]];
const wName = (w: Ward) => wardName(w, LANG), wAb = (w: Ward) => wardAb(w, LANG);
const PRESET: [string, number, number, number, number, number][] = [["ed", 0, 0, 0, 3, 3], ["tra", 0, 3, 0, 2, 2], ["res", 0, 5, 0, 2, 2], ["min", 0, 3, 2, 2, 2],
    ["sur", 1, 0, 0, 3, 2], ["icu", 1, 3, 0, 2, 2], ["micu", 1, 5, 0, 2, 2], ["imc", 1, 0, 2, 3, 2], ["car", 1, 3, 2, 2, 2], ["str", 1, 5, 2, 2, 2],
    ["gen", 2, 0, 0, 4, 3], ["ped", 2, 4, 0, 3, 2], ["mat", 2, 4, 2, 3, 2], ["bur", 3, 0, 0, 3, 2], ["iso", 3, 3, 0, 2, 2], ["gen", 3, 0, 2, 5, 2]];

const CI = .14; // corridor half width in cells
const GW = 7, GH = 5, TW = 34, TH = 17, FG = 120, SLAB = 14, W = 760, H = 640, OX = 346, OY0 = 390;
const SS = 2, ZMAX = 5; // canvas backing scale (the scene is redrawn at every zoom, so zooming stays sharp), max zoom
const CW = 600, K = CW / W, CH = Math.round(H * K); // css size of the canvas in rem
const CLOSE_AT = 95, OPEN_AT = 80;
const gnd = (id: string) => id === "ed" || id === "acc" || id === "emu" || id === "kid"; // the emergency department has to be on the ground floor (ambulance entrance)

type Grid = (string | null)[][][];
interface HS { grid: Grid; share: Record<string, number>; manual: boolean; never: boolean; noKids: boolean; uni: boolean; auto: boolean; mode: "easy" | "deep"; kind: string[] | null; preset: number; }
const STORE = new Map<number, HS>();
const floorsOf = (cap: number) => (cap <= 50 ? 1 : cap <= 130 ? 2 : cap <= 220 ? 3 : 4);
// Beds follow the bed slider: floorsOf(cap) floors filled = exactly cap beds, on whichever storeys they are (same formula as WardSystem.Beds in Wards.cs).
// A plan with more cells than that (hospital types fill the whole building) spreads the same beds over all of them.
// Storeys to build on follow the real building (full = unscaled slider maximum), not the scaled beds: at 5% bed capacity every hospital had only a ground floor.
const storeys = (h: Hosp) => floorsOf(Math.max(capOf(h), h.full ?? 0));
const cellsMax = (cap: number) => floorsOf(cap) * GW * GH;
const bedsFor = (cells: number, cap: number, total: number) => Math.round(cells * cap / Math.max(cellsMax(cap), total));
const emptyGrid = (): Grid => Array.from({ length: 4 }, () => Array.from({ length: GH }, () => Array<string | null>(GW).fill(null)));
const cellsOf = (g: Grid, id: string) => { let n = 0; for (const f of g) for (const r of f) for (const c of r) if (c === id) n++; return n; };
const totalCells = (g: Grid) => WARDS.reduce((s, w) => s + cellsOf(g, w.id), 0);

// net price of turning plan a into plan b (WardSystem.SetPlan)
const planCost = (a: Grid, b: Grid, cap: number) => { const ta = totalCells(a), tb = totalCells(b); return Math.round(WARDS.reduce((s, w) => { const d = bedsFor(cellsOf(b, w.id), cap, tb) - bedsFor(cellsOf(a, w.id), cap, ta); return s + d * BUILD[w.id] * (d > 0 ? 1 : REFUND); }, 0)); };
/** n cells shared out by weight, at least one each; the parts always add up to n. */
const shareOut = (ids: string[], wt: Record<string, number>, n: number): [string, number][] => {
    const tot = ids.reduce((s, i) => s + wt[i], 0), rest = Math.max(0, n - ids.length); let acc = 0, done = 0;
    return ids.map(id => { acc += wt[id]; const end = Math.round(rest * acc / tot), k = 1 + end - done; done = end; return [id, k] as [string, number]; });
};
/** Every cell of nF floors filled with the wards by weight, emergency units on the ground floor only, in strips so rooms stay in one piece. */
function fillBuilding(wt: Record<string, number>, nF: number): Grid {
    const ids = Object.keys(wt).sort((a, b) => wt[b] - wt[a]), low = ids.filter(gnd), up = ids.filter(i => !gnd(i)), area = GW * GH, cells = nF * area;
    const sum = (l: string[]) => l.reduce((s, i) => s + wt[i], 0);
    const nLow = !low.length ? 0 : !up.length ? area : Math.max(low.length, Math.min(area, Math.round(cells * sum(low) / sum(ids))));
    const g = emptyGrid(); let k = 0;
    for (const [id, n] of [...(low.length ? shareOut(low, wt, nLow) : []), ...(up.length ? shareOut(up, wt, cells - nLow) : [])])
        for (let j = 0; j < n && k < cells; j++, k++) { const f = Math.floor(k / area), i = k % area, x = Math.floor(i / GH), y = i % GH; g[f][x % 2 ? GH - 1 - y : y][x] = id; }
    return g;
}

function init(cap: number): HS {
    const grid = emptyGrid(), nF = floorsOf(cap);
    let beds = 0;
    for (const [id, f, x, y, w, h] of PRESET) {
        if (f >= nF || !wardUnlocked(id) || beds + bedsFor(w * h, cap, 0) > cap) continue;
        for (let j = y; j < y + h; j++) for (let i = x; i < x + w; i++) grid[f][j][i] = id;
        beds += bedsFor(w * h, cap, 0);
    }
    const share: Record<string, number> = {}; for (const w of WARDS) share[w.id] = w.amb;
    return { grid, share, manual: false, never: true, noKids: false, uni: false, auto: false, mode: "deep", kind: null, preset: -1 };
}

// hospital types for Easy mode: the ward mix (relative bed shares) the preset builds; null = every unlocked ward by expected demand
const PRESET_INFO: [string, string, string, string][] = [
    ["Allgemeinkrankenhaus: alle freigeschalteten Stationen passend zum erwarteten Bedarf.", "General hospital: every unlocked ward sized to the expected demand.", "Hôpital général : tous les services débloqués selon la demande attendue.", "Hospital general: todas las unidades desbloqueadas según la demanda esperada."],
    ["Traumazentrum: Unfallambulanz, Schockraum, OP, Intensiv. Keine Kinder.", "Trauma hospital: accident unit, trauma bay, surgery and intensive care. No children.", "Hôpital de traumatologie : urgences traumatologiques, déchocage, bloc et réanimation. Pas d'enfants.", "Hospital de trauma: unidad de accidentes, box vital, quirófano y UCI. Sin niños."],
    ["Innere Klinik ohne Unfallambulanz: internistische Notaufnahme, Schockraum Innere, Kardiologie, Stroke Unit, Intensiv.", "Internal hospital without an accident unit: medical emergency unit, medical resus, cardiology, stroke and intensive care.", "Hôpital de médecine interne sans traumatologie : urgences médicales, déchocage médical, cardiologie, AVC et réanimation.", "Hospital de medicina interna sin unidad de accidentes: urgencias médicas, box vital médico, cardiología, ictus y UCI."],
    ["Geburtsklinik: nur Geburtshilfe mit Kinderstation, OP und Normalstation.", "Maternity hospital: maternity only, with paediatrics, surgery and a general ward.", "Maternité : maternité seule, avec pédiatrie, bloc et médecine générale.", "Hospital de maternidad: solo maternidad, con pediatría, quirófano y planta general."],
    ["Kinderklinik: Kindernotaufnahme und Unfallambulanz, Kinderstation, Intensiv und OP.", "Children's hospital: children's emergency and an accident unit, paediatrics, intensive care and surgery.", "Hôpital pour enfants : urgences pédiatriques et traumatologiques, pédiatrie, réanimation et bloc.", "Hospital infantil: urgencias pediátricas y de trauma, pediatría, UCI y quirófano."],
];
const PRESETS: [string, string, string, string, Record<string, number> | null][] = [
    ["Allgemein", "General", "Général", "General", null],
    ["Trauma", "Trauma", "Trauma", "Trauma", { acc: .12, tra: .12, sur: .18, icu: .14, imc: .08, bur: .05, min: .05, gen: .26 }],
    ["Innere", "Internal", "Interne", "Interna", { emu: .14, res: .1, icu: .1, micu: .12, imc: .1, car: .1, str: .08, iso: .04, gen: .22 }],
    ["Geburt", "Maternity", "Maternité", "Maternidad", { mat: .55, ped: .1, sur: .1, gen: .25 }],
    ["Kinder", "Children", "Enfants", "Niños", { kid: .16, acc: .08, ped: .3, res: .06, icu: .1, sur: .1, gen: .2 }],
];
// Saved plans (WardSystem, Wards.cs): "1|mode|preset|manual|never|kind|shares|grid|nochildren|university", grid = 4 floors x GH x GW chars, '.' empty, 'a'+i = WARDS[i].
const SYNC = new Map<number, string>(); // last plan of each hospital that the game has (or was sent)
const encode = (st: HS) => ["1", st.mode === "easy" ? "e" : "d", st.preset, st.manual ? 1 : 0, st.never ? 1 : 0, st.kind ? st.kind.join(",") : "*", WARDS.map(w => st.share[w.id]).join(","),
    st.grid.map(f => f.map(r => r.map(c => c ? String.fromCharCode(97 + WARDS.findIndex(w => w.id === c)) : ".").join("")).join("")).join(""), st.noKids ? 1 : 0, st.uni ? 1 : 0].join("|");
const decode = (p: string, cap: number): HS => {
    const a = p.split("|"), st = init(cap);
    if (a.length < 8) return st;
    st.mode = a[1] === "e" ? "easy" : "deep"; st.preset = +a[2]; st.manual = a[3] === "1"; st.never = a[4] === "1"; st.noKids = a[8] === "1"; st.uni = a[9] === "1";
    st.kind = a[5] === "*" ? null : a[5].split(",").filter(Boolean);
    a[6].split(",").forEach((v, i) => { if (WARDS[i]) st.share[WARDS[i].id] = +v; });
    const g = emptyGrid(); let k = 0;
    for (let f = 0; f < 4; f++) for (let y = 0; y < GH; y++) for (let x = 0; x < GW; x++) g[f][y][x] = WARDS[a[7].charCodeAt(k++) - 97]?.id ?? null;
    st.grid = g; return st;
};
/** Plan of a hospital: the saved one from the game, else a default layout that only becomes real (and is saved) once the player edits it. */
const stateOf = (h: Hosp): HS => {
    const srv = savedPlan(h.id, h.ver);
    if (srv && SYNC.get(h.id) !== srv) { STORE.set(h.id, decode(srv, capOf(h))); SYNC.set(h.id, srv); }
    if (!STORE.has(h.id)) { const st = init(capOf(h)); STORE.set(h.id, st); SYNC.set(h.id, encode(st)); }
    return STORE.get(h.id)!;
};

/** Hospital type pi (PRESETS) for a hospital: fills every floor of the building, the beds of the slider are spread over it. null = no ward of it is unlocked. */
const presetPlan = (h: Hosp, pi: number) => {
    const raw = PRESETS[pi][4], wt: Record<string, number> = raw ?? Object.fromEntries(WARDS.filter(w => w.id !== "acc" && w.id !== "emu").map(w => [w.id, DEM[w.id][0]]));
    const ids = Object.keys(wt).filter(wardUnlocked);
    if (!ids.length) return null;
    const grid = fillBuilding(Object.fromEntries(ids.map(i => [i, wt[i]])), storeys(h));
    const cost = isLive() && !savedPlan(h.id, h.ver) ? 0 : planCost(stateOf(h).grid, grid, capOf(h)); // the first plan of a hospital is free (Wards.cs)
    return { grid, cost, kind: raw ? Object.keys(raw) : null };
};

// Material 3 look: flat tonal surfaces, rounded corners, soft shadow under the selected floor, pale ward containers with a darker tone for the outline.
// Colours are the tokens of .shell / .shell.dark in ems-panel.module.scss.
const PAL = {
    light: { paper: "#ffffff", paper2: "#f0f1f7", slabL: "#e1e2ea", slabL2: "#cfd1db", slabR: "#d3d5de", slabR2: "#c0c3ce", wall: "#ecedf5", wall2: "#f3f3fa", edge: "#c4c6d0", gridline: "#e6e7ee", sel: "#415f91", ink: "#191c20", shadow: "rgba(25,28,32,0.16)", tone: 0.62 },
    dark: { paper: "#2c3036", paper2: "#262a30", slabL: "#363b42", slabL2: "#2d3138", slabR: "#262a30", slabR2: "#1f2328", wall: "#252a30", wall2: "#20242a", edge: "#44474e", gridline: "#343941", sel: "#aac7ff", ink: "#e2e2e9", shadow: "rgba(0,0,0,0.4)", tone: 0.5 },
};
const ERR = "#e8473e";
const hexRgb = (c: string) => c[0] === "#" ? [1, 3, 5].map(i => parseInt(c.slice(i, i + 2), 16)) : c.slice(4, -1).split(",").map(Number); // also mix()'s own rgb() output: nested mixes were rgb(NaN,...)
const mix = (a: string, b: string, k: number) => { const x = hexRgb(a), y = hexRgb(b); return `rgb(${x.map((v, i) => Math.round(v + (y[i] - v) * k)).join(",")})`; };

interface View { nF: number; floor: number; grid: Grid; fa: number[]; close: number; births: Map<string, number>; pal: typeof PAL.light;
    preview: { cells: [number, number][]; color: string; ok: boolean } | null; pvOnly?: boolean; now: number; z: number; tx: number; ty: number; S: number; }
const Pt = (nF: number, f: number, x: number, y: number): [number, number] => [OX + (x - y) * TW, OY0 - (4 - nF) * FG / 2 - f * FG + (x + y) * TH];
const easeOut = (x: number) => 1 - Math.pow(1 - x, 4);

function components(g: Grid, f: number) {
    const seen = new Set<number>(), out: { id: string; cells: [number, number][] }[] = [];
    for (let y = 0; y < GH; y++) for (let x = 0; x < GW; x++) {
        const id = g[f][y][x]; if (!id || seen.has(y * 9 + x)) continue;
        const st: [number, number][] = [[x, y]], cells: [number, number][] = []; seen.add(y * 9 + x);
        while (st.length) {
            const [cx, cy] = st.pop()!; cells.push([cx, cy]);
            for (const [dx, dy] of [[1, 0], [-1, 0], [0, 1], [0, -1]]) {
                const nx = cx + dx, ny = cy + dy;
                if (nx >= 0 && ny >= 0 && nx < GW && ny < GH && g[f][ny][nx] === id && !seen.has(ny * 9 + nx)) { seen.add(ny * 9 + nx); st.push([nx, ny]); }
            }
        }
        out.push({ id, cells });
    }
    return out;
}

function draw(ctx: CanvasRenderingContext2D, v: View) {
    const { nF, pal, z, tx, ty, S } = v, P = (f: number, x: number, y: number) => Pt(nF, f, x, y);
    type XY = [number, number];
    const dn = (p: XY, d: number): XY => [p[0], p[1] + d];
    const mid = (a: XY, b: XY): XY => [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2];
    // closed polygon with rounded corners (arcTo from edge midpoint to edge midpoint)
    const path = (pts: XY[], r: number) => {
        const n = pts.length, s0 = mid(pts[n - 1], pts[0]); ctx.beginPath(); ctx.moveTo(s0[0], s0[1]);
        for (let i = 0; i < n; i++) { const e = mid(pts[i], pts[(i + 1) % n]); ctx.arcTo(pts[i][0], pts[i][1], e[0], e[1], r); }
        ctx.closePath();
    };
    const fill = (pts: XY[], r: number, c: string | CanvasGradient) => { path(pts, r); ctx.fillStyle = c; ctx.fill(); };
    const flat = (pts: XY[], c: string) => { ctx.beginPath(); pts.forEach((p, i) => (i ? ctx.lineTo(p[0], p[1]) : ctx.moveTo(p[0], p[1]))); ctx.closePath(); ctx.fillStyle = c; ctx.fill(); };
    const outline = (pts: XY[], r: number, c: string, w: number) => { path(pts, r); ctx.strokeStyle = c; ctx.lineWidth = w; ctx.stroke(); };
    const line = (a: XY, b: XY, c: string, w: number) => { ctx.strokeStyle = c; ctx.lineWidth = w; ctx.lineCap = "round"; ctx.beginPath(); ctx.moveTo(a[0], a[1]); ctx.lineTo(b[0], b[1]); ctx.stroke(); };
    const grad = (a: XY, b: XY, c1: string, c2: string) => { const g = ctx.createLinearGradient(a[0], a[1], b[0], b[1]); g.addColorStop(0, c1); g.addColorStop(1, c2); return g; };
    const cellPts = (f: number, x: number, y: number): XY[] => [P(f, x, y), P(f, x + 1, y), P(f, x + 1, y + 1), P(f, x, y + 1)];
    ctx.setTransform(1, 0, 0, 1, 0, 0); ctx.clearRect(0, 0, W * S, H * S);
    ctx.lineJoin = "round"; ctx.setTransform(S * z, 0, 0, S * z, S * tx, S * ty); // zoom + pan; the canvas is drawn at S times the css size so zoomed views stay sharp
    if (v.pvOnly) { // overlay canvas: hover / drag preview only, so the heavy scene is not redrawn on every mouse move
        if (v.preview) for (const [x, y] of v.preview.cells) { ctx.globalAlpha = .6; fill(cellPts(v.floor, x, y), 2, v.preview.ok ? v.preview.color : ERR); ctx.globalAlpha = 1; outline(cellPts(v.floor, x, y), 2, pal.sel, 2); }
        return;
    }

    for (let f = 0; f < nF - 1; f++) for (const [x, y] of [[GW, 0], [GW, GH], [0, GH]]) { ctx.globalAlpha = .7; line(dn(P(f + 1, x, y), SLAB), P(f, x, y), pal.edge, 1.5); }
    ctx.globalAlpha = 1;

    // ---- procedural furniture: iso boxes in cell-local coordinates (x0,y0,w,d in cells, h/z0 in px), seeded per cell so every room looks different but stays stable.
    // Level of detail follows the zoom: dl 0 = clean shapes, 1 = outlines, shadows, wheels, rails, patients, tubes, 2 = seams, drawers, tiles, instruments.
    const dl = z > 2.6 ? 2 : z > 1.7 ? 1 : 0, FH = 1.3, K = 1 / Math.max(1, z * .6); // K keeps hairlines thin when zoomed
    const hs = (f: number, x: number, y: number, k: number) => { let h = Math.imul(f + 1, 73856093) ^ Math.imul(x + 7, 19349663) ^ Math.imul(y + 3, 83492791) ^ Math.imul(k + 1, 2654435761); h = Math.imul(h ^ (h >>> 13), 1274126177); return ((h ^ (h >>> 16)) >>> 0) / 4294967295; };
    // box = room insets [left, top, right, bottom] in cells: the strip outside is corridor, furniture lives inside
    const furnish = (f: number, cx: number, cy: number, id: string, base: number, box: number[]) => {
        const [il, it, ir, ib] = box, sx = 1 - il - ir, sy = 1 - it - ib;
        const col = BY[id].c, sheet = pal.paper, frame = "#9aa3b2", dark = "#3b4250", r = (k: number) => hs(f, cx, cy, k), L = (x: number, y: number, h = 0) => dn(P(f, cx + il + x * sx, cy + it + y * sy), -h * FH);
        const ln = (a: XY, b: XY, c: string, w: number) => line(a, b, c, w * K);
        const dot = (p: XY, rad: number, c: string) => { ctx.beginPath(); ctx.arc(p[0], p[1], rad, 0, 6.3); ctx.fillStyle = c; ctx.fill(); };
        const bx = (x0: number, y0: number, w: number, d: number, h: number, c: string, z0 = 0) => {
            const a = L(x0, y0, z0 + h), b = L(x0 + w, y0, z0 + h), c2 = L(x0 + w, y0 + d, z0 + h), d2 = L(x0, y0 + d, z0 + h), lc = L(x0 + w, y0 + d, z0), lb = L(x0 + w, y0, z0), ld = L(x0, y0 + d, z0);
            if (dl && z0 === 0) { ctx.globalAlpha = base * .16; flat([L(x0, y0), L(x0 + w + .05, y0 + .01), L(x0 + w + .06, y0 + d + .06), L(x0 + .01, y0 + d + .05)], pal.ink); ctx.globalAlpha = base; }
            flat([ld, lc, c2, d2], mix(c, pal.ink, .1)); flat([lc, lb, b, c2], mix(c, pal.ink, .24)); flat([a, b, c2, d2], c);
            if (dl) { ctx.strokeStyle = mix(c, pal.ink, .38); ctx.lineWidth = .5 * K; ctx.beginPath(); ctx.moveTo(d2[0], d2[1]); ctx.lineTo(c2[0], c2[1]); ctx.lineTo(b[0], b[1]); ctx.moveTo(c2[0], c2[1]); ctx.lineTo(lc[0], lc[1]); ctx.stroke(); }
        };
        const pole = (x0: number, y0: number, h: number, c = frame) => ln(L(x0, y0), L(x0, y0, h), c, 1.4);
        const bed = (x0: number, y0: number, sc: number, kids: boolean, k: number) => { // hospital bed, head on the far side
            const w = .4 * sc, d = .84 * sc, bl = mix(col, sheet, .35);
            if (dl) for (const [wx, wy] of [[x0 + .03, y0 + .05], [x0 + w - .03, y0 + .05], [x0 + .03, y0 + d - .05], [x0 + w - .03, y0 + d - .05]]) dot(L(wx, wy, .6), 1.5, dark);
            bx(x0, y0, w, .04, 11, frame); bx(x0, y0, w, d, 2, frame, 1); bx(x0 + .015, y0 + .04, w - .03, d - .06, 3, mix(sheet, col, .1), 3);
            bx(x0 + .05, y0 + .06, w - .1, .14 * sc, 2.5, sheet, 6); bx(x0 + .015, y0 + .3 * sc, w - .03, d - .34 * sc, .8, bl, 6);
            if (dl) {
                bx(x0, y0 + d - .03, w, .03, 6, frame, 1); // footboard
                if (kids || dl > 1) for (const sx of [x0, x0 + w - .012]) bx(sx, y0 + .22, .012, d - .3, 4, "#d6dbe6", 5); // side rails
                if (r(10 + k) > .45) { bx(x0 + .07, y0 + .32 * sc, w - .14, d * .42, 1.4, mix(col, sheet, .15), 6.8); dot(L(x0 + w / 2, y0 + .13 * sc, 8.8), 2.7, "#f1c9a5"); } // patient: body under the blanket, head on the pillow
            }
            if (dl > 1) for (const yy of [.42, .56, .7]) { const p = L(x0 + .03, y0 + yy * d / .84, 6.8), q = L(x0 + w - .03, y0 + yy * d / .84, 6.8); ln(p, q, mix(bl, pal.ink, .22), .5); }
        };
        const monitor = (x0: number, y0: number, kind: number) => { // stand + screen with traces
            pole(x0, y0, 12, dark); bx(x0 - .06, y0 - .045, .12, .09, 7, dark, 12);
            const a = L(x0 - .052, y0 + .045, 17), b = L(x0 + .052, y0 + .045, 17), n = dl ? 12 : 6; ctx.lineWidth = 1 * K;
            const trace = (dy: number, c: string, amp: number) => { ctx.strokeStyle = c; ctx.beginPath(); ctx.moveTo(a[0], a[1] + dy); for (let i = 1; i <= n; i++) ctx.lineTo(a[0] + (b[0] - a[0]) * i / n, a[1] + (b[1] - a[1]) * i / n + dy + (i % 4 === 0 ? -amp : i % 4 === 1 ? amp * .5 : 0)); ctx.stroke(); };
            trace(0, kind ? "#6ee7a0" : "#7ad7ff", 2.4); if (dl) { trace(3.5, "#ffd166", 1.2); ln([a[0], a[1] + 6.3], [a[0] + (b[0] - a[0]) * .5, a[1] + (b[1] - a[1]) * .5 + 6.3], "#ff7a7a", 1.4); }
        };
        const drip = (x0: number, y0: number) => {
            pole(x0, y0, 22); const t = L(x0, y0, 22); flat([[t[0] - 3, t[1]], [t[0] + 3, t[1]], [t[0] + 2.4, t[1] + 8], [t[0] - 2.4, t[1] + 8]], "#e8f4ff");
            if (dl) { dot([t[0], t[1] + 10], 1.1, "#bcd9ea"); ln([t[0], t[1] + 11], L(x0 + (x0 < .5 ? .13 : -.13), y0 + .22, 9), "#cfe3ee", .8); ln(L(x0 - .04, y0), L(x0 + .04, y0), frame, 1.6); }
        };
        const lamp = (x0: number, y0: number) => {
            pole(x0, y0, 28); const t = L(x0, y0, 28);
            if (dl) { ctx.globalAlpha = base * .12; flat([[t[0] - 6, t[1]], [t[0] + 6, t[1]], L(x0 + .3, y0 + .1, 7), L(x0 + .08, y0 + .55, 7)], "#fff2a8"); ctx.globalAlpha = base; }
            // cohtml has no ctx.ellipse (it threw and left every later room without its interior): draw the lamp head as a polygon
            const oval = (rx: number, ry: number): XY[] => Array.from({ length: 12 }, (_, i) => [t[0] + rx * Math.cos(i * Math.PI / 6), t[1] + ry * Math.sin(i * Math.PI / 6)]);
            flat(oval(9, 4.5), "#fff4c2"); ctx.strokeStyle = frame; ctx.lineWidth = 1 * K; ctx.stroke();
            if (dl > 1) flat(oval(5, 2.4), "#fffbe6");
        };
        const table = (x0: number, y0: number, k: number) => {
            bx(x0 + .12, y0 + .1, .1, .6, 4, frame); bx(x0, y0, .36, .84, 2.5, mix(col, sheet, .5), 4); bx(x0 + .06, y0 + .04, .22, .12, 1.5, sheet, 6.5);
            if (dl && r(20 + k) > .35) { bx(x0 + .06, y0 + .22, .24, .55, 1.6, "#9ed3b6", 6.5); dot(L(x0 + .18, y0 + .12, 8.5), 2.8, "#f1c9a5"); } // patient under a green drape
        };
        const curtain = (x0: number, y0: number, y1: number, c: string, a: number) => { // ruffled privacy curtain hanging from a rail
            const n = dl ? 15 : 7, top: XY[] = [], bot: XY[] = []; for (let i = 0; i <= n; i++) { const y = y0 + (y1 - y0) * i / n; bot.push(L(x0, y)); top.push(L(x0 + (i % 2 ? .014 : -.014), y, 17 + (i % 2 ? 1 : 0))); }
            ctx.globalAlpha = base * a; flat([...top, ...bot.slice().reverse()], c); ctx.globalAlpha = base * a * .75;
            for (let i = 1; i < n; i++) ln(top[i], bot[i], mix(c, pal.ink, .25), .8); ctx.globalAlpha = base;
            ln(L(x0, y0, 18), L(x0, y1, 18), frame, 1.3); if (dl) for (let i = 0; i <= n; i += 1) dot(L(x0, y0 + (y1 - y0) * i / n, 18), .9 * K, "#6b7280");
        };
        const cabinet = (x0: number, y0: number) => { bx(x0, y0, .11, .13, 5, "#d9dde6"); if (dl > 1) for (const t of [.33, .66]) { const a = L(x0, y0 + .13, 5 * t), b = L(x0 + .11, y0 + .13, 5 * t); ln(a, b, "#8b93a3", .6); } };
        const chair = (x0: number, y0: number) => { const c = mix(col, dark, .3); if (dl) for (const [lx, ly] of [[0, 0], [.11, 0], [0, .11], [.11, .11]]) ln(L(x0 + lx, y0 + ly), L(x0 + lx, y0 + ly, 3), dark, .9); bx(x0, y0, .12, .12, 2, c, 3); bx(x0, y0 + .1, .12, .03, 6, c, 3); };
        const block = (x0: number, y0: number, c: string) => bx(x0, y0, .07, .07, 4, c);
        const plant = (x0: number, y0: number) => { bx(x0, y0, .07, .07, 4, "#a8794f"); if (dl) { for (const [ox, oy, rad] of [[0, 0, 3.4], [-3, 2, 2.6], [3, 2, 2.6]]) { const p = L(x0 + .035, y0 + .035, 6); dot([p[0] + ox, p[1] + oy - 1], rad, "#5fa06a"); } } else bx(x0, y0, .07, .07, 3, "#6aa56b", 4); };
        const pair = (sc = 1, rail = false) => { bed(.06, .08, sc, rail, 0); bed(.54, .08, sc, rail, 1); };
        const quad = (x0: number, y0: number, x1: number, y1: number, c: string, z = 0) => flat([L(x0, y0, z), L(x1, y0, z), L(x1, y1, z), L(x0, y1, z)], c);
        const tiles = (n: number, c: string, a: number) => { if (!dl) return; ctx.globalAlpha = base * a; for (let i = 1; i < n; i++) { ln(L(i / n, 0), L(i / n, 1), c, .5); ln(L(0, i / n), L(1, i / n), c, .5); } ctx.globalAlpha = base; };
        const playMat = (x0: number, y0: number, w: number, d: number) => { // four bright squares
            const cs = ["#ff6b6b", "#ffd93d", "#6bcb77", "#4d96ff"]; ctx.globalAlpha = base * .7;
            for (let i = 0; i < 2; i++) for (let j = 0; j < 2; j++) quad(x0 + i * w / 2, y0 + j * d / 2, x0 + (i + 1) * w / 2, y0 + (j + 1) * d / 2, cs[i + j * 2]);
            ctx.globalAlpha = base;
        };
        const stripes = (y0: number) => { for (let i = 0; i < 8; i++) flat([L(i / 8, y0), L((i + .5) / 8, y0), L((i + .5) / 8 + .04, y0 + .06), L(i / 8 + .04, y0 + .06)], i % 2 ? "#2b2d31" : "#f6c453"); };
        const bayLines = (x0: number, y0: number, x1: number, y1: number) => { if (!dl) return; const c = "#f6c453"; ln(L(x0, y0), L(x1, y0), c, 1.4); ln(L(x1, y0), L(x1, y1), c, 1.4); ln(L(x1, y1), L(x0, y1), c, 1.4); ln(L(x0, y1), L(x0, y0), c, 1.4); };
        const desk = () => { const wood = "#c8b49a"; bx(.08, .56, .5, .12, 6, wood); bx(.46, .2, .12, .36, 6, wood); bx(.1, .58, .46, .08, .6, "#efe4d3", 6); if (dl) bx(.3, .5, .1, .03, 4, dark, 6); };
        const seats = (y0: number, n: number) => { for (let i = 0; i < n; i++) chair(.08 + i * .22, y0); };
        const cot = (x0: number, y0: number) => { bx(x0, y0, .18, .26, 4, "#f1e4d8"); bx(x0 + .02, y0 + .02, .14, .22, 1, sheet, 4); if (dl) dot(L(x0 + .09, y0 + .07, 5.5), 1.8, "#f1c9a5"); };
        const tub = (x0: number, y0: number) => { bx(x0, y0, .36, .5, 5, "#e6eef5"); quad(x0 + .04, y0 + .04, x0 + .32, y0 + .46, "#8fd3f4", 5); };
        const tower = (x0: number, y0: number) => { bx(x0, y0, .12, .12, 15, "#cfd5e2"); if (dl) ["#6ee7a0", "#ffd166", "#7ad7ff"].forEach((c, k) => bx(x0 + .015, y0 + .12, .09, .004, 1.6, c, 4 + k * 3.5)); };
        const glass = (x0: number) => { const p = L(x0, .05), q = L(x0, .95); ctx.globalAlpha = base * .3; flat([p, q, dn(q, -22), dn(p, -22)], "#bfe6f2"); ctx.globalAlpha = base; ln(dn(p, -22), dn(q, -22), "#7fb7cc", 1.1); ln(p, dn(p, -22), "#7fb7cc", 1.1); };
        const trolley = (x0: number, y0: number) => { bx(x0, y0, .3, .6, 2, frame, 3); bx(x0 + .02, y0 + .03, .26, .54, 1, mix(col, sheet, .6), 5); if (dl) for (const [wx, wy] of [[.03, .05], [.27, .05], [.03, .55], [.27, .55]]) dot(L(x0 + wx, y0 + wy, .6), 1.4, dark); };
        // each ward its own room: floor, furniture and fittings
        if (dl) for (let i = 1; i < 4; i++) { ctx.globalAlpha = base * .1; ln(L(i / 4, 0), L(i / 4, 1), pal.ink, .5); ln(L(0, i / 4), L(1, i / 4), pal.ink, .5); ctx.globalAlpha = base; } // floor tiles
        const theatre = id === "tra" || id === "sur" || (id === "res" && r(1) > .5); // operating / resus tables instead of beds
        if (theatre) {
            tiles(8, "#9fb4c7", .35); if (id === "tra") bayLines(.24, .04, .74, .96);
            table(.32, .1, 0); lamp(.14, .22); monitor(.84, .3, 1); bx(.76, .6, .15, .11, 5, "#d9dde6");
            if (dl > 1) { bx(.77, .61, .04, .04, 1, "#e5484d", 5); bx(.83, .63, .05, .05, 1.2, "#3b82f6", 5); bx(.88, .62, .02, .07, 1, "#cbd5e1", 5); }
            if (id === "res") bx(.06, .72, .1, .1, 5, "#e5484d");
            if (id === "sur") tower(.06, .06);
        }
        else if (id === "ed") { desk(); seats(.82, 4); monitor(.84, .12, 0); if (r(2) > .4) trolley(.66, .26); }
        else if (id === "acc" || id === "emu" || id === "min") {
            trolley(.06, .08); if (id !== "min") monitor(.42, .1, id === "emu" ? 1 : 0); else cabinet(.42, .1);
            bed(.56, .08, .9, false, 1); seats(.84, id === "min" ? 4 : 2); if (id === "acc") bayLines(.02, .02, .4, .72);
        }
        else if (id === "kid") { playMat(.06, .5, .4, .44); bed(.56, .08, .7, true, 0); monitor(.5, .12, 0); block(.12, .58, "#e5484d"); block(.3, .74, "#3b82f6"); seats(.86, 1); }
        else if (id === "ped") { pair(.8, true); playMat(.3, .72, .36, .22); block(.4, .82, "#e5484d"); block(.47, .86, "#3b82f6"); }
        else if (id === "mat") { bed(.06, .08, 1, false, 0); cot(.58, .1); cot(.58, .48); if (dl) bx(.8, .78, .14, .14, 5, "#f7d6e6"); }
        else if (id === "bur") { bed(.06, .08, 1, false, 0); tub(.56, .3); drip(.5, .08); }
        else if (id === "car" || id === "str") { bed(.06, .08, 1, false, 0); monitor(.5, .12, id === "car" ? 1 : 0); tower(.62, .1); chair(.7, .7); if (id === "str") tiles(4, "#3fb8c9", .25); }
        else if (id === "iso") { pair(); glass(.5); drip(.46, .2); stripes(.9); }
        else if (id === "icu" || id === "micu") { pair(); glass(.5); tower(.44, .62); drip(.06, .05); drip(.94, .05); monitor(.5, .12, r(2) > .5 ? 1 : 0); }
        else { // gen, imc
            pair(); if (id === "imc") monitor(.5, .12, r(2) > .5 ? 1 : 0); else cabinet(.45, .12);
            if (id === "imc" || r(3) > .5) drip(.05 + .9 * (r(3) > .75 ? 1 : 0), .08);
            if (r(5) > .4) chair(.9, .7);
        }
        if ((id === "gen" || id === "imc" || id === "ped") && r(6) > .25) curtain(.5, .02, .98, id === "ped" ? "#fff0b8" : mix(col, sheet, .55), .62);
        if (r(7) > .75 && !theatre) plant(.88, .86);
    };

    // skip rooms outside the zoomed view; 50 above a cell covers its tallest furniture (lamps, about 42)
    const vx0 = -tx / z, vy0 = -ty / z, vx1 = (W - tx) / z, vy1 = (H - ty) / z;
    const inView = (f: number, x: number, y: number) => { const p = P(f, x, y); return p[0] + TW + 8 > vx0 && p[0] - TW - 8 < vx1 && p[1] + 2 * TH + 8 > vy0 && p[1] - 50 < vy1; };
    const drawFloor = (f: number, tt: number) => {
        const base = .5 + .5 * tt, g = v.grid[f], WH = 9 * (.5 + .5 * tt);
        const A = P(f, 0, 0), B = P(f, GW, 0), C = P(f, GW, GH), D = P(f, 0, GH);
        // slab: two flat side faces meeting in a clean front edge (no canvas shadowBlur: slow in cohtml and smeared the scene)
        ctx.globalAlpha = base;
        flat([D, C, dn(C, SLAB), dn(D, SLAB)], pal.slabL); flat([C, B, dn(B, SLAB), dn(C, SLAB)], pal.slabR); flat([A, B, C, D], pal.paper);
        ctx.strokeStyle = pal.edge; ctx.lineWidth = 1.2; ctx.beginPath(); ctx.moveTo(D[0], D[1] + SLAB); ctx.lineTo(C[0], C[1] + SLAB); ctx.lineTo(B[0], B[1] + SLAB); ctx.moveTo(C[0], C[1]); ctx.lineTo(C[0], C[1] + SLAB); ctx.stroke();
        ctx.beginPath(); ctx.moveTo(A[0], A[1]); ctx.lineTo(B[0], B[1]); ctx.lineTo(C[0], C[1]); ctx.lineTo(D[0], D[1]); ctx.closePath(); ctx.fillStyle = grad(A, C, pal.paper, pal.paper2); ctx.fill(); ctx.strokeStyle = pal.edge; ctx.lineWidth = 1.5; ctx.stroke();
        if (tt > .5) { for (let i = 1; i < GW; i++) line(P(f, i, 0), P(f, i, GH), pal.gridline, 1); for (let j = 1; j < GH; j++) line(P(f, 0, j), P(f, GW, j), pal.gridline, 1); }
        // rooms: pale tonal container floor, inset where they face another ward or empty floor (that strip is corridor)
        const cells: [number, number][] = []; for (let y = 0; y < GH; y++) for (let x = 0; x < GW; x++) if (g[y][x] && inView(f, x, y)) cells.push([x, y]);
        cells.sort((a, b) => a[0] + a[1] - (b[0] + b[1])); // far to near
        const SIDES: [number, number][] = [[0, -1], [-1, 0], [0, 1], [1, 0]]; // N W S E
        const near = (x: number, y: number, s: number) => { const nx = x + SIDES[s][0], ny = y + SIDES[s][1]; return nx < 0 || ny < 0 || nx >= GW || ny >= GH ? "out" : g[ny][nx]; };
        const insetOf = (x: number, y: number) => { const id = g[y][x]; return [1, 0, 3, 2].map(s => { const o = near(x, y, s); return o === "out" || o === id ? 0 : CI; }); }; // l t r b
        const boxPts = (x: number, y: number, b: number[]): XY[] => [P(f, x + b[0], y + b[1]), P(f, x + 1 - b[2], y + b[1]), P(f, x + 1 - b[2], y + 1 - b[3]), P(f, x + b[0], y + 1 - b[3])];
        const corridor = mix(pal.paper2, pal.edge, .45);
        for (const [x, y] of cells) {
            flat(cellPts(f, x, y), corridor);
            if (tt > .5) for (let s = 0; s < 4; s++) { // centre line between two rooms: short dashes on the shared edge
                const o = near(x, y, s); if (o === "out" || o === null || o === g[y][x] || s > 1) continue;
                const [a, c] = s === 0 ? [P(f, x, y), P(f, x + 1, y)] : [P(f, x, y), P(f, x, y + 1)];
                for (let k = 0; k < 3; k++) line([a[0] + (c[0] - a[0]) * (k / 3 + .06), a[1] + (c[1] - a[1]) * (k / 3 + .06)], [a[0] + (c[0] - a[0]) * (k / 3 + .22), a[1] + (c[1] - a[1]) * (k / 3 + .22)], pal.paper, 1.2);
            }
        }
        for (const [x, y] of cells) {
            const id = g[y][x]!, pt = boxPts(x, y, insetOf(x, y)), b = v.births.get(f + ":" + x + ":" + y), e = b ? easeOut(Math.min(1, (v.now - b) / 180)) : 1, sc = (.96 + .04 * e) * 1.015;
            const cx = (pt[0][0] + pt[2][0]) / 2, cy = (pt[0][1] + pt[2][1]) / 2, tone = mix(BY[id].c, pal.paper, pal.tone);
            ctx.globalAlpha = base * e; flat(pt.map(p => [cx + (p[0] - cx) * sc, cy + (p[1] - cy) * sc] as XY), tone);
            ctx.globalAlpha = base;
        }
        // room walls + furniture, far to near: far walls, furniture, then near walls so items tuck behind the front walls
        for (const [x, y] of cells) {
            const id = g[y][x]!, box = insetOf(x, y), p = boxPts(x, y, box), tone = mix(BY[id].c, pal.paper, pal.tone), strong = mix(BY[id].c, pal.ink, .15);
            const edges: [number, number, XY, XY, string][] = [[0, -1, p[0], p[1], mix(tone, pal.paper, .45)], [-1, 0, p[0], p[3], mix(tone, pal.paper, .3)], [0, 1, p[3], p[2], mix(strong, pal.paper, .25)], [1, 0, p[1], p[2], mix(strong, pal.ink, .1)]];
            const wall = ([dx, dy, a, c, shade]: [number, number, XY, XY, string], s: number) => {
                const nx = x + dx, ny = y + dy, o = nx < 0 || ny < 0 || nx >= GW || ny >= GH ? "out" : g[ny][nx];
                if (o === id) return;
                const at = (k: number): XY => [a[0] + (c[0] - a[0]) * k, a[1] + (c[1] - a[1]) * k];
                const seg = (k0: number, k1: number) => { const q0 = at(k0), q1 = at(k1); flat([q0, q1, dn(q1, -WH), dn(q0, -WH)], shade); line(dn(q0, -WH), dn(q1, -WH), mix(BY[id].c, pal.ink, .3), 1.6); };
                // a door onto the corridor in every other wall segment that faces one
                if (o !== "out" && (x * 3 + y * 5 + s) % 2 === 0) { seg(0, .3); seg(.7, 1); line(dn(at(.3), -WH), dn(at(.7), -WH), mix(BY[id].c, pal.ink, .3), 1); }
                else seg(0, 1);
            };
            wall(edges[0], 0); wall(edges[1], 1);
            if (tt > .5) furnish(f, x, y, id, base, box);
            wall(edges[2], 2); wall(edges[3], 3);
        }
        // lift shaft on the back right edge, one storey per floor so the floors stack into one shaft
        const lx = GW, ly = .25, lw = .7, ld = .7, LH = FG - SLAB, steel = mix(pal.slabR, pal.ink, .12);
        const l0 = P(f, lx, ly + ld), l1 = P(f, lx + lw, ly + ld), l2 = P(f, lx + lw, ly), l3 = P(f, lx, ly);
        flat([l0, l1, dn(l1, -LH), dn(l0, -LH)], pal.slabL); flat([l1, l2, dn(l2, -LH), dn(l1, -LH)], steel);
        if (f === nF - 1) flat([dn(l0, -LH), dn(l1, -LH), dn(l2, -LH), dn(l3, -LH)], pal.slabR);
        const d0 = P(f, lx + lw * .25, ly + ld), d1 = P(f, lx + lw * .75, ly + ld); // doors on the front face
        flat([d0, d1, dn(d1, -26), dn(d0, -26)], mix(pal.edge, pal.ink, .25)); line([(d0[0] + d1[0]) / 2, (d0[1] + d1[1]) / 2], dn([(d0[0] + d1[0]) / 2, (d0[1] + d1[1]) / 2], -26), pal.paper, 1);
        if (tt > .5) flat([P(f, lx - .02, ly + ld), P(f, lx - .02, ly + ld + .22), P(f, lx + lw, ly + ld + .22), P(f, lx + lw, ly + ld)], corridor); // landing joins the corridor
        ctx.globalAlpha = 1;
    };
    [...Array(nF).keys()].sort((a, b) => v.fa[a] - v.fa[b]).forEach(f => drawFloor(f, v.fa[f])); // most selected floor last, on top

    ctx.setTransform(S, 0, 0, S, 0, 0); // siren stays fixed on screen (the banner text is a DOM overlay)
    if (v.close > .02) {
        const x = W - 96, y = 92, a = v.close; ctx.save(); ctx.globalAlpha = a; ctx.translate(0, -10 * (1 - a));
        ctx.fillStyle = ERR; ctx.beginPath(); ctx.arc(x, y, 24, Math.PI, 0); ctx.closePath(); ctx.fill();
        fill([[x - 32, y], [x + 32, y], [x + 32, y + 14], [x - 32, y + 14]], 5, pal.slabL);
        for (const r of [-2.5, -2.0, -1.57, -1.14, -.64]) line([x + Math.cos(r) * 34, y + Math.sin(r) * 34], [x + Math.cos(r) * 46, y + Math.sin(r) * 46], ERR, 3.5);
        ctx.restore();
    }
}

const SvgPlus = <svg viewBox="0 0 24 24" className={styles.ic}><path d="M19 13h-6v6h-2v-6H5v-2h6V5h2v6h6v2z" /></svg>;
const SvgCheck = <svg viewBox="0 0 24 24" className={styles.tick}><path d="M9 16.17 4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41z" /></svg>;
const SvgLock = <svg viewBox="0 0 24 24" className={styles.lock}><path d="M18 8h-1V6c0-2.76-2.24-5-5-5S7 3.24 7 6v2H6c-1.1 0-2 .9-2 2v10c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V10c0-1.1-.9-2-2-2zm-6 9c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2zm3.1-9H8.9V6c0-1.71 1.39-3.1 3.1-3.1 1.71 0 3.1 1.39 3.1 3.1v2z" /></svg>;
const SvgPrev = <svg viewBox="0 0 24 24" className={styles.ic}><path d="M15.41 7.41 14 6l-6 6 6 6 1.41-1.41L10.83 12z" /></svg>;
const SvgNext = <svg viewBox="0 0 24 24" className={styles.ic}><path d="M10 6 8.59 7.41 13.17 12l-4.58 4.59L10 18l6-6z" /></svg>;
const SvgInfo = <svg viewBox="0 0 24 24" className={styles.ic}><path d="M11 7h2v2h-2zm0 4h2v6h-2zm1-9C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm0 18c-4.41 0-8-3.59-8-8s3.59-8 8-8 8 3.59 8 8-3.59 8-8 8z" /></svg>;
const SvgTree = <svg viewBox="0 0 24 24" className={styles.ic}><path d="M22 11V3h-7v3H9V3H2v8h7V8h2v10h4v3h7v-8h-7v3h-2V8h2v3z" /></svg>;
const SvgFit = <svg viewBox="0 0 24 24" className={styles.ic}><path d="M5 5h5v2H7v3H5V5zm9 0h5v5h-2V7h-3V5zM5 14h2v3h3v2H5v-5zm12 0h2v5h-5v-2h3v-3z" /></svg>;
const SvgMinus = <svg viewBox="0 0 24 24" className={styles.ic}><path d="M19 13H5v-2h14v2z" /></svg>;

/** Share slider (walk-in left, ambulance right): drag on the track. Mouse events only, cohtml. */
const ShareBar = ({ value, color, walk, amb, onChange }: { value: number; color: string; walk: number; amb: number; onChange: (v: number) => void }) => {
    const ref = useRef<HTMLDivElement>(null), down = useRef(false);
    const set = (e: { clientX: number }) => { const r = ref.current!.getBoundingClientRect(); onChange(Math.max(0, Math.min(100, Math.round((e.clientX - r.left) / r.width * 20) * 5))); };
    useEffect(() => { const up = () => { down.current = false; }, mv = (e: MouseEvent) => { if (down.current) set(e); }; window.addEventListener("mouseup", up); window.addEventListener("mousemove", mv); return () => { window.removeEventListener("mouseup", up); window.removeEventListener("mousemove", mv); }; });
    return (
        <div ref={ref} className={styles.share} onMouseDown={e => { down.current = true; set(e); }}>
            <div className={styles.shareWalk} style={{ flexGrow: 100 - value }}><span className={styles.shareNum}>{value < 100 ? `${walk}` : ""}</span></div>
            <div className={styles.handle} />
            <div className={styles.shareAmb} style={{ flexGrow: value }}><span className={styles.shareNum}>{value > 0 ? `${amb}` : ""}</span></div>
        </div>
    );
};

/** Running cost per day of everything built in a hospital (the skill tree page sums this over the city). */
export const hospitalRunning = (h: Hosp) => { const st = stateOf(h), all = totalCells(st.grid); return WARDS.reduce((n, w) => n + bedsFor(cellsOf(st.grid, w.id), capOf(h), all) * RUN[w.id], 0); };

export const WardsPage = ({ hospitals, dark, onSkills }: { hospitals: Hosp[]; dark: boolean; onSkills: () => void }) => {
    LANG = useLang(); useEco();
    const [selId, setSelId] = useState<number | null>(wardsLink.id || null);
    useEffect(() => { if (wardsLink.id) { setSelId(wardsLink.id); wardsLink.id = 0; } });
    const [floor, setFloorRaw] = useState(0);
    const [tool, setTool] = useState("tra");
    const [info, setInfo] = useState<string | null>(null);
    const [, bump] = useState(0);
    const re = () => bump(n => n + 1);
    const hosp = hospitals.find(h => h.id === selId) ?? hospitals[0];
    const cap = hosp ? capOf(hosp) : 0, nF = hosp ? storeys(hosp) : 1;
    const st: HS | null = hosp ? stateOf(hosp) : null;
    const B = (n: number) => bedsFor(n, cap, st ? totalCells(st.grid) : 0);
    const fl = Math.min(floor, nF - 1);
    const load = hosp ? Math.round(hosp.used / Math.max(1, capOf(hosp)) * 100) : 0; // against the bed slider, like the game's auto-closure
    if (st) { if (load >= CLOSE_AT) st.auto = true; else if (load <= OPEN_AT) st.auto = false; } // hysteresis on the real bed load
    const closed = !!st && (st.manual || st.auto);
    const enc = st ? encode(st) : "";
    useEffect(() => { // save edits to the game shortly after the last change
        if (!hosp || !enc || SYNC.get(hosp.id) === enc) return;
        const tm = setTimeout(() => { SYNC.set(hosp.id, enc); sendPlan(hosp.id, hosp.ver, enc); }, 400);
        return () => clearTimeout(tm);
    }, [enc, hosp?.id]);

    const cv = useRef<HTMLCanvasElement>(null); const pvc = useRef<HTMLCanvasElement>(null);
    const eng = useRef({ fa: [0, 0, 0, 0], fb: [0, 0, 0, 0], close: 0, raf: 0, last: 0, dirty: true, births: new Map<string, number>(), hover: null as { x: number; y: number } | null,
        rect: null as { x0: number; y0: number; x1: number; y1: number } | null, ghost: null as { id: string; cells: [number, number][]; ok: boolean } | null, drag: null as { id: string; sx: number; sy: number; moved: boolean } | null,
        toast: "", toastT: 0, rf: 0, rfT: 0 as any, zv: { z: 1, tx: 0, ty: 0 }, pan: null as { sx: number; sy: number; tx: number; ty: number } | null });
    const E = eng.current;
    const [toastTxt, setToastTxt] = useState("");
    const toast = (m: string) => { setToastTxt(m); clearTimeout(E.toastT); E.toastT = window.setTimeout(() => setToastTxt(""), 2400); };
    const live = useRef({ st, hosp, nF, fl, cap, tool, dark, closed });
    live.current = { st, hosp, nF, fl, cap, tool, dark, closed };

    const paint = (now: number) => {
        const c = cv.current, o = pvc.current, L = live.current; if (!c || !o || !L.st) return; const ctx = c.getContext("2d"), octx = o.getContext("2d"); if (!ctx || !octx) return;
        const pv = E.ghost ? { cells: E.ghost.cells, color: BY[E.ghost.id].c, ok: E.ghost.ok }
            : E.rect ? { cells: rectCells(E.rect), color: BY[L.tool]?.c ?? ERR, ok: L.tool !== "erase" && !(gnd(L.tool) && L.fl !== 0) }
            : E.hover && L.st.mode === "deep" ? { cells: [[E.hover.x, E.hover.y]] as [number, number][], color: BY[L.tool]?.c ?? ERR, ok: L.tool !== "erase" && !(gnd(L.tool) && L.fl !== 0) } : null;
        const v = { nF: L.nF, floor: L.fl, grid: L.st.grid, fa: E.fa, close: E.close, births: E.births, pal: L.dark ? PAL.dark : PAL.light, preview: pv, now, z: E.zv.z, tx: E.zv.tx, ty: E.zv.ty, S: SS };
        if (E.dirty) { E.dirty = false; draw(ctx, v); }
        draw(octx, { ...v, pvOnly: true });
    };
    const frame = (now: number) => {
        E.raf = 0; const dt = Math.min(40, now - (E.last || now)); E.last = now; let busy = false;
        const k = 1 - Math.exp(-dt / 45), L = live.current;
        for (let i = 0; i < 4; i++) { const tg = i === L.fl ? 1 : 0, d = tg - E.fa[i]; if (Math.abs(d) > .02) { E.fa[i] += d * k; busy = true; } else E.fa[i] = tg; }
        const want = L.closed ? 1 : 0, d2 = want - E.close;
        if (Math.abs(d2) > .01) { E.close += d2 * (1 - Math.exp(-dt / (want ? 40 : 25))); busy = true; } else E.close = want; // leaving is faster than entering
        E.births.forEach((t0, key) => { if (now - t0 < 200) busy = true; else E.births.delete(key); });
        if (busy) E.dirty = true; paint(now); if (busy) E.raf = requestAnimationFrame(frame); else E.last = 0;
    };
    const kick = (scene = true) => { if (scene) E.dirty = true; if (!E.raf) E.raf = requestAnimationFrame(frame); };
    useEffect(() => { for (let i = 0; i < 4; i++) E.fa[i] = i === live.current.fl ? 1 : 0; E.close = live.current.closed ? 1 : 0; }, [hosp?.id]); // no fade-in when the page or hospital opens
    useEffect(() => { kick(); }, [enc, fl, nF, dark, closed, hosp?.id]); // only when the drawing changes: the game pushes state every 0.5 s
    useEffect(() => () => cancelAnimationFrame(E.raf), []);

    const allowed = (id: string) => wardUnlocked(id);
    const deny = (id: string) => toast(t(`${wName(BY[id])}: erst im Skill-Baum freischalten.`, `${wName(BY[id])}: unlock it in the skill tree first.`, `${wName(BY[id])} : à débloquer d'abord dans l'arbre de compétences.`, `${wName(BY[id])}: desbloquéala primero en el árbol de habilidades.`));
    useEffect(() => { if (tool !== "erase" && !allowed(tool)) setTool("ed"); }, [hosp?.id, wardUnlocked(tool)]); // a locked ward cannot stay the active tool
    const born = (f: number, x: number, y: number, on: boolean) => { const k = f + ":" + x + ":" + y; if (on) E.births.set(k, performance.now()); else E.births.delete(k); };
    const noMoney = (n: number) => toast(t(`Nicht genug Geld (${fmt(n)} nötig).`, `Not enough money (${fmt(n)} needed).`, `Pas assez d'argent (${fmt(n)} nécessaires).`, `No hay dinero suficiente (hacen falta ${fmt(n)}).`));
    const setCell = (f: number, x: number, y: number, id: string | null) => { // building costs money, removing refunds part of it
        const prev = st!.grid[f][y][x]; if (prev === id) return true;
        const rate = cap / Math.max(cellsMax(cap), totalCells(st!.grid)); // beds per cell
        if (id && !spend(Math.round(BUILD[id] * rate))) { noMoney(Math.round(BUILD[id] * rate)); return false; }
        if (prev) { const r = Math.round(BUILD[prev] * rate * REFUND); refund(r); E.rf += r; clearTimeout(E.rfT); E.rfT = setTimeout(() => { toast(t(`+${fmt(E.rf)} zurück`, `+${fmt(E.rf)} refunded`, `+${fmt(E.rf)} remboursés`, `+${fmt(E.rf)} reembolsados`)); E.rf = 0; }, 80); }
        st!.grid[f][y][x] = id; born(f, x, y, !!id); return true;
    };
    const rectCells = (r: { x0: number; y0: number; x1: number; y1: number }) => { const o: [number, number][] = []; for (let y = Math.min(r.y0, r.y1); y <= Math.max(r.y0, r.y1); y++) for (let x = Math.min(r.x0, r.x1); x <= Math.max(r.x0, r.x1); x++) o.push([x, y]); return o; };
    const setFloor = (f: number) => { setFloorRaw(f); live.current.fl = f; };

    const place = (id: string, f: number, x: number | null, y: number | null, easy: boolean) => {
        const w = BY[id];
        if (!allowed(id)) { deny(id); return; }
        if (gnd(id) && f !== 0) { if (x != null && !easy) { toast(t("Die Notaufnahme gehört ins Erdgeschoss.", "The emergency dept has to be on the ground floor.", "Les urgences doivent être au rez-de-chaussée.", "Urgencias debe estar en la planta baja.")); return; } f = 0; x = y = null; }
        const fit = (ff: number, xx: number, yy: number) => { if (xx < 0 || yy < 0 || xx + w.w > GW || yy + w.h > GH) return false; for (let j = yy; j < yy + w.h; j++) for (let i = xx; i < xx + w.w; i++) if (st!.grid[ff][j][i]) return false; return true; };
        let spot: [number, number, number] | null = x != null && y != null && fit(f, x, y) ? [f, x, y] : null;
        if (!spot && (easy || x == null)) for (let k = 0; k < (gnd(id) ? 1 : nF) && !spot; k++) { const ff = (f + k) % nF; for (let j = 0; j <= GH - w.h && !spot; j++) for (let i = 0; i <= GW - w.w && !spot; i++) if (fit(ff, i, j)) spot = [ff, i, j]; }
        if (!spot) { toast(x != null && !easy ? t("Der Platz ist belegt.", "That spot is taken.", "Cet emplacement est occupé.", "Ese sitio está ocupado.") : t(`Kein Platz für ${w.w * w.h} Felder.`, `No free space for ${w.w * w.h} squares.`, `Pas de place pour ${w.w * w.h} cases.`, `No hay sitio para ${w.w * w.h} casillas.`)); return; }
        if (money() < B(w.w * w.h) * BUILD[id]) { noMoney(B(w.w * w.h) * BUILD[id]); return; }
        for (let j = spot[2]; j < spot[2] + w.h; j++) for (let i = spot[1]; i < spot[1] + w.w; i++) setCell(spot[0], i, j, id);
        setFloor(spot[0]);
    };
    const addBed = (id: string) => {
        let best: [number, number, number] | null = null;
        for (let k = 0; k < nF && !best; k++) { const f = gnd(id) ? 0 : (fl + k) % nF; for (let y = 0; y < GH && !best; y++) for (let x = 0; x < GW && !best; x++) if (!st!.grid[f][y][x] && [[1, 0], [-1, 0], [0, 1], [0, -1]].some(([dx, dy]) => st!.grid[f][y + dy]?.[x + dx] === id)) best = [f, x, y]; }
        for (let k = 0; k < nF && !best; k++) { const f = gnd(id) ? 0 : (fl + k) % nF; for (let y = 0; y < GH && !best; y++) for (let x = 0; x < GW && !best; x++) if (!st!.grid[f][y][x]) best = [f, x, y]; }
        if (!best) { toast(t("Das Gebäude ist voll.", "The building is full.", "Le bâtiment est plein.", "El edificio está lleno.")); return; }
        if (!setCell(best[0], best[1], best[2], id)) return; setFloor(best[0]); re();
    };
    const dropBed = (id: string) => { for (let f = nF - 1; f >= 0; f--) for (let y = GH - 1; y >= 0; y--) for (let x = GW - 1; x >= 0; x--) if (st!.grid[f][y][x] === id) { setCell(f, x, y, null); re(); return; } };

    // Easy mode: a hospital type always fills every floor of the building; the beds of the slider are spread over it. Not enough money: nothing changes.
    const buildPlan = (pi: number) => {
        const p = presetPlan(hosp!, pi); if (!p) return;
        const { grid, cost } = p;
        if (cost > 0 && !spend(cost)) { noMoney(cost); return; }
        if (cost < 0) refund(-cost);
        st!.kind = p.kind; st!.preset = pi;
        for (let f = 0; f < 4; f++) for (let y = 0; y < GH; y++) for (let x = 0; x < GW; x++) if (st!.grid[f][y][x] !== grid[f][y][x]) born(f, x, y, !!grid[f][y][x]);
        st!.grid = grid;
        setFloor(0);
        re();
    };
    // "All hospitals" window: picks per hospital id, nothing is built before Apply. null = closed.
    const [bulk, setBulk] = useState<Record<number, number> | null>(null);
    const bulkPlans = bulk ? hospitals.flatMap(h => { const p = bulk[h.id] == null ? null : presetPlan(h, bulk[h.id]); return p ? [{ h, pi: bulk[h.id], ...p }] : []; }) : [];
    const bulkCost = bulkPlans.reduce((n, p) => n + p.cost, 0);
    const suggestAll = () => setBulk(suggestTypes(hospitals.map(h => ({ id: h.id, beds: capOf(h), x: h.x ?? 0, z: h.z ?? 0 })), i => i === 1 ? allowed("tra") : i === 2 ? allowed("res") : true));
    const applyAll = () => {
        if (bulkCost > 0 && !spend(bulkCost)) return;
        if (bulkCost < 0) refund(-bulkCost);
        for (const { h, pi, grid, kind } of bulkPlans.sort((a, b) => a.cost - b.cost)) { // refunds first: the game checks the money plan by plan
            const s = stateOf(h); s.grid = grid; s.kind = kind; s.preset = pi; s.mode = "easy";
            const e = encode(s); SYNC.set(h.id, e); sendPlan(h.id, h.ver, e);
        }
        setBulk(null); setFloor(0); toast(t("Krankenhäuser umgebaut.", "Hospitals rebuilt.", "Hôpitaux réaménagés.", "Hospitales reformados."));
    };
    const paintRect = (r: { x0: number; y0: number; x1: number; y1: number }) => {
        for (const [x, y] of rectCells(r)) {
            if (tool === "erase") { setCell(fl, x, y, null); continue; }
            if (gnd(tool) && fl !== 0) { toast(t("Die Notaufnahme gehört ins Erdgeschoss.", "The emergency dept has to be on the ground floor.", "Les urgences doivent être au rez-de-chaussée.", "Urgencias debe estar en la planta baja.")); return; }
            if (st!.grid[fl][y][x] !== tool && !setCell(fl, x, y, tool)) return;
        }
    };

    const cellAt = (cx: number, cy: number, f: number, clamp = false) => {
        const c = cv.current!, r = c.getBoundingClientRect(), px = ((cx - r.left) * W / r.width - E.zv.tx) / E.zv.z, py = ((cy - r.top) * H / r.height - E.zv.ty) / E.zv.z;
        const o = Pt(nF, f, 0, 0), dx = (px - o[0]) / TW, dy = (py - o[1]) / TH, x = Math.floor((dx + dy) / 2), y = Math.floor((dy - dx) / 2);
        if (clamp) return { x: Math.max(0, Math.min(GW - 1, x)), y: Math.max(0, Math.min(GH - 1, y)), inside: !(x < 0 || y < 0 || x >= GW || y >= GH) };
        return x < 0 || y < 0 || x >= GW || y >= GH ? null : { x, y, inside: true };
    };
    const clampView = (z: number, tx: number, ty: number) => { E.zv = { z, tx: Math.max(W - W * z, Math.min(0, tx)), ty: Math.max(H - H * z, Math.min(0, ty)) }; };
    const labRef = useRef<HTMLDivElement>(null); // labels sit in one layer that follows the pan, so panning needs no React render
    const moveLabels = () => { const l = labRef.current; if (l) { l.style.left = `${E.zv.tx * K}rem`; l.style.top = `${E.zv.ty * K}rem`; } };
    const zoomAt = (factor: number, mx: number, my: number) => { // mx, my in canvas units (0..W, 0..H)
        const o = E.zv, nz = Math.max(1, Math.min(ZMAX, o.z * factor)); clampView(nz, mx - (mx - o.tx) * nz / o.z, my - (my - o.ty) * nz / o.z); E.hover = null; kick(); re();
    };
    const boxRef = useRef<HTMLDivElement>(null);
    useEffect(() => { // wheel zoom around the cursor; native listener so the page behind does not scroll
        const el = boxRef.current; if (!el) return;
        const h = (e: WheelEvent) => { e.preventDefault(); e.stopPropagation(); const r = el.getBoundingClientRect(); zoomAt(e.deltaY < 0 ? 1.18 : 1 / 1.18, (e.clientX - r.left) * W / r.width, (e.clientY - r.top) * H / r.height); };
        el.addEventListener("wheel", h, { passive: false }); return () => el.removeEventListener("wheel", h);
    });
    const overCanvas = (cx: number, cy: number) => { const r = cv.current?.getBoundingClientRect(); return !!r && cx >= r.left && cx <= r.right && cy >= r.top && cy <= r.bottom; };

    // chip drag (mouse events on window while a chip is held)
    const api = useRef<{ move: (e: MouseEvent) => void; up: (e: MouseEvent) => void }>({ move: () => { }, up: () => { } });
    api.current.move = e => {
        const d = E.drag; if (!d || !st) return; if (Math.abs(e.clientX - d.sx) + Math.abs(e.clientY - d.sy) > 4) d.moved = true;
        if (!d.moved || !overCanvas(e.clientX, e.clientY)) { if (E.ghost) { E.ghost = null; kick(false); } return; }
        const c = cellAt(e.clientX, e.clientY, fl, true)!, w = BY[d.id], x = Math.min(c.x, GW - w.w), y = Math.min(c.y, GH - w.h), cells: [number, number][] = []; let ok = true;
        for (let j = y; j < y + w.h; j++) for (let i = x; i < x + w.w; i++) { cells.push([i, j]); if (st.grid[fl][j][i]) ok = false; }
        E.ghost = { id: d.id, cells, ok: (ok && (!gnd(d.id) || fl === 0)) || st.mode === "easy" }; kick(false);
    };
    api.current.up = e => {
        const d = E.drag; E.drag = null; E.ghost = null; if (!d || !st) return;
        if (d.moved && overCanvas(e.clientX, e.clientY)) { const c = cellAt(e.clientX, e.clientY, fl, true)!, w = BY[d.id]; place(d.id, fl, Math.min(c.x, GW - w.w), Math.min(c.y, GH - w.h), st.mode === "easy"); }
        else if (!d.moved) { // plain click: pick the tool, in easy mode place straight away
            if (!allowed(d.id)) deny(d.id);
            else { setTool(d.id); if (st.mode === "easy") place(d.id, fl, null, null, true); }
        }
        re();
    };
    useEffect(() => { const mv = (e: MouseEvent) => api.current.move(e), up = (e: MouseEvent) => api.current.up(e); window.addEventListener("mousemove", mv); window.addEventListener("mouseup", up); return () => { window.removeEventListener("mousemove", mv); window.removeEventListener("mouseup", up); }; }, []);

    // Material 3 tooltips: plain (inverse surface) for labels, rich (container + headline) for explanations. One overlay, shown after a short delay, instantly while another was just open.
    const [tip, setTip] = useState<{ x: number; y: number; h: number; lines: string[]; head?: string } | null>(null);
    const tipRef = useRef<HTMLDivElement>(null), wrapRef = useRef<HTMLDivElement>(null), tipT = useRef({ timer: 0 as any, warm: 0, shown: false }).current;
    const tp = (text: string | string[], head?: string) => ({
        onMouseEnter: (e: { currentTarget: HTMLElement }) => {
            const el = e.currentTarget, wr = wrapRef.current, bx = boxRef.current; if (!wr || !bx) return;
            const a = el.getBoundingClientRect(), b = wr.getBoundingClientRect(), rp = bx.getBoundingClientRect().width / CW || 1; // rem in screen pixels
            const show = () => { tipT.shown = true; setTip({ x: (a.left - b.left + a.width / 2) / rp, y: (a.top - b.top) / rp, h: a.height / rp, lines: Array.isArray(text) ? text : [text], head }); };
            clearTimeout(tipT.timer); if (Date.now() - tipT.warm < 700) show(); else tipT.timer = setTimeout(show, 450);
        },
        onMouseLeave: () => { clearTimeout(tipT.timer); if (tipT.shown) { tipT.shown = false; tipT.warm = Date.now(); setTip(null); } },
    });
    useLayoutEffect(() => {
        const el = tipRef.current, wr = wrapRef.current, bx = boxRef.current; if (!tip || !el || !wr || !bx) return;
        const rp = bx.getBoundingClientRect().width / CW || 1, w = el.getBoundingClientRect().width / rp, h = el.getBoundingClientRect().height / rp, ww = wr.getBoundingClientRect().width / rp;
        let top = tip.y - h - 8; if (top < 8) top = tip.y + tip.h + 8;
        el.style.left = `${Math.max(8, Math.min(ww - w - 8, tip.x - w / 2))}rem`; el.style.top = `${top}rem`; el.style.visibility = "visible";
    }, [tip]);
    useEffect(() => { if (!info && !bulk) return; const k = (e: KeyboardEvent) => { if (e.key === "Escape") { setInfo(null); setBulk(null); } }; window.addEventListener("keydown", k); return () => window.removeEventListener("keydown", k); }, [info, bulk]);
    if (!hosp || !st) return <div className={ems.empty}>{t("Keine Krankenhäuser in der Stadt.", "No hospitals in the city.", "Aucun hôpital dans la ville.", "No hay hospitales en la ciudad.")}</div>;

    const beds = B(totalCells(st.grid));
    const used = WARDS.filter(w => cellsOf(st.grid, w.id) > 0);
    // expected demand: peak occupancy of the hospital (current load + 20%) spread over the wards a hospital of this size can have
    // an A&E covers accident, medical and minor-injury emergencies together; without one, each half is needed once the other exists
    const nE = cellsOf(st.grid, "ed"), nA = cellsOf(st.grid, "acc"), nM = cellsOf(st.grid, "emu");
    // specialty (Wards.cs WardSystem.Admits): the emergency units decide who the hospital treats; shared beds follow their tiles
    const kidCells = cellsOf(st.grid, "kid"), kidsOnly = kidCells > 0 && nE === 0 && nM === 0; // children's hospital: everything in it is for children (WardSystem.ChildrenOnly)
    const kidWard = kidCells + cellsOf(st.grid, "ped") > 0, noKids = st.noKids && !kidsOnly;
    const nK = noKids ? 0 : kidCells, nSick = nM + cellsOf(st.grid, "res") + nE / 2, wt = [nA + cellsOf(st.grid, "tra") + nE / 2, kidsOnly ? 0 : nSick, kidsOnly ? nK + nSick : nK], wSum = wt[0] + wt[1] + wt[2];
    const admits = (g: number) => wSum <= 0 || wt[g] > 0;
    const groupOf = (id: string) => ["acc", "tra", "min", "bur"].includes(id) ? 0 : ["emu", "res", "car", "str", "iso", "mat"].includes(id) ? (kidsOnly ? 2 : 1) : id === "kid" ? 2 : id === "ped" ? (noKids ? 2 : -2) : -1;
    const fits = (id: string) => { const g = groupOf(id); return g === -1 || (g === -2 ? admits(0) || admits(1) || admits(2) : admits(g)); };
    const needed = (id: string) => allowed(id) && (!st.kind || st.kind.includes(id)) && fits(id) && (id === "ed" ? nE > 0 || (nA === 0 && nM === 0 && nK === 0) : id === "acc" || id === "emu" ? nE === 0 && nA + nM > 0 : id === "min" ? nE === 0 : id === "kid" ? nK > 0 : true);
    const shared = ["gen", "icu", "imc", "sur"].reduce((n, id) => n + B(cellsOf(st.grid, id)), 0);
    const GROUP_N: [string, string, string, string][] = [["Verletzte", "injured", "blessés", "heridos"], ["Erkrankte", "sick", "malades", "enfermos"], ["kranke Kinder", "sick children", "enfants malades", "niños enfermos"]];
    const treats = kidsOnly ? t("nur Kinder und Jugendliche", "children and teens only", "enfants et adolescents seulement", "solo niños y adolescentes") : wSum <= 0 && cellsOf(st.grid, "mat") > 0 ? t("nur Geburten und Schwangerschaftsnotfälle", "births and pregnancy emergencies only", "naissances et urgences de grossesse seulement", "solo partos y urgencias del embarazo") : wSum <= 0 ? t("alle", "everyone", "tous", "todos") : [0, 1, 2].filter(g => wt[g] > 0).map(g => t(...GROUP_N[g])).join(" · ") + (noKids || !kidWard ? t(" (keine Kinder)", " (no children)", " (pas d'enfants)", " (sin niños)") : "");
    const split = wSum <= 0 || shared === 0 ? "" : [0, 1, 2].filter(g => wt[g] > 0).map(g => `${Math.round(shared * wt[g] / wSum)} ${t(...GROUP_N[g])}`).join(" · ");
    const peak = Math.max(.55, Math.min(1, hosp.used / Math.max(1, cap) + .2)), demTot = WARDS.reduce((n, w) => needed(w.id) ? n + DEM[w.id][0] : n, 0);
    const need = (w: Ward) => needed(w.id) ? Math.max(1, Math.round(cap * peak * DEM[w.id][0] / demTot)) : 0;
    const bedsOf = (w: Ward) => B(cellsOf(st.grid, w.id));
    const needAll = WARDS.reduce((n, w) => n + need(w), 0), covered = WARDS.reduce((n, w) => n + Math.min(need(w), bedsOf(w)), 0), cover = needAll ? Math.round(covered / needAll * 100) : 100;
    const missing = WARDS.filter(w => needed(w.id) && bedsOf(w) === 0), unmet = missing.reduce((n, w) => n + need(w), 0);
    const labels = components(st.grid, fl).map(c => {
        const n = c.cells.length, p = Pt(nF, fl, c.cells.reduce((s, q) => s + q[0], 0) / n + .5, c.cells.reduce((s, q) => s + q[1], 0) / n + .5);
        return { key: c.id + c.cells[0].join(","), x: p[0] * E.zv.z * K, y: (p[1] * E.zv.z - 6) * K, text: `${wAb(BY[c.id])} ${B(n)}` };
    });
    const stateTxt = st.manual ? t("Geschlossen (manuell)", "Closed (manual)", "Fermé (manuel)", "Cerrado (manual)") : st.auto ? t("Geschlossen (überlastet)", "Closed (overcrowded)", "Fermé (saturé)", "Cerrado (saturado)") : t("Offen", "Open", "Ouvert", "Abierto");

    const hi = Math.max(0, hospitals.findIndex(h => h.id === hosp.id)), step = (d: number) => { setSelId(hospitals[(hi + d + hospitals.length) % hospitals.length].id); E.rect = null; re(); };
    const hintTxt = st.mode === "easy" ? t("Station anklicken oder aufs Gebäude ziehen.", "Click a ward or drag it onto the building.", "Cliquez sur un service ou glissez-le sur le bâtiment.", "Haz clic en una unidad o arrástrala al edificio.") : t("Station wählen, Raum über den Boden ziehen.", "Pick a ward, drag a room across the floor.", "Choisissez un service, tracez une salle sur l'étage.", "Elige una unidad y arrastra una sala por la planta.");
    const ward = (w: Ward) => {
        const ok = allowed(w.id), on = ok && tool === w.id && st.mode === "deep";
        return <div key={w.id} className={`${on ? styles.wrowOn : styles.wrow} ${ok ? "" : styles.locked}`}
            {...tp([ok ? t(`Bauen ${fmt(BUILD[w.id])} pro Bett (Raum ${fmt(BUILD[w.id] * B(w.w * w.h))}), Betrieb ${fmt(RUN[w.id])} pro Bett und Tag.`, `Build ${fmt(BUILD[w.id])} per bed (room ${fmt(BUILD[w.id] * B(w.w * w.h))}), runs ${fmt(RUN[w.id])} per bed a day.`, `Construction ${fmt(BUILD[w.id])} par lit (salle ${fmt(BUILD[w.id] * B(w.w * w.h))}), fonctionnement ${fmt(RUN[w.id])} par lit et jour.`, `Construir ${fmt(BUILD[w.id])} por cama (sala ${fmt(BUILD[w.id] * B(w.w * w.h))}), funcionamiento ${fmt(RUN[w.id])} por cama y día.`) : t("Erst im Skill-Baum freischalten.", "Unlock it in the skill tree first.", "Débloquez-le d'abord dans l'arbre de compétences.", "Desbloquéala primero en el árbol de habilidades.")], wName(w))}
            onMouseDown={e => { if (e.button === 0) E.drag = { id: w.id, sx: e.clientX, sy: e.clientY, moved: false }; }}>
            <span className={styles.sw} style={{ backgroundColor: w.c }}>{on && SvgCheck}</span>
            <span className={styles.pname}>{wName(w)}</span>
            {!ok && <span className={styles.need}>{t("Ausbau", "Skills", "Compétences", "Habilidades")}{SvgLock}</span>}
            <button className={styles.iBtn} {...tp(t("Was ist das?", "What is this?", "Qu'est-ce que c'est ?", "¿Qué es esto?"))} onMouseDown={e => e.stopPropagation()} onClick={() => setInfo(w.id)}>{SvgInfo}</button>
        </div>;
    };
    const wardEasy = (w: Ward) => {
        const ok = allowed(w.id), b = B(cellsOf(st.grid, w.id));
        return <div key={w.id} className={`${styles.wrow} ${ok ? "" : styles.locked}`}>
            <span className={styles.sw} style={{ backgroundColor: w.c }} />
            <span className={styles.pname} {...tp(ok ? t(`Bauen ${fmt(BUILD[w.id])} pro Bett, Betrieb ${fmt(RUN[w.id])} pro Bett und Tag.`, `Build ${fmt(BUILD[w.id])} per bed, runs ${fmt(RUN[w.id])} per bed a day.`, `Construction ${fmt(BUILD[w.id])} par lit, fonctionnement ${fmt(RUN[w.id])} par lit et jour.`, `Construir ${fmt(BUILD[w.id])} por cama, funcionamiento ${fmt(RUN[w.id])} por cama y día.`) : t("Erst im Skill-Baum freischalten.", "Unlock it in the skill tree first.", "Débloquez-le d'abord dans l'arbre de compétences.", "Desbloquéala primero en el árbol de habilidades."), wName(w))}>{wName(w)}</span>
            {ok ? <>
                <button className={styles.stepS} onClick={() => dropBed(w.id)}>{SvgMinus}</button>
                <b className={styles.cnt}>{b}</b>
                <button className={styles.stepS} onClick={() => addBed(w.id)}>{SvgPlus}</button>
            </> : <span className={styles.need}>{t("Ausbau", "Skills", "Compétences", "Habilidades")}{SvgLock}</span>}
            <button className={styles.iBtn} {...tp(t("Was ist das?", "What is this?", "Qu'est-ce que c'est ?", "¿Qué es esto?"))} onClick={() => setInfo(w.id)}>{SvgInfo}</button>
        </div>;
    };
    const iw = info ? BY[info] : null, ii = info ? INFO[info] : null;

    return (
        <div ref={wrapRef} className={styles.wrap}>
            <div className={styles.top}>
                <div className={styles.hospNav}>
                    <button className={styles.navBtn} {...tp(t("Vorheriges Krankenhaus", "Previous hospital", "Hôpital précédent", "Hospital anterior"))} disabled={hospitals.length < 2} onClick={() => step(-1)}>{SvgPrev}</button>
                    <div className={styles.hospName}><b>{hosp.name}</b><span className={styles.sub}>{`${cap} ${t("Betten", "beds", "lits", "camas")} · ${hi + 1} / ${hospitals.length}`}</span></div>
                    <button className={styles.navBtn} {...tp(t("Nächstes Krankenhaus", "Next hospital", "Hôpital suivant", "Hospital siguiente"))} disabled={hospitals.length < 2} onClick={() => step(1)}>{SvgNext}</button>
                </div>
                <div className={styles.topRight}>
                    <span className={styles.money} {...tp(t("Stadtkasse. Bauen kostet einmalig, jedes Bett kostet täglich Betrieb.", "City funds. Building costs once, every bed costs money each day.", "Caisse de la ville. La construction coûte une fois, chaque lit coûte chaque jour.", "Fondos de la ciudad. Construir cuesta una vez; cada cama cuesta cada día."), t("Kasse", "Funds", "Fonds", "Fondos"))}>{fmt(money())}</span>
                    <button className={styles.treeBtn} onClick={onSkills}>{SvgTree}{t("Skill-Baum", "Skill tree", "Arbre de compétences", "Árbol de habilidades")}</button>
                    <span className={closed ? styles.stateClosed : styles.stateOpen}>{stateTxt}</span>
                    <div className={ems.seg}>
                        <button className={`${ems.segBtn} ${st.mode === "easy" ? ems.segOn : ""}`} onClick={() => { st.mode = "easy"; E.rect = null; re(); }}>{t("Einfach", "Easy", "Facile", "Fácil")}</button>
                        <button className={`${ems.segBtn} ${st.mode === "deep" ? ems.segOn : ""}`} onClick={() => { st.mode = "deep"; re(); }}>{t("Detailliert", "In-depth", "Détaillé", "Detallado")}</button>
                    </div>
                </div>
            </div>

            <div className={styles.cols}>
                <Scrollable className={styles.left} vertical>
                    <div className={ems.card}>
                        <div className={styles.cardRow}><h2 className={styles.h2} {...tp(hintTxt, t("Stationen", "Wards", "Services", "Unidades"))}>{t("Stationen", "Wards", "Services", "Unidades")}</h2>
                            {st.mode === "deep" && <button className={tool === "erase" ? styles.eraseOn : styles.erase} onClick={() => { setTool("erase"); re(); }}>{t("Radierer", "Eraser", "Gomme", "Borrador")}</button>}</div>
                        {st.mode === "easy" && <div className={styles.presets}>{PRESETS.map((p, i) => <button key={i} className={st.preset === i ? styles.presetOn : styles.preset} {...tp(t(PRESET_INFO[i][0], PRESET_INFO[i][1], PRESET_INFO[i][2], PRESET_INFO[i][3]), t(p[0], p[1], p[2], p[3]))} onClick={() => buildPlan(i)}>{t(p[0], p[1], p[2], p[3])}</button>)}</div>}
                        {st.mode === "easy" && <button className={styles.allBtn} {...tp(t("Jedem Krankenhaus der Stadt einen Typ geben, von Hand oder automatisch.", "Give every hospital in the city a type, by hand or automatically.", "Donner un type à chaque hôpital de la ville, à la main ou automatiquement.", "Dar un tipo a cada hospital de la ciudad, a mano o automáticamente."))} onClick={() => setBulk({})}>{t("Alle Krankenhäuser zuweisen", "Assign all hospitals", "Configurer tous les hôpitaux", "Asignar todos los hospitales")}</button>}
                        {GROUPS.map((gn, gi) => <div key={gi} className={styles.groupBox}>
                            <div className={styles.group}>{`${t(gn[0], gn[1], gn[2], gn[3])} · ${WARDS.filter(w => w.g === gi && allowed(w.id)).length}/${WARDS.filter(w => w.g === gi).length}`}</div>
                            <div>{WARDS.filter(w => w.g === gi).map(st.mode === "easy" ? wardEasy : ward)}</div>
                        </div>)}
                    </div>
                </Scrollable>

                <div className={styles.center}>
                    <div className={styles.stage} style={{ width: `${CW + 16}rem` }}>
                        <div className={styles.floorRail}>
                            {Array.from({ length: nF }, (_, i) => nF - 1 - i).map(f => (
                                <button key={f} className={f === fl ? styles.floorOn : styles.floorBtn} onClick={() => { setFloor(f); E.rect = null; re(); }}>{f === 0 ? "G" : `${f}`}</button>
                            ))}
                        </div>
                        <div ref={boxRef} className={styles.canvasBox} style={{ width: `${CW}rem`, height: `${CH}rem` }}>
                            <canvas ref={cv} width={W * SS} height={H * SS} className={styles.canvas} style={{ width: `${CW}rem`, height: `${CH}rem` }}
                                onContextMenu={e => e.preventDefault()}
                                onMouseDown={e => {
                                    if (e.button === 2 || e.button === 1 || e.shiftKey || (st.mode === "easy" && E.zv.z > 1)) { E.pan = { sx: e.clientX, sy: e.clientY, tx: E.zv.tx, ty: E.zv.ty }; return; } // pan
                                    if (e.button !== 0) return; const c = cellAt(e.clientX, e.clientY, fl);
                                    if (c) { if (st.mode === "deep") { E.rect = { x0: c.x, y0: c.y, x1: c.x, y1: c.y }; kick(false); } return; }
                                    for (let f = nF - 1; f >= 0; f--) if (f !== fl && cellAt(e.clientX, e.clientY, f)) { setFloor(f); re(); return; }
                                }}
                                onMouseMove={e => {
                                    if (E.pan) { const r = cv.current!.getBoundingClientRect(); clampView(E.zv.z, E.pan.tx + (e.clientX - E.pan.sx) * W / r.width, E.pan.ty + (e.clientY - E.pan.sy) * H / r.height); E.hover = null; moveLabels(); kick(); return; }
                                    if (E.rect) { const c = cellAt(e.clientX, e.clientY, fl, true)!; E.rect.x1 = c.x; E.rect.y1 = c.y; kick(false); return; }
                                    const c = cellAt(e.clientX, e.clientY, fl), h = E.hover; if (c?.x !== h?.x || c?.y !== h?.y) { E.hover = c ? { x: c.x, y: c.y } : null; kick(false); }
                                }}
                                onMouseLeave={() => { E.pan = null; if (!E.rect) { E.hover = null; kick(false); } }}
                                onMouseUp={() => { E.pan = null; if (E.rect) { paintRect(E.rect); E.rect = null; re(); } }} />
                            <canvas ref={pvc} width={W * SS} height={H * SS} className={styles.canvasOver} style={{ width: `${CW}rem`, height: `${CH}rem` }} />
                            <div ref={labRef} className={styles.labels} style={{ left: `${E.zv.tx * K}rem`, top: `${E.zv.ty * K}rem` }}>
                            {Array.from({ length: nF }, (_, f) => { const d = Pt(nF, f, 0, GH); return <div key={f} className={f === fl ? styles.floorTagOn : styles.floorTag} style={{ left: `${(d[0] * E.zv.z - 124) * K}rem`, top: `${(d[1] * E.zv.z - 4) * K}rem` }}>{t(FLOOR_N[f][0], FLOOR_N[f][1], FLOOR_N[f][2], FLOOR_N[f][3])}</div>; })}
                            {labels.map(l => <div key={l.key} className={styles.room} style={{ left: `${l.x}rem`, top: `${l.y}rem` }}>{l.text}</div>)}
                            </div>
                            <div className={styles.zoomRail}>
                                <button className={styles.zoomBtn} {...tp(t("Vergrößern", "Zoom in", "Zoom avant", "Acercar"))} onClick={() => zoomAt(1.4, W / 2, H / 2)}>{SvgPlus}</button>
                                <button className={styles.zoomBtn} {...tp(t("Verkleinern", "Zoom out", "Zoom arrière", "Alejar"))} onClick={() => zoomAt(1 / 1.4, W / 2, H / 2)}>{SvgMinus}</button>
                                <button className={styles.zoomBtn} {...tp(t("Ganzes Gebäude", "Fit building", "Tout le bâtiment", "Ver edificio"))} onClick={() => { clampView(1, 0, 0); kick(); re(); }}>{SvgFit}</button>
                            </div>
                            {closed && <div className={styles.banner}>{t("FÜR RETTUNGSDIENST GESPERRT", "CLOSED FOR AMBULANCES", "FERMÉ AUX AMBULANCES", "CERRADO A AMBULANCIAS")}</div>}
                            {toastTxt && <div className={styles.toast}>{toastTxt}</div>}
                        </div>
                    </div>
                    <div className={`${ems.card} ${styles.footer}`} style={{ width: `${CW - 12}rem` }}>
                        <div className={styles.fText}>{`${beds} / ${cap} ${t("Betten", "beds", "lits", "camas")}`}</div>
                        <div className={styles.fBar}><div className={ems.bar}><div className={`${ems.barFill} ${ems.loadOk}`} style={{ width: `${Math.min(100, beds / Math.max(1, cap) * 100)}%` }} /></div></div>
                        {COVER.map(([id]) => { const has = cellsOf(st.grid, id) > 0;
                            return <span key={id} className={has ? styles.pillOk : styles.pillNo} {...tp(t("Die Stadt braucht mindestens eine davon.", "The city needs at least one of these.", "La ville a besoin d'au moins un de ces services.", "La ciudad necesita al menos una de estas."))}>{`${has ? "✓ " : "! "}${wName(BY[id])}`}</span>; })}
                    </div>
                </div>

                <Scrollable className={styles.right} vertical>
                    <div className={ems.card}>
                        <div className={styles.cardRow} {...tp(t(`Schliesst bei ${CLOSE_AT}% von selbst und öffnet bei ${OPEN_AT}% wieder. Selbstkommer werden weiter aufgenommen.`, `Closes by itself at ${CLOSE_AT}% and reopens at ${OPEN_AT}%. Walk-in patients are still accepted.`, `Ferme tout seul à ${CLOSE_AT} % et rouvre à ${OPEN_AT} %. Les patients venus seuls sont toujours acceptés.`, `Se cierra solo al ${CLOSE_AT}% y reabre al ${OPEN_AT}%. Los pacientes que llegan por su cuenta se siguen aceptando.`), t("Rettungsdienst-Annahme", "Ambulance intake", "Admission ambulances", "Admisión de ambulancias"))}>
                            <h2 className={styles.h2}>{t("Rettungsdienst-Annahme", "Ambulance intake", "Admission ambulances", "Admisión de ambulancias")}</h2><span className={styles.sub}>{`${t("Auslastung", "Load", "Charge", "Carga")} ${load}%`}</span></div>
                        <div className={styles.progress}><div className={`${styles.progressFill} ${load >= CLOSE_AT ? ems.loadFull : load >= OPEN_AT ? ems.loadHigh : ems.loadOk}`} style={{ width: `${Math.max(2, Math.min(100, load))}%` }} /></div>
                        <div className={styles.listItem} onClick={() => { st.manual = !st.manual; re(); }}><span>{t("Jetzt für Rettungsdienst sperren", "Close for ambulances now", "Fermer aux ambulances maintenant", "Cerrar a ambulancias ahora")}</span>
                            <button className={st.manual ? ems.switchOn : ems.switch}><span /></button></div>
                        {kidWard && !kidsOnly && <div className={styles.listItem} {...tp(t("Aus: Der Rettungsdienst bringt Kinder und Jugendliche in ein anderes Krankenhaus. Die Kinderstationen zählen dann als normale Betten.", "Off: ambulances take children and teens to another hospital. The children's wards then count as normal beds.", "Désactivé : les ambulances conduisent enfants et adolescents dans un autre hôpital. Les services pour enfants comptent alors comme lits normaux.", "Desactivado: las ambulancias llevan a niños y adolescentes a otro hospital. Las unidades infantiles cuentan entonces como camas normales."))} onClick={() => { st.noKids = !st.noKids; re(); }}><span>{t("Kinder aufnehmen", "Take children", "Accepter les enfants", "Aceptar niños")}</span>
                            <button className={st.noKids ? ems.switch : ems.switchOn}><span /></button></div>}
                        <div className={styles.listItem} onClick={() => { st.never = !st.never; re(); }}><span>{t("Trauma und ITS nie abweisen", "Never refuse trauma and ICU", "Ne jamais refuser traumatisme et réanimation", "No rechazar nunca trauma ni UCI")}</span>
                            <button className={st.never ? ems.switchOn : ems.switch}><span /></button></div>
                        <div className={styles.listItem} {...tp(t("Kritische Patienten (Delta und Echo) kommen bevorzugt hierher, wenn die passende Station frei ist, auch wenn die Fahrt ein paar Minuten länger dauert (bis zu 3 km weiter). Sie überleben hier häufiger, auch nach einem Herzstillstand.", "Critical patients (Delta and Echo) are brought here first if the matching ward has room, even if the drive is a few minutes longer (up to 3 km farther). They are more likely to survive here, also after a cardiac arrest.", "Les patients critiques (Delta et Echo) sont amenés ici en priorité si le service adapté a de la place, même si le trajet dure quelques minutes de plus (jusqu'à 3 km plus loin). Ils y survivent plus souvent, y compris après un arrêt cardiaque.", "Los pacientes críticos (Delta y Echo) se traen aquí primero si la unidad adecuada tiene sitio, aunque el trayecto dure unos minutos más (hasta 3 km más lejos). Aquí sobreviven más a menudo, también tras una parada cardíaca."))} onClick={() => { st.uni = !st.uni; re(); }}><span>{t("Universitätsklinik", "University hospital", "Hôpital universitaire", "Hospital universitario")}</span>
                            <button className={st.uni ? ems.switchOn : ems.switch}><span /></button></div>
                    </div>

                    <div className={ems.card}>
                        <div className={styles.cardRow} {...tp(t("Jede Station teilt ihre Betten in Selbstkommer (links) und Rettungsdienst (rechts). Ein voller Anteil darf sich bis zur Hälfte beim anderen bedienen. ≈ ist der erwartete Bettenbedarf.", "Each ward splits its beds into walk-in (left) and ambulance (right). A full share may borrow up to half of the other. ≈ is the expected bed demand.", "Chaque service répartit ses lits entre patients venus seuls (gauche) et ambulances (droite). Une part pleine peut emprunter jusqu'à la moitié de l'autre. ≈ est la demande de lits attendue.", "Cada unidad reparte sus camas entre pacientes que llegan solos (izquierda) y ambulancias (derecha). Una parte llena puede tomar hasta la mitad de la otra. ≈ es la demanda de camas esperada."), t("Stationsübersicht", "Ward sheet", "Fiche des services", "Resumen de unidades"))}>
                            <h2 className={styles.h2}>{t("Stationsübersicht", "Ward sheet", "Fiche des services", "Resumen de unidades")}</h2>
                            <span className={styles.sub}>{t(`Bedarf gedeckt ${cover}%`, `Demand covered ${cover}%`, `Demande couverte ${cover} %`, `Demanda cubierta ${cover}%`)}</span></div>
                        <div className={styles.runTxt}>{`${t("Betrieb", "Running", "Fonctionnement", "Coste")} ${fmt(WARDS.reduce((n, w) => n + bedsOf(w) * RUN[w.id], 0))}${t("/Tag", "/day", "/jour", "/día")}`}</div>
                        <div className={styles.runTxt}>{`${t("Behandelt", "Treats", "Traite", "Atiende")}: ${treats}`}</div>
                        {split && <div className={styles.runTxt} {...tp(t("Normalstation, Intensiv, IMC und OP werden nach den Kacheln der Notaufnahmen aufgeteilt. Eine ZNA zählt halb für Verletzte, halb für Erkrankte.", "General ward, ICU, step-down and surgery are split by the tiles of the emergency units. An A&E counts half injured, half sick.", "Médecine, réanimation, soins continus et bloc sont répartis selon les cases des urgences. Des urgences complètes comptent moitié blessés, moitié malades.", "Planta, UCI, intermedios y quirófano se reparten según las casillas de urgencias. Urgencias completas cuentan mitad heridos, mitad enfermos."), t("Geteilte Betten", "Shared beds", "Lits partagés", "Camas compartidas"))}>{`${t("Geteilte Betten", "Shared beds", "Lits partagés", "Camas compartidas")}: ${split}`}</div>}
                        <div className={styles.legend}><i className={styles.legWalk} /><span>{t("Selbstkommer", "Walk-in", "Sans ambulance", "Por su cuenta")}</span><i className={styles.legAmb} /><span>{t("Rettungsdienst", "Ambulance", "Ambulance", "Ambulancia")}</span><i className={styles.legDem} /><span>{t("Bedarf", "demand", "demande", "demanda")}</span></div>
                        {missing.length > 0 && used.length > 0 && <div className={styles.unmet}>{t(`Nicht gebaut: ${missing.slice(0, 3).map(wName).join(", ")}${missing.length > 3 ? ` +${missing.length - 3}` : ""}. Ca. ${unmet} Betten Bedarf gehen woanders hin.`, `Not built: ${missing.slice(0, 3).map(wName).join(", ")}${missing.length > 3 ? ` +${missing.length - 3}` : ""}. About ${unmet} beds of demand go elsewhere.`, `Non construit : ${missing.slice(0, 3).map(wName).join(", ")}${missing.length > 3 ? ` +${missing.length - 3}` : ""}. Environ ${unmet} lits de demande vont ailleurs.`, `Sin construir: ${missing.slice(0, 3).map(wName).join(", ")}${missing.length > 3 ? ` +${missing.length - 3}` : ""}. Unas ${unmet} camas de demanda van a otro sitio.`)}</div>}
                        {used.length === 0 && <div className={styles.hint}>{t("Noch keine Stationen.", "No wards yet.", "Aucun service pour l'instant.", "Aún no hay unidades.")}</div>}
                        {used.map(w => {
                            const b = B(cellsOf(st.grid, w.id)), a = Math.round(b * st.share[w.id] / 100);
                            return <div key={w.id} className={styles.srow}>
                                <span className={styles.dotS} style={{ backgroundColor: w.c }} />
                                <span className={styles.sn} {...tp(wName(w))}>{wName(w)}</span>
                                {st.mode === "deep" ? <div className={styles.sbar}><ShareBar value={st.share[w.id]} color={w.c} walk={b - a} amb={a} onChange={v => { st.share[w.id] = v; re(); }} /></div> : <span className={styles.sn} />}
                                <b className={styles.sb}>{b}</b>
                                {(() => {
                                    const n = need(w), lvl = n > b ? 0 : n >= b * .8 ? 1 : 2, am = Math.round(n * w.amb / 100), los = DEM[w.id][1], day = Math.max(1, Math.round(n * 24 / los));
                                    return <span className={[styles.dShort, styles.dTight, styles.dSpare][lvl]} {...tp([
                                        t(`Erwartet: ca. ${n} Betten belegt, ${day} Patienten pro Tag, Aufenthalt ca. ${los} Std.`, `Expected: about ${n} beds in use, ${day} patients a day, stay about ${los} h.`, `Attendu : environ ${n} lits occupés, ${day} patients par jour, séjour d'environ ${los} h.`, `Esperado: unas ${n} camas ocupadas, ${day} pacientes al día, estancia de unas ${los} h.`),
                                        t(`Rettungsdienst ca. ${am} (du hast ${a}), Selbstkommer ca. ${n - am} (du hast ${b - a}).`, `Ambulance about ${am} (you have ${a}), walk-in about ${n - am} (you have ${b - a}).`, `Ambulance environ ${am} (vous avez ${a}), venus seuls environ ${n - am} (vous avez ${b - a}).`, `Ambulancia unas ${am} (tienes ${a}), por su cuenta unas ${n - am} (tienes ${b - a}).`),
                                        lvl === 0 ? t(`Es fehlen ca. ${n - b} Betten.`, `About ${n - b} beds short.`, `Il manque environ ${n - b} lits.`, `Faltan unas ${n - b} camas.`) : lvl === 1 ? t("Knapp bemessen.", "Tight fit.", "Juste.", "Justo.") : t(`Reserve: ca. ${b - n} Betten.`, `Spare: about ${b - n} beds.`, `Réserve : environ ${b - n} lits.`, `Reserva: unas ${b - n} camas.`),
                                    ], wName(w))}>{`${lvl === 0 ? "▲ " : ""}${n}`}</span>;
                                })()}
                            </div>;
                        })}
                    </div>
                </Scrollable>
            </div>
            {bulk && <div className={styles.scrim} onClick={() => setBulk(null)}>
                <div className={styles.bulk} role="dialog" aria-modal="true" onClick={e => e.stopPropagation()}>
                    <div className={styles.bulkHead}>
                        <h3 className={styles.bulkTitle}>{t("Alle Krankenhäuser zuweisen", "Assign all hospitals", "Configurer tous les hôpitaux", "Asignar todos los hospitales")}</h3>
                        <button className={styles.bulkBtn} {...tp(t("Große Krankenhäuser und solche ohne Allgemeinkrankenhaus in 3 km Umkreis werden allgemein. Die übrigen werden spezialisiert, wenn der Stadt solche Betten fehlen.", "Large hospitals and those without a general hospital within 3 km become general. The others specialise where the city lacks such beds.", "Les grands hôpitaux et ceux sans hôpital général à moins de 3 km deviennent généraux. Les autres se spécialisent là où la ville manque de lits.", "Los hospitales grandes y los que no tienen uno general a menos de 3 km pasan a ser generales. Los demás se especializan donde a la ciudad le faltan camas."))} onClick={suggestAll}>{t("Automatisch auswählen", "Choose automatically", "Choisir automatiquement", "Elegir automáticamente")}</button>
                    </div>
                    <Scrollable className={styles.bulkList} vertical><div className={styles.bulkCards}>
                        {[...hospitals].sort((a, b) => capOf(b) - capOf(a) || a.id - b.id).map(h => { // fixed order: the game sorts by load
                            const pick = bulk[h.id], now = stateOf(h).preset, plan = bulkPlans.find(p => p.h.id === h.id);
                            return <div key={h.id} className={pick == null ? styles.bulkCard : styles.bulkCardOn}>
                                <b className={styles.bulkName}>{h.name}</b>
                                <span className={styles.sub}>{`${capOf(h)} ${t("Betten", "beds", "lits", "camas")} · ${plan ? (plan.cost < 0 ? `+${fmt(-plan.cost)}` : fmt(plan.cost)) : t("bleibt unverändert", "stays as it is", "reste inchangé", "sin cambios")}`}</span>
                                <div className={styles.presets}>{PRESETS.map((p, i) => <button key={i} className={(pick ?? now) === i ? styles.presetOn : styles.preset} {...tp(t(...PRESET_INFO[i]), t(p[0], p[1], p[2], p[3]))}
                                    onClick={() => { const n = { ...bulk }; if (pick === i) delete n[h.id]; else n[h.id] = i; setBulk(n); }}>{t(p[0], p[1], p[2], p[3])}</button>)}</div>
                            </div>;
                        })}
                    </div></Scrollable>
                    <div className={styles.bulkFoot}>
                        <div className={styles.bulkSum}>
                            <b className={bulkCost > money() ? styles.bulkShort : ""}>{`${bulkCost < 0 ? t("Rückzahlung", "Refund", "Remboursement", "Reembolso") : t("Kosten", "Cost", "Coût", "Coste")}: ${fmt(Math.abs(bulkCost))} · ${t("Kasse", "Funds", "Fonds", "Fondos")}: ${fmt(money())}`}</b>
                            <span className={styles.sub}>{`${t("Ersetzt die Stationen der ausgewählten Krankenhäuser", "Replaces the wards of the selected hospitals", "Remplace les services des hôpitaux choisis", "Sustituye las unidades de los hospitales elegidos")}: ${bulkPlans.length} / ${hospitals.length}`}</span>
                        </div>
                        <button className={styles.dBtn} onClick={() => setBulk(null)}>{t("Abbrechen", "Cancel", "Annuler", "Cancelar")}</button>
                        <button className={styles.bulkBtn} disabled={!bulkPlans.length || bulkCost > money()} onClick={applyAll}>{t("Anwenden", "Apply", "Appliquer", "Aplicar")}</button>
                    </div>
                </div>
            </div>}
            {tip && <div ref={tipRef} className={tip.head ? styles.tipRich : styles.tip} style={{ visibility: "hidden" }}>
                {tip.head && <div className={styles.tipHead}>{tip.head}</div>}
                {tip.lines.map((l, i) => <div key={i}>{l}</div>)}
            </div>}
            {iw && ii && <div className={styles.scrim} onClick={() => setInfo(null)}>
                <div className={styles.dialog} role="dialog" aria-modal="true" onClick={e => e.stopPropagation()}>
                    <div className={styles.dIcon} style={{ backgroundColor: iw.c }} />
                    <h3 className={styles.dTitle}>{wName(iw)}</h3>
                    <p className={styles.dText}>{t(ii[0], ii[1], INFO_X[info!][0], INFO_X[info!][1])}</p>
                    <div className={styles.dFacts}>
                        <div className={styles.dRow}><span>{t("Nimmt auf", "Takes", "Accueille", "Atiende")}</span><b>{t(ii[2], ii[3], INFO_X[info!][2], INFO_X[info!][3])}</b></div>
                        <div className={styles.dRow}><span>{t("Betten pro Raum", "Beds per room", "Lits par salle", "Camas por sala")}</span><b>{`${B(iw.w * iw.h)}`}</b></div>
                                                <div className={styles.dRow}><span>{t("Rettungsdienst-Anteil", "Ambulance share", "Part ambulances", "Parte de ambulancias")}</span><b>{`${iw.amb}%`}</b></div>
                        <div className={styles.dRow}><span>{t("Baukosten pro Bett", "Build cost per bed", "Coût de construction par lit", "Coste de construcción por cama")}</span><b>{fmt(BUILD[iw.id])}</b></div>
                        <div className={styles.dRow}><span>{t("Betrieb pro Bett und Tag", "Running cost per bed a day", "Coût de fonctionnement par lit et jour", "Coste de funcionamiento por cama y día")}</span><b>{fmt(RUN[iw.id])}</b></div>
                        {gnd(iw.id) && <div className={styles.dRow}><span>{t("Stockwerk", "Floor", "Étage", "Planta")}</span><b>{t("nur Erdgeschoss", "ground floor only", "rez-de-chaussée uniquement", "solo planta baja")}</b></div>}
                        <div className={styles.dRow}><span>{hosp.name}</span><span className={allowed(iw.id) ? styles.dOk : styles.dNo}>{allowed(iw.id) ? t("Verfügbar", "Available", "Disponible", "Disponible") : t("Nicht freigeschaltet", "Not unlocked", "Non débloqué", "No desbloqueado")}</span></div>
                    </div>
                    <div className={styles.dActions}><button className={styles.dBtn} onClick={() => setInfo(null)}>{t("Verstanden", "Got it", "Compris", "Entendido")}</button></div>
                </div>
            </div>}
        </div>
    );
};
