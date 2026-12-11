// @ts-nocheck
// Setup screen: in-game port of prototype/intro.html (+ its scene scripts). Vanilla DOM code mounted into one React div.
// Opened by DispatchUISystem (binding realisticEMS.intro) on the first game load and from the Dashboard.
// Each choice is written with realisticEMS.setSetting(name, value); closing sends closeIntro (sets Setting.IntroSeen).
// Gameface differences vs. the prototype: no CSS grid/gap/variables (inline styles instead), no SVG getPointAtLength
// (own path sampler), listeners on the root only, no store.
import { useEffect, useRef } from "react";
import { store } from "./store";
import { bindValue, trigger, useValue } from "cs2/api";
import { useLang } from "./i18n";
import "./intro.scss";

export const intro$ = bindValue<boolean>("realisticEMS", "intro", false);
const settings$ = bindValue<{ name: string; bool: boolean; value: number }[]>("realisticEMS", "settings", []);

export const EmsIntro = () => {
    const open = useValue(intro$);
    const settings = useValue(settings$);
    const lang = useLang();
    const ref = useRef<HTMLDivElement>(null);
    const ready = open && settings.length > 0; // start from the current settings, not the defaults
    useEffect(() => (ready && ref.current ? mount(ref.current, lang, settings) : undefined), [ready]);
    let dark = false; // follows the main panel's dark-mode toggle
    try { dark = store.getItem("realisticEMS.dark") === "1"; } catch { /* ignore */ }
    return open ? <div className={"ems-intro" + (dark ? " dark" : "")} ref={ref} /> : null;
};

// Polyline sampler for the route paths (absolute M L H V C only). Replaces SVGPathElement.getPointAtLength.
function sampler(d) {
    const tk = d.match(/[A-Za-z]|-?[\d.]+/g), P = [];
    let i = 0, x = 0, y = 0, cmd = "";
    const n = () => +tk[i++];
    while (i < tk.length) {
        if (/[A-Za-z]/.test(tk[i])) cmd = tk[i++];
        if (cmd === "M" || cmd === "L") { x = n(); y = n(); P.push([x, y]); }
        else if (cmd === "H") { x = n(); P.push([x, y]); }
        else if (cmd === "V") { y = n(); P.push([x, y]); }
        else if (cmd === "C") {
            const x1 = n(), y1 = n(), x2 = n(), y2 = n(), x3 = n(), y3 = n();
            for (let k = 1; k <= 64; k++) { const u = k / 64, v = 1 - u;
                P.push([v*v*v*x + 3*v*v*u*x1 + 3*v*u*u*x2 + u*u*u*x3, v*v*v*y + 3*v*v*u*y1 + 3*v*u*u*y2 + u*u*u*y3]); }
            x = x3; y = y3;
        } else i++;
    }
    const C = [0];
    for (let k = 1; k < P.length; k++) C.push(C[k - 1] + Math.hypot(P[k][0] - P[k - 1][0], P[k][1] - P[k - 1][1]));
    const L = C[C.length - 1];
    return { L, at(s) {
        if (P.length < 2) return { x: P[0][0], y: P[0][1] };
        let lo = 0, hi = C.length - 1;
        while (hi - lo > 1) { const m = (lo + hi) >> 1; if (C[m] <= s) lo = m; else hi = m; }
        const f = Math.max(0, Math.min(1, (s - C[lo]) / (C[hi] - C[lo] || 1)));
        return { x: P[lo][0] + (P[hi][0] - P[lo][0]) * f, y: P[lo][1] + (P[hi][1] - P[lo][1]) * f };
    } };
}

