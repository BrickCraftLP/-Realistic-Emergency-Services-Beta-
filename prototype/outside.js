// Outside EMS screen (Setting.OutsideEms, not in Setting.cs yet). Left: only the city's own ambulance responds and drives
// the long way up from the city. Right: a neighbouring-city ambulance crosses the city limit and gets there first.
// Uses globals from intro.html (lang, sq, rig, DEFS, AMB, PANELS, clamp, EIO, EO, FADE, SV) at call time only.
const OUT_TXT={en:["City services only","Neighbours can help"],de:["Nur eigene Dienste","Nachbarn helfen mit"]};
const OUT_LIM={en:"CITY LIMIT",de:"STADTGRENZE"};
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
const OH_TXT={en:["City hospitals only","Nearest hospital, any city"],de:["Nur eigene Krankenhäuser","Nächstes Krankenhaus, egal wo"]};
const OH_BLD={en:"Hospital",de:"Krankenhaus"};
const OH_SIGN={en:"City hospital  12 km",de:"Stadtkrankenhaus  12 km"};
const OH_ROUTE=["M135 300V900","M165 330V150"]; // left: southbound off the panel, right: northbound into the door
const OH_HELI=[[235,330],[235,700],[205,60]]; // start, left end, right end (helipad on the roof)
const heli=`<g class="heli"><path d="M-2 10h4v30h-4z" fill="#e0b400"/><path d="M-9 36h18" stroke="#222" stroke-width="3"/>`
  +`<ellipse rx="12" ry="19" fill="#ffcc00"/><ellipse cy="-9" rx="8" ry="7" fill="#9cc3e6"/><g class="rot"><path d="M-30 0H30M0 -30V30" stroke="#222" stroke-width="3" stroke-linecap="round" opacity=".7"/></g></g>`;
const ohSvg=()=>{const sg=OH_SIGN[lang].replace("  "," "),w=sg.length*7.4+50;return SV(`<rect width="300" height="500" fill="#2a3a30"/><rect y="140" width="300" height="360" fill="#808080"/>`
  +`<rect x="105" y="140" width="90" height="360" fill="#262626"/><path d="M150 140V500" stroke="#e8e8e8" stroke-width="3" stroke-dasharray="16 14"/>`
  +`<path d="${sq(200,130,30)}" transform="translate(150 75)" fill="#e6edf5"/><path d="${sq(44,30,8)}" transform="translate(165 125)" fill="#14202e"/>`
  +`<path d="M80 50v22M69 61h22" stroke="#4db2ff" stroke-width="7" stroke-linecap="round"/>`
  +`<circle cx="205" cy="60" r="22" fill="none" stroke="#8a94a6" stroke-width="3"/><text x="205" y="68" text-anchor="middle" font-size="22" font-weight="700" font-family="system-ui,sans-serif" fill="#8a94a6">H</text>`
  +`<text x="120" y="108" text-anchor="middle" font-size="18" font-weight="700" font-family="system-ui,sans-serif" fill="#1b2a44">${OH_BLD[lang]}</text>`
  +`<path d="M0 200H300" stroke="#ffe14d" stroke-width="4" stroke-dasharray="10 8"/>`
  +limTag(208)
  +`<rect x="${150-w/2}" y="454" width="${w}" height="28" rx="14" fill="#14202e" opacity=".9"/><path d="M${150-w/2+18}459v12M${150-w/2+13}466l5 5 5-5" fill="none" stroke="#fff" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round"/><text x="${150-w/2+34}" y="473" font-size="13" font-weight="600" font-family="system-ui,sans-serif" fill="#fff" textLength="${w-48}" lengthAdjust="spacingAndGlyphs">${sg}</text>`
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