function mount(root, lang0, cur) {
const now = () => (window.performance ? performance.now() : Date.now());
let lang = lang0, chosen = false, ready = false, step = 0, raf = 0, dark = root.classList.contains("dark");
const ENUMS = { CallMix: ["Realistic", "Balanced", "Dramatic"], CallVolume: ["Few", "Balanced", "Many"] };
const S = { OnlyDepotsDispatch: true, FireStationAmbulances: false, OutsideEms: false, OutsideHospitals: false, AvailableOnlyAtDepot: true, CallVolume: "Balanced", CallMix: "Realistic", EnableNef: true, OnSceneMinutes: 60, ParkOnSidewalk: true,
    EmergencyCorridor: true, OncomingOvertake: true, EmergencyLaneChange: true, ClearRedLight: true, SirenOnlyWhenNeeded: false, BedCapacityPercent: 10, RejectFullHospitals: true };
cur.forEach(it => { if (it.name in S) S[it.name] = ENUMS[it.name] ? ENUMS[it.name][it.value] ?? S[it.name] : it.bool ? !!it.value : it.value; });

const T = {
 en:{theme:["Light","Dark"],back:"Back",next:"Next",done:"Finish",close:"Close",skip:"Skip",
  mix:{Realistic:"Realistic",Balanced:"Balanced",Dramatic:"Dramatic"},
  tags:["Vanilla","Realistic Emergency Services"],bld:["Hospital","Depot"],nefTags:["Ambulance only","With emergency doctor"],
  steps:[
   {t:"Realistic Emergency Services",s:""},
   {t:"Appearance",s:"Light or dark? You can change it later."},
   {t:"Welcome to Realistic Emergency Services",s:""},
   {t:"Dispatch",s:"Who sends the ambulance, and how severe are the calls?"},
   {t:"Outside help",s:"May ambulances from neighbouring cities respond to calls in your city?"},
   {t:"Call volume",s:"How many emergency calls do you want?"},
   {t:"Call severity",s:"How serious are the emergencies you get? Pick a mix."},
   {t:"Emergency doctor",s:"Should hospitals also send an emergency doctor car? (experimental)"},
   {t:"On-scene time",s:"How long do crews care for the patient?"},
   {t:"Parking",s:"Where does the ambulance park while caring?"},
   {t:"Emergency corridor",s:"Do cars form a corridor for emergency vehicles?"},
   {t:"Oncoming lane",s:"May emergency vehicles overtake the queue on the oncoming lane?"},
   {t:"Lane change",s:"May emergency vehicles switch to a free lane?"},
   {t:"Red lights",s:"May cars ahead run the red light to clear the way?"},
   {t:"Siren",s:"When should emergency vehicles use their siren?"},
   {t:"Hospital beds",s:"How many beds do hospitals have compared to vanilla?"},
   {t:"Full hospitals",s:"Should ambulances skip hospitals that are full?"},
   {t:"Outside hospitals",s:"May ambulances and helicopters take patients to hospitals in neighbouring cities?"},
   {t:"Saved",s:""}]},
 de:{theme:["Hell","Dunkel"],back:"Zurück",next:"Weiter",done:"Fertig",close:"Schließen",skip:"Überspringen",
  mix:{Realistic:"Realistisch",Balanced:"Ausgewogen",Dramatic:"Dramatisch"},
  tags:["Standard","Realistic Emergency Services"],bld:["Krankenhaus","Rettungswache"],nefTags:["Nur Rettungswagen","Mit Notarzt"],
  steps:[
   {t:"Realistic Emergency Services",s:""},
   {t:"Darstellung",s:"Hell oder dunkel? Du kannst es später ändern."},
   {t:"Willkommen bei Realistic Emergency Services",s:""},
   {t:"Disposition",s:"Wer schickt den Rettungswagen, und wie schwer sind die Einsätze?"},
   {t:"Hilfe von außen",s:"Dürfen Rettungswagen aus Nachbarstädten Einsätze in deiner Stadt übernehmen?"},
   {t:"Einsatzhäufigkeit",s:"Wie viele Notrufe möchtest du?"},
   {t:"Einsatzschwere",s:"Wie schwer sind die Notfälle? Wähle einen Mix."},
   {t:"Notarzt",s:"Sollen Krankenhäuser zusätzlich einen Notarzt schicken? (experimentell)"},
   {t:"Versorgungszeit",s:"Wie lange versorgt die Besatzung den Patienten?"},
   {t:"Parken",s:"Wo parkt der Rettungswagen während der Versorgung?"},
   {t:"Rettungsgasse",s:"Bilden Autos eine Rettungsgasse für Einsatzfahrzeuge?"},
   {t:"Gegenfahrbahn",s:"Dürfen Einsatzfahrzeuge die Schlange auf der Gegenfahrbahn überholen?"},
   {t:"Spurwechsel",s:"Dürfen Einsatzfahrzeuge auf eine freie Spur wechseln?"},
   {t:"Rote Ampeln",s:"Dürfen Autos davor bei Rot fahren, um Platz zu machen?"},
   {t:"Sirene",s:"Wann sollen Einsatzfahrzeuge die Sirene nutzen?"},
   {t:"Krankenhausbetten",s:"Wie viele Betten haben Krankenhäuser im Vergleich zum Standard?"},
   {t:"Volle Krankenhäuser",s:"Soll der Rettungswagen volle Krankenhäuser überspringen?"},
   {t:"Krankenhäuser außerhalb",s:"Dürfen Rettungswagen und Hubschrauber Patienten in Krankenhäuser der Nachbarstädte bringen?"},
   {t:"Gespeichert",s:""}]},
 fr:{theme:["Clair","Sombre"],back:"Retour",next:"Suivant",done:"Terminer",close:"Fermer",skip:"Passer",
  mix:{Realistic:"Réaliste",Balanced:"Équilibré",Dramatic:"Dramatique"},
  tags:["Vanilla","Realistic Emergency Services"],bld:["Hôpital","Base"],nefTags:["Ambulance seule","Avec médecin urgentiste"],
  steps:[
   {t:"Realistic Emergency Services",s:""},
   {t:"Apparence",s:"Clair ou sombre ? Modifiable plus tard."},
   {t:"Bienvenue dans Realistic Emergency Services",s:""},
   {t:"Régulation",s:"Qui envoie l'ambulance, et quelle est la gravité des interventions ?"},
   {t:"Aide extérieure",s:"Les ambulances des villes voisines peuvent-elles intervenir dans votre ville ?"},
   {t:"Volume d'appels",s:"Combien d'appels d'urgence voulez-vous ?"},
   {t:"Gravité des appels",s:"Quelle est la gravité de vos urgences ? Choisissez un mélange."},
   {t:"Médecin urgentiste",s:"Les hôpitaux doivent-ils aussi envoyer un véhicule médecin ? (expérimental)"},
   {t:"Temps sur place",s:"Combien de temps l'équipage soigne-t-il le patient ?"},
   {t:"Stationnement",s:"Où l'ambulance se gare-t-elle pendant les soins ?"},
   {t:"Couloir de secours",s:"Les voitures forment-elles un couloir pour les véhicules d'urgence ?"},
   {t:"Voie opposée",s:"Les véhicules d'urgence peuvent-ils doubler la file par la voie opposée ?"},
   {t:"Changement de voie",s:"Les véhicules d'urgence peuvent-ils passer sur une voie libre ?"},
   {t:"Feux rouges",s:"Les voitures devant peuvent-elles griller le feu rouge pour libérer le passage ?"},
   {t:"Sirène",s:"Quand les véhicules d'urgence doivent-ils utiliser la sirène ?"},
   {t:"Lits d'hôpital",s:"Combien de lits les hôpitaux ont-ils par rapport au jeu de base ?"},
   {t:"Hôpitaux pleins",s:"Les ambulances doivent-elles éviter les hôpitaux pleins ?"},
   {t:"Hôpitaux extérieurs",s:"Les ambulances et hélicoptères peuvent-ils amener des patients dans les hôpitaux des villes voisines ?"},
   {t:"Enregistré",s:""}]},
 es:{theme:["Claro","Oscuro"],back:"Atrás",next:"Siguiente",done:"Terminar",close:"Cerrar",skip:"Saltar",
  mix:{Realistic:"Realista",Balanced:"Equilibrado",Dramatic:"Dramático"},
  tags:["Vanilla","Realistic Emergency Services"],bld:["Hospital","Base"],nefTags:["Solo ambulancia","Con médico de urgencias"],
  steps:[
   {t:"Realistic Emergency Services",s:""},
   {t:"Apariencia",s:"¿Claro u oscuro? Puedes cambiarlo después."},
   {t:"Bienvenido a Realistic Emergency Services",s:""},
   {t:"Despacho",s:"¿Quién envía la ambulancia y cómo de graves son los avisos?"},
   {t:"Ayuda externa",s:"¿Pueden las ambulancias de ciudades vecinas atender avisos en tu ciudad?"},
   {t:"Volumen de avisos",s:"¿Cuántas llamadas de emergencia quieres?"},
   {t:"Gravedad de los avisos",s:"¿Cómo de graves son tus emergencias? Elige una mezcla."},
   {t:"Médico de urgencias",s:"¿Deben los hospitales enviar también un vehículo médico? (experimental)"},
   {t:"Tiempo en el lugar",s:"¿Cuánto tiempo atiende la dotación al paciente?"},
   {t:"Aparcamiento",s:"¿Dónde aparca la ambulancia durante la atención?"},
   {t:"Corredor de emergencia",s:"¿Forman los coches un corredor para los vehículos de emergencia?"},
   {t:"Carril contrario",s:"¿Pueden los vehículos de emergencia adelantar la cola por el carril contrario?"},
   {t:"Cambio de carril",s:"¿Pueden los vehículos de emergencia pasar a un carril libre?"},
   {t:"Semáforos en rojo",s:"¿Pueden los coches de delante saltarse el rojo para abrir paso?"},
   {t:"Sirena",s:"¿Cuándo deben usar la sirena los vehículos de emergencia?"},
   {t:"Camas de hospital",s:"¿Cuántas camas tienen los hospitales en comparación con el juego base?"},
   {t:"Hospitales llenos",s:"¿Deben las ambulancias saltarse los hospitales llenos?"},
   {t:"Hospitales externos",s:"¿Pueden las ambulancias y helicópteros llevar pacientes a hospitales de ciudades vecinas?"},
   {t:"Guardado",s:""}]},
 ru:{theme:["Светлая","Тёмная"],back:"Назад",next:"Далее",done:"Готово",close:"Закрыть",skip:"Пропустить",
  mix:{Realistic:"Реалистично",Balanced:"Сбалансированно",Dramatic:"Драматично"},
  tags:["Оригинал","Realistic Emergency Services"],bld:["Больница","Станция"],nefTags:["Только скорая","С врачом скорой помощи"],
  steps:[
   {t:"Realistic Emergency Services",s:""},
   {t:"Внешний вид",s:"Светлая или тёмная? Можно изменить позже."},
   {t:"Добро пожаловать в Realistic Emergency Services",s:""},
   {t:"Диспетчеризация",s:"Кто отправляет скорую и насколько тяжелы вызовы?"},
   {t:"Помощь извне",s:"Могут ли скорые из соседних городов выезжать на вызовы в вашем городе?"},
   {t:"Количество вызовов",s:"Сколько экстренных вызовов вы хотите?"},
   {t:"Тяжесть вызовов",s:"Насколько серьёзны происшествия? Выберите набор."},
   {t:"Врач скорой помощи",s:"Должны ли больницы отправлять ещё и машину с врачом? (экспериментально)"},
   {t:"Время на месте",s:"Как долго бригада помогает пациенту?"},
   {t:"Парковка",s:"Где паркуется скорая во время помощи?"},
   {t:"Коридор для спецтранспорта",s:"Освобождают ли машины коридор для спецтранспорта?"},
   {t:"Встречная полоса",s:"Может ли спецтранспорт объезжать затор по встречной полосе?"},
   {t:"Смена полосы",s:"Может ли спецтранспорт перестроиться на свободную полосу?"},
   {t:"Красный свет",s:"Могут ли машины впереди проехать на красный, чтобы освободить путь?"},
   {t:"Сирена",s:"Когда спецтранспорт должен включать сирену?"},
   {t:"Койки в больницах",s:"Сколько коек в больницах по сравнению с оригиналом?"},
   {t:"Полные больницы",s:"Должна ли скорая пропускать полные больницы?"},
   {t:"Больницы за пределами города",s:"Могут ли скорые и вертолёты везти пациентов в больницы соседних городов?"},
   {t:"Сохранено",s:""}]}
};

root.innerHTML = `<div class="card"><div class="top"><div class="head"><h2 id="h"></h2><p class="sub" id="sub"></p></div><div class="corner"><button id="skip"></button></div></div>`
    + `<div class="stage" id="stage"></div><div class="lower"><div class="body" id="body"></div><div class="nav"><button id="back"></button><button id="next" class="go"></button><span></span></div><div class="dots" id="dots"></div></div></div>`;

const N = 18;
const LANGS = [["en","English"],["de","Deutsch"],["fr","Français"],["es","Español"],["ru","Русский"]]; // index + 1 = ModLanguage (I18n.cs)
const $ = s => root.querySelector(s);
const sq=(w,h,k)=>{const x=w/2,y=h/2;return `M${-x+k} ${-y}H${x-k}C${x} ${-y} ${x} ${-y} ${x} ${-y+k}V${y-k}C${x} ${y} ${x} ${y} ${x-k} ${y}H${-x+k}C${-x} ${y} ${-x} ${y} ${-x} ${y-k}V${-y+k}C${-x} ${-y} ${-x} ${-y} ${-x+k} ${-y}Z`};
const CARS=[[100,100],[100,204],[100,308],[200,100],[200,204],[200,308]];
const AP=["M200 540C200 480 150 470 150 375","M200 540C200 450 150 440 150 330L150 -80"];
const clamp=p=>Math.max(0,Math.min(1,p));
const EIO=p=>{p=clamp(p);return p*p*(3-2*p)}, EO=p=>1-(1-clamp(p))**3, FADE=t=>t<.5?t/.5:t>9.3?(10-t)/.7:1;
// The game UI draws no stroke-dasharray: straight dashed lines become separate segments.
const dash=s=>s.replace(/ d="([^"]+)"([^>]*?) stroke-dasharray="(\d+) (\d+)"/g,(_,d,rest,on,off)=>` d="${d.replace(/M(\d+) (\d+)([HV])(\d+)/g,(_,x,y,c,end)=>{
  let o="";for(let p=+(c==="H"?x:y);p<+end;p+=+on+ +off)o+=(c==="H"?`M${p} ${y}H`:`M${x} ${p}V`)+Math.min(+end,p+ +on);return o})}"${rest}`);
const SV=(body,vb="0 0 300 500")=>`<svg viewBox="${vb}" preserveAspectRatio="xMidYMid slice">${dash(body)}</svg>`;
const PANELS=(n,tags,svg)=>Array.from({length:n},(_,m)=>`<div class="panel"><span class="tag">${tags[m]}</span>${svg(m)}</div>`).join("");
const place=(el,x,y,a=-90)=>el.setAttribute("transform",`translate(${x} ${y}) rotate(${a})`);
let scenes=[],start=0,prev=-1,pk="r",stageKey="";
const DEFS=`<defs><linearGradient id="cone"><stop offset="0" stop-color="#ffe14d" stop-opacity=".5"/><stop offset=".5" stop-color="#ffe14d" stop-opacity=".18"/><stop offset="1" stop-color="#ffe14d" stop-opacity="0"/></linearGradient><filter id="glow" x="-500%" y="-500%" width="1100%" height="1100%"><feGaussianBlur stdDeviation="9"/></filter><filter id="soft" x="-30%" y="-60%" width="160%" height="220%"><feGaussianBlur stdDeviation="7"/></filter></defs>`, AMB=`<path class="amb" fill="#e87333"/><path class="cross" fill="#fff"/><path class="ws" fill="#ffe3cf"/><path class="g1" filter="url(#glow)"/><path class="g2" filter="url(#glow)"/><path class="b1"/><path class="b2"/>`;
const scene=m=>SV(`<rect width="300" height="500" fill="#262626"/><rect width="45" height="500" fill="#808080"/><rect x="255" width="45" height="500" fill="#808080"/><path d="M150 0V500" stroke="#e8e8e8" stroke-width="3" stroke-dasharray="16 14"/><path class="geo" d="${AP[m]}" fill="none"/>${DEFS}<g class="fade">${CARS.map(()=>`<path class="cone" d="M43 -16L130 -46V46L43 16Z" fill="url(#cone)" filter="url(#soft)"/>`).join("")}${CARS.map(()=>`<path class="car" d="${sq(90,60,20)}" fill="#fff"/>`).join("")}${AMB}</g>`);
const stage=()=>[0,1].map(m=>`<div class="panel"><span class="tag">${T[lang].tags[m]}</span>${scene(m)}</div>`).join("");
// Bendable ambulance: body rebuilt every frame as a ribbon along the .geo route, extended straight past both ends.
function rig(svg){
  const geo=sampler(svg.querySelector(".geo").getAttribute("d")), L=geo.L, q=n=>svg.querySelector(n);
  const a=geo.at(0),a1=geo.at(1),z=geo.at(L),z1=geo.at(L-1);
  const pt=d=>d<0?[a.x+(a1.x-a.x)*d,a.y+(a1.y-a.y)*d]:d>L?[z.x+(z.x-z1.x)*(d-L),z.y+(z.y-z1.y)*(d-L)]:(p=>[p.x,p.y])(geo.at(d));
  const frame=(d,o)=>{const [x,y]=pt(d),[x1,y1]=pt(d+4),[x0,y0]=pt(d-4)/* ±4: smooth normal over the polyline */,m=Math.hypot(x1-x0,y1-y0)||1;return [x-(y1-y0)/m*o,y+(x1-x0)/m*o]};
  const ribbon=(s,a,b,hw,k,c=0)=>{const n=30,len=b-a,kk=Math.min(k,hw,len/2),A=[],B=[];
    for(let i=0;i<=n;i++){const u=i/n,e=Math.min(u,1-u)*len,w=e<kk?hw-kk+kk*Math.cbrt(1-(1-e/kk)**3):hw;
      A.push(frame(s-a-u*len,c+w));B.push(frame(s-a-u*len,c-w));}
    return "M"+A.concat(B.reverse()).map(p=>p[0].toFixed(1)+" "+p[1].toFixed(1)).join("L")+"Z"};
  return {L,ribbon,draw(s,t){
    q(".amb").setAttribute("d",ribbon(s,0,100,22,14));
    q(".cross").setAttribute("d",ribbon(s,49,77,4,1)+ribbon(s,59,67,14,1));
    q(".ws").setAttribute("d",ribbon(s,7,19,16,4));
    const ph=Math.floor(t/.3)%2;
    [["1",9.5,ph],["2",-9.5,1-ph]].forEach(([n,o,on])=>{const d=ribbon(s,22,29,9,3,o);
      q(".b"+n).setAttribute("d",d);q(".b"+n).setAttribute("fill",on?"#4db2ff":"#123e7a");
      const g=q(".g"+n);g.setAttribute("d",d);g.setAttribute("stroke","#4db2ff");g.setAttribute("stroke-width",10);g.setAttribute("fill","#4db2ff");g.setAttribute("opacity",on?.75:.08)});
  }};
}
// Road scene (welcome + corridor), t = seconds in a 10 s loop. Cars only slide sideways.
function init(svg,mod){
  const r=rig(svg), L=r.L, q=n=>svg.querySelector(n);
  const cones=svg.querySelectorAll(".cone"),cars=Array.from(svg.querySelectorAll(".car")).map((el,i)=>({el,co:cones[i],x:CARS[i][0],y:CARS[i][1],dx:CARS[i][0]<150?-22:22,t0:.9+(2-i%3)*.3}));
  return t=>{
    q(".fade").setAttribute("opacity",FADE(t));
    cars.forEach(c=>{const tr=`translate(${c.x+(mod?c.dx*EIO((t-c.t0)/1.2):0)} ${c.y}) rotate(${c.x<150?90:-90})`;c.el.setAttribute("transform",tr);c.co.setAttribute("transform",tr)});
    r.draw(mod?clamp((t-.5)/5.8)*(L+80):(1-(1-clamp((t-.5)/3))**3)*L,t);
  };
}

// ---- Dispatch: hospital sends the ambulance (vanilla) vs. the depot (mod).
const DROUTE="M100 112V590";
const building=m=>`<path d="${sq(200,130,30)}" transform="translate(150 75)" fill="${m?"#8aa0bf":"#e6edf5"}"/>`
    +`<path d="${sq(64,34,10)}" transform="translate(100 123)" fill="#14202e"/>`
    +(m?`<path d="M62 30H238" stroke="#e87333" stroke-width="6" stroke-linecap="round"/>`:`<path d="M150 28v26M137 41h26" stroke="#4db2ff" stroke-width="7" stroke-linecap="round"/>`)
    +`<text x="150" y="86" text-anchor="middle" font-size="20" font-weight="700" fill="#1b2a44">${T[lang].bld[m]}</text>`;
const dscene=(veh,bld)=>SV(`<rect width="300" height="500" fill="#2a3a30"/><rect y="140" width="300" height="360" fill="#808080"/><rect x="45" y="140" width="210" height="360" fill="#262626"/><path d="M150 140V500" stroke="#e8e8e8" stroke-width="3" stroke-dasharray="16 14"/><path class="geo" d="${DROUTE}" fill="none"/>${DEFS}<g class="fade">${veh}${bld}</g>`);
const dstage=()=>[0,1].map(m=>`<div class="panel">${dscene(AMB,building(m))}</div>`).join("");

function initDispatch(svg){
  const r=rig(svg), q=n=>svg.querySelector(n);
  return t=>{q(".fade").setAttribute("opacity",FADE(t));r.draw(EIO((t-.8)/5)*(r.L+110),t)};
}

// ---- Call volume: 3 stacked panels, call markers pop up and ping. Few keeps 1/4, Balanced 1/2, Many all vanilla calls (CallVolumeSystem).
const CALL_N=[4,9,18];
const CALL_TXT={en:["Few calls","Balanced","Many calls"],de:["Wenige Einsätze","Ausgewogen","Viele Einsätze"],fr:["Peu d'appels","Équilibré","Beaucoup d'appels"],es:["Pocos avisos","Equilibrado","Muchos avisos"],ru:["Мало вызовов","Сбалансированно","Много вызовов"]};
const callPos=i=>[((i*.61803)%1)*90+5,((i*.3247+.17)%1)*70+15];
const cstage=()=>CALL_N.map((n,m)=>`<div class="panel mixp"><div class="mname">${CALL_TXT[lang][m]}</div><div class="calls">${
  Array.from({length:n},(_,i)=>{const [x,y]=callPos(i);return `<i class="call" style="left:${x}%;top:${y}%;animation-delay:${(.8+i*.08).toFixed(2)}s"><b style="animation-delay:${(1.2+i*.23).toFixed(2)}s"></b></i>`}).join("")}</div></div>`).join("");

// ---- Call severity: bars for the six AMPDS (Omega to Echo) levels. Weights copied from Ampds.cs (Mix); update if that changes.
const LV=[["Omega","#9aa3ad"],["Alpha","#4ade80"],["Bravo","#facc15"],["Charlie","#fb923c"],["Delta","#ef4444"],["Echo","#a855f7"]];
const MIXW={
  Realistic:[[0,0,1,4,3,1],[0,2,4,3,1,0],[1,4,3,1,0,0],[3,4,2,0,0,0]],
  Balanced:[[0,0,0,1,2,1],[0,0,1,2,1,0],[0,1,2,2,1,0],[1,2,2,0,0,0]],
  Dramatic:[[0,0,0,0,3,1],[0,0,0,1,2,0],[0,0,1,1,2,0],[1,1,1,0,0,0]]};
const share=m=>{const a=[0,0,0,0,0,0];
  MIXW[m].forEach(w=>{const s=w,t=s.reduce((x,y)=>x+y,0)||1;s.forEach((v,i)=>a[i]+=v/t)});
  const sum=a.reduce((x,y)=>x+y,0);return a.map(v=>Math.round(v/sum*100))};
const mstage=()=>Object.keys(MIXW).map(m=>{const sh=share(m);
  return `<div class="panel mixp"><div class="mname">${T[lang].mix[m]}</div><div class="bars">${
    LV.map(([n,c],i)=>`<div><span>${sh[i]}%</span><i style="height:${sh[i]*2}rem;background-color:${c};animation-delay:${(.8+i*.09).toFixed(2)}s"></i><span>${n}</span></div>`).join("")}</div></div>`}).join("");

// ---- Emergency doctor: right panel adds the doctor car following 112 behind the ambulance.
const NROUTE="M163 680V590C163 480 206 490 206 395V215";
const dummy=(x,y,a,c)=>`<path d="${sq(70,44,14)}" transform="translate(${x} ${y}) rotate(${a})" fill="${c}"/>`;
const nefScene=m=>SV(`<rect width="300" height="500" fill="#2a3a30"/>`
  +`<rect x="69" width="162" height="500" fill="#808080"/><rect y="79" width="300" height="162" fill="#808080"/>`
  +`<rect x="115" width="70" height="500" fill="#262626"/><rect y="125" width="300" height="70" fill="#262626"/>`
  +`<path d="M0 160H115M185 160H300" stroke="#8a8a8a" stroke-width="3" stroke-dasharray="16 14"/>`
  +`<path d="M138 100l12-12 12 12M138 330l12-12 12 12" fill="none" stroke="#555" stroke-width="4" stroke-linecap="round" stroke-linejoin="round"/>`
  +`<path class="geo" d="${NROUTE}" fill="none"/>${DEFS}<g class="fade">`
  +dummy(45,177,0,"#8a94a6")+dummy(255,143,180,"#a3acba")+dummy(150,50,-90,"#6f7a8d")
  +(m?`<path class="doc" fill="#f2efe6"/><path class="dst" fill="#e87333"/><path class="dws" fill="#9cc3e6"/><path class="dg1" filter="url(#glow)"/><path class="dg2" filter="url(#glow)"/><path class="db1"/><path class="db2"/><path class="dgm" filter="url(#glow)"/><path class="dm" fill="#7cc4ff"/>`:"")
  +`${AMB}</g>`);
const nstage=()=>PANELS(2,T[lang].nefTags,nefScene);
function initNef(svg,m){
  const r=rig(svg), R=r.ribbon, q=n=>svg.querySelector(n);
  return t=>{
    q(".fade").setAttribute("opacity",FADE(t));
    const s=EIO((t-.8)/4.2)*r.L;
    r.draw(s,t);
    if(m){const d=s-112;
      q(".doc").setAttribute("d",R(d,0,60,19,12));
      q(".dst").setAttribute("d",R(d,30,38,19,0));
      q(".dws").setAttribute("d",R(d,6,15,14,3));
      const ph=Math.floor(t/.3)%2, rd=R(d,42,52,5,5);
      q(".dm").setAttribute("d",rd);q(".dm").setAttribute("fill",ph?"#7cc4ff":"#123e7a");
      const gm=q(".dgm");gm.setAttribute("d",rd);gm.setAttribute("stroke","#4db2ff");gm.setAttribute("stroke-width",8);gm.setAttribute("fill","#4db2ff");gm.setAttribute("opacity",ph?.6:.08);
      [["1",7.5,ph],["2",-7.5,1-ph]].forEach(([n,o,on])=>{const p=R(d,17,23,7,2,o);
        q(".db"+n).setAttribute("d",p);q(".db"+n).setAttribute("fill",on?"#4db2ff":"#123e7a");
        const g=q(".dg"+n);g.setAttribute("d",p);g.setAttribute("stroke","#4db2ff");g.setAttribute("stroke-width",8);g.setAttribute("fill","#4db2ff");g.setAttribute("opacity",on?.7:.08)});}
  };
}

// ---- On-scene time: 0 / 30 / 60 game minutes, shown as 0 / 2.5 / 5 s of care.
const SCN_TXT={en:["Vanilla: drives straight on","30 min on scene","60 min on scene"],de:["Standard: fährt direkt weiter","30 Min. vor Ort","60 Min. vor Ort"],fr:["Vanilla : repart aussitôt","30 min sur place","60 min sur place"],es:["Vanilla: sigue directamente","30 min en el lugar","60 min en el lugar"],ru:["Оригинал: сразу уезжает","30 мин на месте","60 мин на месте"]};
const SDUR=[0,2.5,5];
const sceneSvg=()=>SV(`<rect width="620" height="155" fill="#808080"/><rect y="25" width="620" height="80" fill="#262626"/><path d="M0 65H620" stroke="#8a8a8a" stroke-width="3" stroke-dasharray="16 14"/><path class="geo" d="M-160 82H900" fill="none"/>${DEFS}<g class="fade"><circle cx="330" cy="130" r="7" fill="#ffd166"/><path class="ring" d="M330 116" fill="none" stroke="#4ade80" stroke-width="4"/>${AMB}</g>`,"0 0 620 155");
const sstage=()=>PANELS(3,SCN_TXT[lang],sceneSvg);
function initScene(svg,m){
  const r=rig(svg), q=n=>svg.querySelector(n), D=SDUR[m], tl=2.1+D;
  return t=>{
    q(".fade").setAttribute("opacity",FADE(t));
    r.draw(!D?clamp((t-.8)/2.4)*1060:t<tl?EO((t-.8)/1.3)*580:580+EIO((t-tl)/1.6)*480,t);
    const p=D&&t>2.1&&t<tl?clamp((t-2.1)/D):0;
    const a=Math.min(p,.9999)*2*Math.PI;
    q(".ring").setAttribute("d",p?`M330 116A14 14 0 ${p>.5?1:0} 1 ${330+14*Math.sin(a)} ${130-14*Math.cos(a)}`:"M330 116");
  };
}

// ---- Parking: on the road (blocks the lane) vs on the pavement.
const PARK_TXT={en:["Parks on the road","Parks on the pavement"],de:["Parkt auf der Straße","Parkt auf dem Gehweg"],fr:["Se gare sur la route","Se gare sur le trottoir"],es:["Aparca en la calzada","Aparca en la acera"],ru:["Паркуется на дороге","Паркуется на тротуаре"]};
const PARK_ROUTE=["M170 760V250","M170 760V640C170 500 235 520 235 390V250"];
const parkSvg=m=>SV(`<rect width="300" height="500" fill="#808080"/><rect x="20" width="180" height="500" fill="#262626"/><path d="M110 0V500" stroke="#8a8a8a" stroke-width="3" stroke-dasharray="16 14"/><path class="geo" d="${PARK_ROUTE[m]}" fill="none"/>${DEFS}<g class="fade"><path class="car" d="${sq(70,44,14)}" fill="#8a94a6"/>${AMB}</g>`);
const pstage=()=>PANELS(2,PARK_TXT[lang],parkSvg);
function initPark(svg,m){
  const r=rig(svg), q=n=>svg.querySelector(n), car=q(".car");
  return t=>{
    q(".fade").setAttribute("opacity",FADE(t));
    r.draw(EO((t-.8)/2.6)*r.L,t);
    place(car,170,m?640-EIO((t-3.2)/3.4)*760:700-EO((t-2.2)/2)*300);
  };
}

// ---- Lane change: a blocker in the ambulance's lane, the neighbouring lane is free.
const LANE_TXT={en:["Stuck behind the blocker","Switches to the free lane"],de:["Steckt hinter dem Hindernis","Wechselt auf die freie Spur"],fr:["Bloquée derrière l'obstacle","Passe sur la voie libre"],es:["Atascada tras el obstáculo","Pasa al carril libre"],ru:["Застряла за препятствием","Перестраивается на свободную полосу"]};
const LANE_ROUTE=["M100 760V300","M100 760V600C100 470 200 490 200 340V-250"];
const laneSvg=m=>SV(`<rect width="300" height="500" fill="#808080"/><rect x="50" width="200" height="500" fill="#262626"/><path d="M150 0V500" stroke="#8a8a8a" stroke-width="3" stroke-dasharray="16 14"/><path class="geo" d="${LANE_ROUTE[m]}" fill="none"/>${DEFS}<g class="fade"><path class="blk" d="${sq(70,44,14)}" fill="#8a94a6"/>${AMB}</g>`);
const lstage=()=>PANELS(2,LANE_TXT[lang],laneSvg);
function initLane(svg,m){
  const r=rig(svg), q=n=>svg.querySelector(n);
  place(q(".blk"),100,250);
  return t=>{q(".fade").setAttribute("opacity",FADE(t));r.draw(m?EIO((t-.8)/5)*(r.L+110):EO((t-.8)/2.4)*460,t)};
}

// ---- Red light: cars at the stop line in front of the ambulance. Mod: they drive through the red to clear the way.
const RED_TXT={en:["Waits at the red light","Cars clear the way"],de:["Wartet an der roten Ampel","Autos machen Platz"],fr:["Attend au feu rouge","Les voitures libèrent le passage"],es:["Espera en el semáforo en rojo","Los coches abren paso"],ru:["Ждёт на красный","Машины освобождают путь"]};
const redSvg=()=>SV(`<rect width="300" height="500" fill="#2a3a30"/><rect x="69" width="162" height="500" fill="#808080"/><rect y="49" width="300" height="162" fill="#808080"/><rect x="115" width="70" height="500" fill="#262626"/><rect y="95" width="300" height="70" fill="#262626"/><path d="M0 130H115M185 130H300" stroke="#8a8a8a" stroke-width="3" stroke-dasharray="16 14"/><path d="M115 220H185" stroke="#e8e8e8" stroke-width="4"/><path d="${sq(16,40,6)}" transform="translate(208 195)" fill="#14202e"/><circle cx="208" cy="185" r="5" fill="#ff4d4d"/><path class="geo" d="M150 700V-250" fill="none"/>${DEFS}<g class="fade"><path class="c1" d="${sq(70,44,14)}" fill="#8a94a6"/><path class="c2" d="${sq(70,44,14)}" fill="#a3acba"/>${AMB}</g>`);
const rstage=()=>PANELS(2,RED_TXT[lang],redSvg);
function initRed(svg,m){
  const r=rig(svg), q=n=>svg.querySelector(n), c=[[q(".c1"),257,2.8],[q(".c2"),337,3.2]];
  return t=>{
    q(".fade").setAttribute("opacity",FADE(t));
    c.forEach(([el,y,t0])=>place(el,150,m&&t>t0?y-(y+150)*EIO((t-t0)/2.4):y+400*(1-EO((t-.1)/1.3))));
    r.draw(!m||t<3.6?EO((t-.8)/2.2)*318:318+EIO((t-3.6)/5)*(r.L+110-318),t);
  };
}

// ---- Oncoming lane: mod overtakes the queue on the oncoming lane while oncoming cars pull to the kerb.
const ONC_TXT={en:["Stuck in the queue","Overtakes on the oncoming lane"],de:["Steckt in der Schlange","Überholt auf der Gegenfahrbahn"],fr:["Bloquée dans la file","Double par la voie opposée"],es:["Atascada en la cola","Adelanta por el carril contrario"],ru:["Стоит в пробке","Обгон по встречной полосе"]};
const ONC_ROUTE=["M205 1000V350","M205 1000V700C205 560 114 580 114 420V60C114 -60 205 -40 205 -200V-400"];
const oncSvg=m=>SV(`<rect width="300" height="500" fill="#808080"/><rect x="40" width="220" height="500" fill="#262626"/><path d="M150 0V500" stroke="#8a8a8a" stroke-width="3" stroke-dasharray="16 14"/><path class="geo" d="${ONC_ROUTE[m]}" fill="none"/>${DEFS}<g class="fade">${[0,1,2].map(()=>`<path class="q" d="${sq(70,44,14)}" fill="#8a94a6"/>`).join("")}<path class="o1" d="${sq(70,44,14)}" fill="#a3acba"/><path class="o2" d="${sq(70,44,14)}" fill="#6f7a8d"/>${AMB}</g>`);
const onstage=()=>PANELS(2,ONC_TXT[lang],oncSvg);
function initOnc(svg,m){
  const r=rig(svg), q=n=>svg.querySelector(n), o=[q(".o1"),q(".o2")];
  Array.from(svg.querySelectorAll(".q")).forEach((el,i)=>place(el,205,300-i*80));
  return t=>{
    q(".fade").setAttribute("opacity",FADE(t));
    o.forEach((el,i)=>{const t0=.1+i*.9;
      place(el,m?95-37*EIO((t-2-i*.3)/1):95,m?-120+(160+i*110+120)*EO((t-t0)/1.4):-120+760*clamp((t-t0)/4.2),90)});
    r.draw(300+(m?clamp((t-.8)/7)*(r.L+110-300):EO((t-.8)/3)*350),t);
  };
}

// ---- Siren (prototype/siren.js): same drive in both panels, bottom to top: queue passed on the oncoming lane, then a red light.
// Left: siren the whole way. Right: only in the jam, on the oncoming lane and at the red light.
const SIR_TXT={
  en:{tags:["Siren always on","Siren only when needed"],on:"Siren on",off:"Siren off",jam:"Siren: traffic jam",onc:"Siren: oncoming",red:"Siren: red light"},
  de:{tags:["Sirene immer an","Sirene nur bei Bedarf"],on:"Sirene an",off:"Sirene aus",jam:"Sirene: Stau",onc:"Sirene: Gegenverkehr",red:"Sirene: rote Ampel"},
  fr:{tags:["Sirène toujours","Sirène si besoin"],on:"Sirène allumée",off:"Sirène éteinte",jam:"Sirène : bouchon",onc:"Sirène : voie opposée",red:"Sirène : feu rouge"},
  es:{tags:["Sirena siempre","Sirena solo si hace falta"],on:"Sirena encendida",off:"Sirena apagada",jam:"Sirena: atasco",onc:"Sirena: carril contrario",red:"Sirena: semáforo en rojo"},
  ru:{tags:["Сирена всегда","Сирена только при необходимости"],on:"Сирена вкл.",off:"Сирена выкл.",jam:"Сирена: пробка",onc:"Сирена: встречная",red:"Сирена: красный свет"}};
const SIR_ROUTE="M205 700V520C205 420 124 430 124 330V40C124 -60 205 -50 205 -150V-350";
const SIR_ZONES=[[520,330,"jam"],[330,160,"onc"],[160,30,"red"]];
const SIR_HEAD=560, SIR_END=-130;
const sirSvg=()=>SV(
  `<rect width="300" height="500" fill="#808080"/><rect x="40" width="220" height="500" fill="#262626"/>${DEFS}`
  +`<path d="M150 0V500" stroke="#8a8a8a" stroke-width="3" stroke-dasharray="16 14"/>`
  +`<rect x="0" y="60" width="300" height="80" fill="#262626"/><path d="M0 100H40M260 100H300" stroke="#8a8a8a" stroke-width="3" stroke-dasharray="16 14"/>`
  +`<path d="M150 150H260M40 52H150" stroke="#e8e8e8" stroke-width="4"/>`
  +`<path d="${sq(16,40,6)}" transform="translate(268 168)" fill="#14202e"/><circle cx="268" cy="158" r="5" fill="#ff4d4d"/><circle cx="268" cy="178" r="5" fill="#4ade80" opacity=".2"/>`
  +`<path class="geo" d="${SIR_ROUTE}" fill="none"/><g class="fade">`
  +[0,1].map(()=>`<path class="q" d="${sq(70,44,14)}" fill="#8a94a6"/>`).join("")
  +`<path class="o1" d="${sq(70,44,14)}" fill="#a3acba"/><path class="o2" d="${sq(70,44,14)}" fill="#6f7a8d"/>`
  +AMB
  +`<g class="wv" fill="none" stroke="#ffe14d" stroke-width="5" stroke-linecap="round">${[0,1,2].map(()=>`<path d="M-26 -22Q0 -40 26 -22"/>`).join("")}</g>`
  +`<g transform="translate(22 458)"><rect class="pl" width="150" height="30" rx="15" fill="#000" opacity=".65"/>`
  +`<g transform="translate(16 15)"><g class="son"><path d="M-6 -3h3l5 -4v14l-5 -4h-3z" fill="#ffe14d"/><path d="M6 -5q4 5 0 10" fill="none" stroke="#ffe14d" stroke-width="2" stroke-linecap="round"/></g>`
  +`<g class="soff"><path d="M-6 -3h3l5 -4v14l-5 -4h-3z" fill="#8fa0b8"/><path d="M-9 9L9 -9" stroke="#ff4d4d" stroke-width="2.5" stroke-linecap="round"/></g></g>`
  +`<text class="rt" x="32" y="20" font-size="14" font-weight="600" fill="#fff"></text></g></g>`);
const sirStage=()=>PANELS(2,SIR_TXT[lang].tags,sirSvg);
function initSiren(svg,m){
  const r=rig(svg), L=r.L, q=n=>svg.querySelector(n), geo=sampler(SIR_ROUTE), wv=q(".wv"), arcs=Array.from(wv.children);
  const o=[q(".o1"),q(".o2")], rt=q(".rt"), pl=q(".pl"), TX=SIR_TXT[lang];
  Array.from(svg.querySelectorAll(".q")).forEach((el,i)=>place(el,205,290-i*76));
  const at=s=>geo.at(Math.max(0,Math.min(L,s)));
  const sAt=y=>{let a=0,b=L;for(let i=0;i<30;i++){const c=(a+b)/2;if(at(c).y>y)a=c;else b=c}return a};
  const s0=sAt(SIR_HEAD), s1=sAt(SIR_END);
  const win=(h,a,b)=>EIO((a-h)/20)*EIO((h-b)/20);
  let last="";
  return t=>{
    q(".fade").setAttribute("opacity",FADE(t));
    const p=clamp((t-.6)/8.8), s=s0+(s1-s0)*(.6*p+.4*EIO(p)), P=at(s), P1=at(s+1), P0=at(s-1), hy=P.y;
    r.draw(s,t);
    [-130,-297].forEach((c0,i)=>{const yc=c0+1.38*(SIR_HEAD-hy),k=EIO(2*(1-Math.abs(yc-hy)/220));place(o[i],95-37*k,yc,90)});
    let amt=1,key="on";
    if(m){amt=win(hy,520,30);key=amt>.5?(SIR_ZONES.find(z=>hy<=z[0]&&hy>z[1])||[0,0,"off"])[2]:"off"}
    wv.setAttribute("opacity",amt);
    wv.setAttribute("transform",`translate(${P.x} ${P.y}) rotate(${Math.atan2(P1.y-P0.y,P1.x-P0.x)*180/Math.PI+90})`);
    arcs.forEach((a,i)=>{const u=(t/.9+i/3)%1;a.setAttribute("opacity",(1-u)*.9);a.setAttribute("transform",`translate(0 ${-6-u*34}) scale(${.7+.5*u})`)});
    q(".son").setAttribute("opacity",amt>.5?1:0);q(".soff").setAttribute("opacity",amt>.5?0:1);
    if(key!==last){last=key;rt.textContent=TX[key];pl.setAttribute("width",44+TX[key].length*7.4)}
  };
}

// ---- Bed capacity: 5 %, 10 % or a custom value (slider 5-50 %). 10 bed icons on a compressed scale.
const BED_V=[5,10,"custom"];
let bedCustom=S.BedCapacityPercent!==5&&S.BedCapacityPercent!==10, BED_CUSTOM=bedCustom?Math.max(5,Math.min(50,S.BedCapacityPercent)):25;
const BED_TXT={en:["5 %","10 %","Custom"],de:["5 %","10 %","Eigener Wert"],fr:["5 %","10 %","Personnalisé"],es:["5 %","10 %","Personalizado"],ru:["5 %","10 %","Свой вариант"]};
const BED_PTS=[[0,0],[5,2],[10,4],[50,10]];
const bedsOn=v=>{const k=BED_PTS.findIndex(p=>p[0]>=v),[x0,y0]=BED_PTS[k-1]||BED_PTS[0],[x1,y1]=BED_PTS[k];return Math.round(y0+(y1-y0)*(v-x0)/(x1-x0||1))};
const bedIcons=(v,anim)=>Array.from({length:10},(_,i)=>i<bedsOn(v)?`<i class="bed on" style="${anim?`animation-delay:${(.8+i*.07).toFixed(2)}s`:"animation:none"}"><b></b></i>`:`<i class="bed"></i>`).join("");
const pct=v=>(v-5)/45*100+"%";
const bstage=()=>BED_V.map((v,m)=>{const c=v==="custom";
  return `<div class="panel mixp bedp"><div class="mname">${BED_TXT[lang][m]}${c?`<span class="bedval"> ${BED_CUSTOM} %</span><div class="bslider"><div class="bfill" style="width:${pct(BED_CUSTOM)}"></div><div class="bthumb" style="left:${pct(BED_CUSTOM)}"></div></div>`:""}</div><div class="beds">${bedIcons(c?BED_CUSTOM:v,true)}</div></div>`}).join("");
const bedSet=(v,el)=>{
  v=Math.max(5,Math.min(50,Math.round(v/5)*5));BED_CUSTOM=v;bedCustom=true;S.BedCapacityPercent=v;
  const p=el.parentNode.parentNode;el.querySelector(".bfill").style.width=pct(v);el.querySelector(".bthumb").style.left=pct(v);
  p.querySelector(".bedval").textContent=` ${v} %`;p.querySelector(".beds").innerHTML=bedIcons(v,false);syncSel();
};
const bedAt=(el,x)=>{const r=el.getBoundingClientRect();return 5+clamp((x-r.left)/r.width)*45};

// ---- Full hospitals: vanilla drives to the full one, the mod skips it.
const FULL_TXT={en:["Sent to full hospitals too","Skips full hospitals"],de:["Auch zu vollen Häusern","Überspringt volle Häuser"],fr:["Va aussi aux hôpitaux pleins","Évite les hôpitaux pleins"],es:["Va también a hospitales llenos","Se salta los hospitales llenos"],ru:["Едет и в полные больницы","Пропускает полные больницы"]};
const FULL_LBL={en:["FULL","FREE"],de:["VOLL","FREI"],fr:["PLEIN","LIBRE"],es:["LLENO","LIBRE"],ru:["ПОЛНО","СВОБОДНО"]};
const HOSP_ROUTE=["M150 760V470C150 340 85 360 85 235","M150 760V470C150 340 215 360 215 235"];
const hosp=(cx,full)=>`<path d="${sq(110,130,24)}" transform="translate(${cx} 145)" fill="#e6edf5"/><path d="${sq(40,24,8)}" transform="translate(${cx} 198)" fill="#14202e"/><path d="M${cx} 92v20M${cx-10} 102h20" stroke="#4db2ff" stroke-width="6" stroke-linecap="round"/><text x="${cx}" y="152" text-anchor="middle" font-size="22" font-weight="700" fill="${full?"#d33":"#16a34a"}">${FULL_LBL[lang][full?0:1]}</text>`;
const hospSvg=m=>SV(`<rect width="300" height="500" fill="#2a3a30"/><rect x="40" y="220" width="220" height="45" fill="#262626"/><rect x="115" y="265" width="70" height="235" fill="#262626"/><path class="geo" d="${HOSP_ROUTE[m]}" fill="none"/>${DEFS}${hosp(85,true)}${hosp(215,false)}<g class="fade">${AMB}</g><g class="mk" opacity="0" transform="translate(${m?215:85} 66)"><circle r="18" fill="#14202e"/>${m?`<path d="M-9 1l6 7 12-14" fill="none" stroke="#4ade80" stroke-width="5" stroke-linecap="round" stroke-linejoin="round"/>`:`<path d="M-8 -8l16 16M8 -8l-16 16" stroke="#ff4d4d" stroke-width="5" stroke-linecap="round"/>`}</g>`);
const hstage=()=>PANELS(2,FULL_TXT[lang],hospSvg);
function initHosp(svg,m){
  const r=rig(svg), q=n=>svg.querySelector(n);
  return t=>{
    q(".fade").setAttribute("opacity",FADE(t));
    r.draw(EO((t-.8)/3.4)*r.L,t);
    q(".mk").setAttribute("opacity",clamp((t-4.2)/.4)*FADE(t));
  };
}

// ---- Outside EMS + outside hospitals (prototype/outside.js) ----
const OUT_TXT={en:["City services only","Neighbours can help"],de:["Nur eigene Dienste","Nachbarn helfen mit"],fr:["Services de la ville seulement","Les voisins aident"],es:["Solo servicios propios","Los vecinos ayudan"],ru:["Только городские службы","Помогают соседи"]};
const OUT_LIM={en:"CITY LIMIT",de:"STADTGRENZE",fr:"LIMITE DE VILLE",es:"LÍMITE MUNICIPAL",ru:"ГРАНИЦА ГОРОДА"};
const limTag=y=>`<rect x="24" y="${y}" width="${OUT_LIM[lang].length*7+14}" height="22" rx="6" fill="#14202e"/><text x="31" y="${y+15}" font-size="11" font-weight="700" font-family="system-ui,sans-serif" fill="#ffe14d">${OUT_LIM[lang]}</text>`; // svg is cropped ~20 units per side ("slice"), keep content in x 24..276
const OUT_ROUTE=["M200 800V300","M100 -260V200"]; // city ambulance northbound from the bottom, neighbour southbound from the top
const outAmb=()=>AMB.replace('fill="#e87333"','fill="#f2efe6"').replace('class="cross" fill="#fff"','class="cross" fill="#e53935"'); // other livery
const outSvg=m=>SV(`<rect width="300" height="500" fill="#808080"/><rect width="300" height="110" fill="#6b7a6e"/>`
  +`<rect x="45" width="210" height="500" fill="#262626"/><path d="M150 0V500" stroke="#e8e8e8" stroke-width="3" stroke-dasharray="16 14"/>`
  +`<path d="M0 110H300" stroke="#ffe14d" stroke-width="4" stroke-dasharray="10 8"/>`
  +limTag(118)
  +`<path class="geo" d="${OUT_ROUTE[m]}" fill="none"/>${DEFS}<g class="fade">`
  +`<circle class="ping" cx="150" cy="250" r="10" fill="none" stroke="#ff4d4d" stroke-width="3"/><circle cx="150" cy="250" r="8" fill="#ff4d4d"/>`
  +`${m?outAmb():AMB}</g>`);
const outStage=()=>PANELS(2,OUT_TXT[lang],outSvg);
function initOut(svg,m){
  const r=rig(svg), q=n=>svg.querySelector(n), ping=q(".ping");
  return t=>{
    q(".fade").setAttribute("opacity",FADE(t));
    r.draw(m?EO((t-.8)/2.6)*r.L:EIO((t-.8)/7)*r.L,t); // neighbour arrives in ~2.6 s, city unit takes ~7 s
    const u=(t/1.2)%1;ping.setAttribute("r",10+u*22);ping.setAttribute("opacity",1-u);
  };
}

// ---- Outside hospitals (Setting.OutsideHospitals, not in Setting.cs yet). The patient is picked up near the city limit.
// Left: ambulance and helicopter head back to the far city hospital (off the bottom). Right: both use the hospital just across the limit.
const OH_TXT={en:["City hospitals only","Nearest hospital, any city"],de:["Nur eigene Krankenhäuser","Nächstes Krankenhaus, egal wo"],fr:["Hôpitaux de la ville seulement","Hôpital le plus proche, où qu'il soit"],es:["Solo hospitales propios","Hospital más cercano, esté donde esté"],ru:["Только городские больницы","Ближайшая больница, любой город"]};
const OH_BLD={en:"Hospital",de:"Krankenhaus",fr:"Hôpital",es:"Hospital",ru:"Больница"};
const OH_SIGN={en:"City hospital  12 km",de:"Stadtkrankenhaus  12 km",fr:"Hôpital  12 km",es:"Hospital  12 km",ru:"Городская больница  12 км"};
const OH_ROUTE=["M135 300V900","M165 330V150"]; // left: southbound off the panel, right: northbound into the door
const OH_HELI=[[235,330],[235,700],[205,60]]; // start, left end, right end (helipad on the roof)
const heli=`<g class="heli"><path d="M-2 10h4v30h-4z" fill="#e0b400"/><path d="M-9 36h18" stroke="#222" stroke-width="3"/>`
  +`<ellipse rx="12" ry="19" fill="#ffcc00"/><ellipse cy="-9" rx="8" ry="7" fill="#9cc3e6"/><g class="rot"><path d="M-30 0H30M0 -30V30" stroke="#222" stroke-width="3" stroke-linecap="round" opacity=".7"/></g></g>`;
const ohSvg=()=>{const sg=OH_SIGN[lang].replace("  "," "),w=sg.length*8+50;return SV(`<rect width="300" height="500" fill="#2a3a30"/><rect y="140" width="300" height="360" fill="#808080"/>`
  +`<rect x="105" y="140" width="90" height="360" fill="#262626"/><path d="M150 140V500" stroke="#e8e8e8" stroke-width="3" stroke-dasharray="16 14"/>`
  +`<path d="${sq(200,130,30)}" transform="translate(150 75)" fill="#e6edf5"/><path d="${sq(44,30,8)}" transform="translate(165 125)" fill="#14202e"/>`
  +`<path d="M80 50v22M69 61h22" stroke="#4db2ff" stroke-width="7" stroke-linecap="round"/>`
  +`<circle cx="205" cy="60" r="22" fill="none" stroke="#8a94a6" stroke-width="3"/><text x="205" y="68" text-anchor="middle" font-size="22" font-weight="700" font-family="system-ui,sans-serif" fill="#8a94a6">H</text>`
  +`<text x="120" y="108" text-anchor="middle" font-size="18" font-weight="700" font-family="system-ui,sans-serif" fill="#1b2a44">${OH_BLD[lang]}</text>`
  +`<path d="M0 200H300" stroke="#ffe14d" stroke-width="4" stroke-dasharray="10 8"/>`
  +limTag(208)
  +`<rect x="${150-w/2}" y="454" width="${w}" height="28" rx="14" fill="#14202e" opacity=".9"/><path d="M${150-w/2+18}459v12M${150-w/2+13}466l5 5 5-5" fill="none" stroke="#fff" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round"/><text x="${150-w/2+34}" y="473" font-size="13" font-weight="600" font-family="system-ui,sans-serif" fill="#fff">${sg}</text>`
  +`<path class="geo" d="${OH_ROUTE[0]}" fill="none"/>${DEFS}<g class="fade">${AMB}${heli}</g>`)};
// Both panels share the svg; the route is swapped per panel in init so the markup stays identical.
const ohStage=()=>PANELS(2,OH_TXT[lang],ohSvg);
function initOh(svg,m){
  svg.querySelector(".geo").setAttribute("d",OH_ROUTE[m]);
  const r=rig(svg), q=n=>svg.querySelector(n), h=q(".heli"), rot=q(".rot"), [x0,y0]=OH_HELI[0], [x1,y1]=OH_HELI[m?2:1];
  return t=>{
    q(".fade").setAttribute("opacity",FADE(t));
    r.draw(m?EO((t-.8)/3)*r.L:EIO((t-.8)/5)*r.L,t);
    const p=EIO((t-1.2)/(m?3.5:4.5)), s=1-.25*Math.sin(Math.PI*p); // shrinks a bit mid-flight: climbs, then lands
    h.setAttribute("transform",`translate(${x0+(x1-x0)*p} ${y0+(y1-y0)*p}) rotate(${m?-8:180}) scale(${s})`);
    rot.setAttribute("transform",`rotate(${t*1400%360})`);
  };
}


// ---- Shell ----
const settingPairs=()=>Object.entries(S).map(([k,v])=>[k,ENUMS[k]?ENUMS[k].indexOf(v):+v]);
const saveSettings=()=>settingPairs().forEach(([k,v])=>trigger("realisticEMS","setSetting",k,v));
const close=()=>trigger("realisticEMS","closeIntro"); // Skip changes nothing: the setup starts from the current settings.
let shown=false,scr=0;
const GL="ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789#%&*+?<>/";
function heading(txt){
  const h=$("#h");cancelAnimationFrame(scr);
  if(step!==0||shown){h.textContent=txt;if(step!==0)shown=false;return}
  shown=true;const t0=now();
  (function f(){const p=(now()-t0)/1500;
    if(p>=1){h.textContent=txt;return}
    h.textContent=Array.from(txt).map((c,i)=>c===" "||p>.2+.8*i/txt.length?c:GL[Math.random()*GL.length|0]).join("");
    scr=requestAnimationFrame(f)})();
}
// Choice pages: key = setting, vals = value of panel 0,1,(2), stack = 3 panels below each other.
const PG={
  3:{key:"OnlyDepotsDispatch",vals:[false,true],stage:dstage,init:initDispatch},
  4:{key:"OutsideEms",vals:[false,true],stage:outStage,init:initOut},
  5:{key:"CallVolume",vals:["Few","Balanced","Many"],stage:cstage,stack:1},
  6:{key:"CallMix",vals:["Realistic","Balanced","Dramatic"],stage:mstage,stack:1},
  7:{key:"EnableNef",vals:[false,true],stage:nstage,init:initNef},
  8:{key:"OnSceneMinutes",vals:[0,30,60],stage:sstage,init:initScene,stack:1},
  9:{key:"ParkOnSidewalk",vals:[false,true],stage:pstage,init:initPark},
  10:{key:"EmergencyCorridor",vals:[false,true],stage,init},
  11:{key:"OncomingOvertake",vals:[false,true],stage:onstage,init:initOnc},
  12:{key:"EmergencyLaneChange",vals:[false,true],stage:lstage,init:initLane},
  13:{key:"ClearRedLight",vals:[false,true],stage:rstage,init:initRed},
  14:{key:"SirenOnlyWhenNeeded",vals:[false,true],stage:sirStage,init:initSiren},
  15:{key:"BedCapacityPercent",vals:BED_V,stage:bstage,stack:1,
     set:v=>{bedCustom=v==="custom";S.BedCapacityPercent=bedCustom?BED_CUSTOM:v},isSel:v=>v==="custom"?bedCustom:!bedCustom&&S.BedCapacityPercent===v},
  16:{key:"RejectFullHospitals",vals:[false,true],stage:hstage,init:initHosp},
  17:{key:"OutsideHospitals",vals:[false,true],stage:ohStage,init:initOh}
};
// Saved screen: ring and tick grow through their path data (Gameface has no stroke-dasharray). Ring 0.1-0.7 s, tick 0.85-1.25 s.
let savedT=0;
const TICK=sampler("M52 77L68 93L98 59"), BEND=Math.hypot(16,16);
const grow=(t,d)=>{const x=Math.min(1,Math.max(0,t/d));return 1-Math.pow(1-x,3)};
function drawSaved(t){
  const a=grow(t-.1,.6)*359.9, r=a*Math.PI/180, s=grow(t-.85,.4)*TICK.L, p=TICK.at(s);
  if(a>0)$(".ring").setAttribute("d",`M75 7A68 68 0 ${a>180?1:0} 1 ${(75+68*Math.sin(r)).toFixed(2)} ${(75-68*Math.cos(r)).toFixed(2)}`);
  if(s>0)$(".tick").setAttribute("d",`M52 77${s>BEND?"L68 93":""}L${p.x.toFixed(2)} ${p.y.toFixed(2)}`);
}
const panels=()=>Array.from($("#stage").children);
function syncSel(){const g=PG[step];panels().forEach((p,i)=>p.classList.toggle("sel",!!g&&(g.isSel?g.isSel(g.vals[i]):S[g.key]===g.vals[i])))}
function render(){
  const t=T[lang], card=$(".card"), top=$(".top");
  const dt=$("#dots");if(dt.children.length!==N)dt.innerHTML="<i></i>".repeat(N);Array.from(dt.children).forEach((d,i)=>{d.className=i===step?"cur":i<step?"on":""}); // keep the elements so the pill animates
  const st=$("#stage"), pg=PG[step], kind=pg?step:"r";
  if(stageKey!==lang+kind){stageKey=lang+kind;st.className="stage"+(pg&&pg.stack?" stack":"");st.innerHTML=(pg?pg.stage:stage)();
    scenes=pg&&!pg.init?[]:Array.from(st.querySelectorAll("svg")).map(pg?pg.init:init);}
  syncSel();
  if(step>0&&(prev<2||kind!==pk))start=now()+800;pk=kind; // each scene starts 0.8 s after Continue
  prev=step;const fresh=!shown;
  card.classList.toggle("intro",step<2||step===N);card.classList.toggle("fin",step===N);card.classList.toggle("bare",step===2||!!pg);
  top.classList.toggle("welcome",step<3||step===N);top.classList.toggle("big",step===0||step===N);
  heading(t.steps[step].t);$("#sub").textContent=t.steps[step].s;
  let h="";
  if(step===0) h=`<div class="langs">${LANGS.map(([l,nm])=>`<button class="lbox ${chosen&&lang===l?"on":""}" data-l="${l}"${fresh?"":' style="animation:none"'}>${nm}</button>`).join("")}</div>`;
  else if(step===1) h=`<div class="langs">${t.theme.map((nm,i)=>`<button class="lbox ${dark===!!i?"on":""}" data-d="${i}"${fresh?"":' style="animation:none"'}>${nm}</button>`).join("")}</div>`;
  else if(step===N) h=`<div class="done"><div class="dwrap"><i class="dping"></i><i class="ddisc"></i>${[0,1,2,3,4,5,6,7].map(i=>`<i class="sp s${i}${i%2?" y":""}"></i>`).join("")}<svg viewBox="0 0 150 150" style="width:150rem;height:150rem"><path class="ring" fill="none" stroke="#4ade80" stroke-width="5" stroke-linecap="round"/><path class="tick" fill="none" stroke="#fff" stroke-width="9" stroke-linecap="round" stroke-linejoin="round"/></svg></div></div>`;
  $("#body").innerHTML=h;savedT=now();
  $("#back").textContent=t.back;$("#back").style.visibility=step&&step<N?"visible":"hidden";
  $("#skip").textContent=t.skip;$("#skip").style.visibility=step<N?"visible":"hidden";
  nextVis();$("#next").textContent=step===N?t.close:step===N-1?t.done:t.next;
}
const nextVis=()=>{$("#next").style.visibility=step===0&&!(chosen&&ready)?"hidden":"visible"};
const readyT=setTimeout(()=>{ready=true;nextVis()},2000); // heading scramble + language boxes finished
const up=(el,f)=>{for(;el&&el!==root;el=el.parentNode)if(el.nodeType===1&&f(el))return el;return null};
const isSlider=el=>el.classList.contains("bslider");
let drag=null;
root.addEventListener("mousedown",e=>{const el=up(e.target,isSlider);if(el){drag=el;bedSet(bedAt(el,e.clientX),el)}});
root.addEventListener("mousemove",e=>{if(drag)bedSet(bedAt(drag,e.clientX),drag)});
const stopDrag=()=>{drag=null};
window.addEventListener("mouseup",stopDrag);
root.addEventListener("click",e=>{
  const st=$("#stage"), pn=up(e.target,el=>el.parentNode===st);
  if(pn&&PG[step]){const g=PG[step],v=g.vals[panels().indexOf(pn)];g.set?g.set(v):S[g.key]=v;syncSel();return}
  const b=up(e.target,el=>el.tagName.toLowerCase()==="button"); if(!b) return; if(b.blur) b.blur(); // no lingering focus ring after a click
  const l=b.getAttribute("data-l"), dk=b.getAttribute("data-d");
  if(dk!==null){dark=dk=="1";root.classList.toggle("dark",dark);try{store.setItem("realisticEMS.dark",dark?"1":"0")}catch{}render()}
  else if(l){lang=l;chosen=true;render();trigger("realisticEMS","setSetting","Language",LANGS.findIndex(x=>x[0]===l)+1);}
  else if(b.id==="back"){step--;render();}
  else if(b.id==="next"){if(step===N)return close();if(step<N-1)step++;else{saveSettings();step=N}render();}
  else if(b.id==="skip")close();
});
(function loop(){const n=now();if(step===N)drawSaved((n-savedT)/1000);scenes.forEach(f=>f(Math.max(0,n-start)/1000%10));raf=requestAnimationFrame(loop)})();
render();
return ()=>{clearTimeout(readyT);cancelAnimationFrame(raf);cancelAnimationFrame(scr);window.removeEventListener("mouseup",stopDrag);root.innerHTML=""};
}
