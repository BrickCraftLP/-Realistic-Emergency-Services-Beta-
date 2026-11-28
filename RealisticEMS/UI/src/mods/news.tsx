// "What's new" screen: page 1 = last 3 changelogs, page 2 = animated "report bugs on GitHub" with a button that opens the issues page.
// Opened by DispatchUISystem (binding realisticEMS.news) after the setup screen or once per version; closing sends closeNews.
// Same window as the setup screen (styles come from intro.scss). Gameface: no CSS grid/gap/variables, SVG animated through attributes.
import { useEffect, useRef, useState } from "react";
import { bindValue, trigger, useValue } from "cs2/api";
import { useLocalization } from "cs2/l10n";
import "./intro.scss";
import "./news.scss";

const news$ = bindValue<boolean>("realisticEMS", "news", false);
const newsBug$ = bindValue<boolean>("realisticEMS", "newsBug", false);
// Direct report (LogExport.Send): screenshot list from ReportShots (url empty until the thumbnail is made), consent, send progress.
const shots$ = bindValue<string>("realisticEMS", "shots", "[]");
const canSend$ = bindValue<boolean>("realisticEMS", "canSend", false);
const reportState$ = bindValue<string>("realisticEMS", "reportState", "");
const MAX_SHOTS = 3; // ReportShots.Max
type Shot = { name: string; url: string; time: string };

type Section = { kind: "new" | "fixed" | "removed"; items: string[] };
type Entry = { v: string; en: Section[]; de: Section[] };

// Newest first. Keep only the last 3 here; older ones live on GitHub. When adding a version, also bump Mod.Version (Mod.cs).
const LOG: Entry[] = ([
    {
        v: "26.0.4b",
        en: [
            { kind: "new", items: [
                "Volunteer fire brigade: make any fire station volunteer. Crews drive in first, the roof siren sounds, upkeep drops. Its ambulances still leave at once.",
                "Help from neighbours: choose in setup whether outside ambulances and hospitals help out.",
                "Bug reports from the game: add up to 3 screenshots and a note, then send. Only with your consent.",
                "Crash safety net: a failing module restarts on its own and tells you.",
                "City theme vehicles: police, fire engines and helicopters match your city.",
                "2D map redrawn: smooth parks and water, roads by class like a street map.",
                "Dark mode everywhere: setup and What's new follow the panel.",
                "Angled scene parking on narrow sidewalks. Bus stops, trees and parked cars stay free.",
                "One police patrol serves every patient in a building.",
            ] },
            { kind: "fixed", items: [
                "Units parked aside can be clicked again.",
                "Units no longer drive on to a finished call.",
                "The road block at fires holds: only blue lights enter.",
                "Units on another call no longer wait endlessly at closed streets.",
            ] },
        ],
        de: [
            { kind: "new", items: [
                "Freiwillige Feuerwehr: jede Feuerwache kann freiwillig werden. Die Mannschaft fährt zuerst ein, die Dachsirene heult, die Unterhaltskosten sinken. Ihre RTW fahren weiter sofort aus.",
                "Hilfe von Nachbarn: im Setup wählen, ob RTW und Krankenhäuser von außerhalb aushelfen.",
                "Fehlerberichte aus dem Spiel: bis zu 3 Screenshots und eine Notiz anhängen und senden. Nur mit deiner Zustimmung.",
                "Absturz-Sicherung: ein fehlerhaftes Modul startet von selbst neu und sagt Bescheid.",
                "Fahrzeuge nach Stadt-Thema: Polizei, Löschfahrzeuge und Hubschrauber passen zu deiner Stadt.",
                "2D-Karte neu gezeichnet: glatte Parks und Gewässer, Straßen nach Klasse wie ein Stadtplan.",
                "Dunkler Modus überall: Setup und Was ist neu folgen dem Panel.",
                "Schräg parken auf schmalen Gehsteigen. Bushaltestellen, Bäume und parkende Autos bleiben frei.",
                "Eine Polizeistreife betreut alle Patienten eines Gebäudes.",
            ] },
            { kind: "fixed", items: [
                "Abseits geparkte Einheiten lassen sich wieder anklicken.",
                "Einheiten fahren nicht mehr zu einem beendeten Einsatz weiter.",
                "Die Straßensperre bei Bränden hält: nur Blaulicht fährt hinein.",
                "Einheiten im Einsatz warten nicht mehr endlos an gesperrten Straßen.",
            ] },
        ],
    },
    {
        v: "26.0.3b",
        en: [
            { kind: "new", items: [
                "Fire alarm levels: more engines and police, scaled by building and street. Still burning? Next alarm. Police hold the scene as long as it burns.",
                "Street closed at fires: through traffic detours, responders still get in.",
                "Highway crashes: from rear-end to pileup, with closed lanes, police and road maintenance.",
                "Rescue helicopter (experimental): doctor and patient flights. Lands on sports fields, police drive the doctor. Island clinics fly out critical patients.",
                "Ambulance Station: a small base for one unit, listed with the clinic.",
                "Station options: ambulances with a doctor (NAW), a NEF at the fire station, and the fire brigade livery for their ambulances.",
                "Road reach: no units are sent across the water.",
                "The building panel shows your bed slider.",
            ] },
            { kind: "fixed", items: [
                "NEFs and helicopters no longer pull ambulances off a call.",
                "Highway Rettungsgasse is wider and steadier.",
                "Smoother frame rates in big cities.",
            ] },
        ],
        de: [
            { kind: "new", items: [
                "Brandalarm-Stufen: mehr Löschfahrzeuge und Polizei, je nach Gebäude und Straße. Brennt es noch? Nächste Alarmstufe. Die Polizei bleibt, solange es brennt.",
                "Straßensperre bei Bränden: Durchgangsverkehr fährt außen herum, Einsatzkräfte kommen durch.",
                "Unfälle auf der Autobahn: vom Auffahrunfall bis zur Massenkarambolage, mit gesperrten Spuren, Polizei und Straßendienst.",
                "Rettungshubschrauber (experimentell): Notarzt- und Patientenflüge. Landet auf Sportplätzen, die Polizei bringt den Notarzt. Kliniken auf Inseln fliegen kritische Patienten aus.",
                "Rettungsstelle: kleine Wache für eine Einheit, bei der Klinik gelistet.",
                "Wachen-Optionen: RTW mit Notarzt (NAW), ein NEF an der Feuerwache und die Feuerwehr-Lackierung für deren RTW.",
                "Straßenerreichbarkeit: keine Einheiten über das Wasser.",
                "Das Gebäudefenster zeigt deinen Betten-Regler.",
            ] },
            { kind: "fixed", items: [
                "NEF und Hubschrauber ziehen keine RTW mehr aus dem Einsatz.",
                "Rettungsgasse auf der Autobahn ist breiter und stabiler.",
                "Flüssigere Bildraten in großen Städten.",
            ] },
        ],
    },
    {
        v: "26.0.2b",
        en: [
            { kind: "new", items: [
                "Rettungsgasse reworked: on highways every traffic jam forms the corridor, on multi-lane roads as soon as an emergency vehicle comes. Left lane goes left, all others right, trucks included. Ramps stay clear, convoys pass together.",
                "Narrow roads: both directions pull to the kerb and the emergency vehicle drives on the centre line. If the road is too narrow, the queue turns off at the next junction.",
                "Oncoming overtake: with trucks or buses in the queue the oncoming lane is closed and the whole queue is passed.",
                "Driving aids now cover every vehicle with lights: ambulance, emergency doctor, police and fire brigade.",
                "Option \"Siren only when needed\": in jams, overtakes and at red lights.",
                "Left-hand traffic cities are mirrored automatically.",
                "Dispatch panel in Material 3 with light and dark mode, plus a 3D city map.",
                "Call info (code, phase, units, times) in the selected vehicle panel.",
            ] },
            { kind: "fixed", items: ["\"Export log\" now writes a SHA-256 hash file instead of a signature."] },
        ],
        de: [
            { kind: "new", items: [
                "Rettungsgasse überarbeitet: Auf der Autobahn bildet jeder Stau die Gasse, auf mehrspurigen Straßen sobald ein Einsatzfahrzeug kommt. Linke Spur nach links, alle anderen nach rechts, Lkw inklusive. Rampen bleiben frei, Kolonnen fahren gemeinsam durch.",
                "Schmale Straßen: Beide Richtungen fahren an den Rand, das Einsatzfahrzeug fährt auf der Mittellinie. Ist die Straße zu eng, biegt die Kolonne an der nächsten Kreuzung ab.",
                "Überholen auf der Gegenfahrbahn: Stehen Lkw oder Busse in der Kolonne, wird die Gegenfahrbahn gesperrt und die ganze Kolonne überholt.",
                "Die Fahrhilfen gelten für alle Fahrzeuge mit Blaulicht: RTW, NEF, Polizei und Feuerwehr.",
                "Option \"Sirene nur bei Bedarf\": im Stau, beim Überholen und an roten Ampeln.",
                "Städte mit Linksverkehr werden automatisch gespiegelt.",
                "Einsatzpanel in Material 3 mit hellem und dunklem Modus, dazu eine 3D-Stadtkarte.",
                "Einsatzinfo (Code, Phase, Einheiten, Zeiten) im Fahrzeugfenster.",
            ] },
            { kind: "fixed", items: ["\"Protokoll exportieren\" schreibt jetzt eine SHA-256-Hashdatei statt einer Signatur."] },
        ],
    },
    {
        v: "26.0.1b",
        en: [
            { kind: "new", items: [
                "Call volume option: Few, Balanced or Many sick and injured calls (about half, as vanilla, about twice). Deaths are not affected.",
                "Setup screen on the first game load, and again from the Dashboard of the EMS panel.",
                "This \"What's new\" screen after every update.",
                "Fire engines get no emergency corridor (too big). They overtake on a free lane, or on the oncoming lane for any standing queue.",
                "Anything on the oncoming lane ahead of an overtaking ambulance now stops and keeps right.",
                "\"Export log\" button in the options for signed bug-report logs. The Debug page now needs the debug password.",
            ] },
            { kind: "fixed", items: [
                "Blue lights stayed on after a call or while driving home without a critical patient.",
                "Ambulances slid sideways the whole way out of a queue. They now pull out diagonally.",
                "Parked vehicles could teleport far away and reappear somewhere else. Parking is now limited to a short distance.",
                "Emergency corridor on roads with two or more lanes: cars now move far enough aside, and a green light no longer breaks it up.",
                "Ambulances hopped between lanes when overtaking a queue and could not turn from the wrong lane on wide junctions.",
                "Emergency doctor cars from a saved game were dispatched and sent home in an endless loop.",
            ] },
            { kind: "removed", items: ["Drive-through last resort and its two options. Police emergency driving no longer includes it."] },
        ],
        de: [
            { kind: "new", items: [
                "Einsatzhäufigkeit: Wenige, Ausgewogen oder Viele Kranken- und Verletztenmeldungen (etwa halb so viele, wie Vanilla, etwa doppelt so viele). Todesfälle sind nicht betroffen.",
                "Einrichtungsassistent beim ersten Spielstart, erneut über das Dashboard des EMS-Fensters.",
                "Dieser \"Was ist neu\"-Bildschirm nach jedem Update.",
                "Feuerwehrautos bekommen keine Rettungsgasse (zu groß). Sie überholen auf einer freien Spur oder bei stehender Kolonne auf der Gegenfahrbahn.",
                "Alles auf der Gegenfahrbahn vor einem überholenden RTW hält jetzt an und fährt nach rechts.",
                "Schaltfläche \"Protokoll exportieren\" in den Optionen für signierte Fehlerberichte. Die Debug-Seite braucht jetzt das Debug-Passwort.",
            ] },
            { kind: "fixed", items: [
                "Blaulicht blieb nach dem Einsatz oder auf der Heimfahrt ohne kritischen Patienten an.",
                "RTW rutschten beim Ausscheren aus der Schlange seitlich entlang. Sie fahren jetzt diagonal heraus.",
                "Parkende Fahrzeuge konnten weit wegspringen und woanders auftauchen. Das Parken ist jetzt auf kurze Distanz begrenzt.",
                "Rettungsgasse auf Straßen mit zwei oder mehr Spuren: Autos weichen jetzt weit genug aus, eine grüne Ampel löst sie nicht mehr auf.",
                "RTW sprangen beim Überholen einer Kolonne zwischen den Spuren hin und her und konnten auf breiten Kreuzungen nicht von der falschen Spur abbiegen.",
                "Notarztwagen aus einem Spielstand wurden endlos alarmiert und wieder heimgeschickt.",
            ] },
            { kind: "removed", items: ["Durchfahren als letzter Ausweg samt zwei Optionen. Polizei-Einsatzfahrt enthält es nicht mehr."] },
        ],
    },
    {
        v: "26.0.0b",
        en: [{ kind: "new", items: [
            "First public beta: ambulance depots, AMPDS call codes, emergency doctor cars, on-scene care, scene parking and emergency driving.",
        ] }],
        de: [{ kind: "new", items: [
            "Erste öffentliche Beta: Rettungswachen, AMPDS-Einsatzcodes, Notarztwagen, Versorgung vor Ort, Parken am Einsatzort und Einsatzfahrt.",
        ] }],
    },
] as Entry[]).slice(0, 3);

const TXT = {
    en: {
        logTitle: "What's new", logSub: "Latest changes in Realistic EMS", latest: "Latest", ok: "OK",
        older: "Older versions are listed on GitHub.", releases: "Releases",
        kinds: { new: "New", fixed: "Fixed", removed: "Removed" },
        bugTitle: "Found a bug?", bugSub: "Send a report straight from the game, or open an issue on GitHub.",
        bug1: "Open the Issues page and describe what happened.", bug2: "Please attach the log file:", bug3: "Turn on Debug logging in the options, then press Export log and attach that folder.",
        open: "Open GitHub Issues", close: "Close",
        send: "Send report", notePh: "Describe what happened (optional, but very helpful)", sending: "Sending…", addShots: "Add screenshots", pickTitle: "Choose screenshots",
        pickSub: `Up to ${MAX_SHOTS}, newest first. Sent smaller, about 800 px wide.`, done: "Done", cancel: "Cancel",
        noShots: "No screenshots yet. Take one in photo mode, then come back.", loading: "Loading…",
        noConsent: "To send directly, tick \"I agree to sending reports\" in Options → Realistic EMS.",
        states: { sent: "Report sent. Thank you!", failed: "Sending failed. Check your connection or use GitHub.", cancelled: "Not sent.", noconsent: "Consent missing: see Options → Realistic EMS.", sending: "Sending…" } as Record<string, string>,
    },
    de: {
        logTitle: "Was ist neu", logSub: "Neuigkeiten in Realistic EMS", latest: "Neu", ok: "OK",
        older: "Ältere Versionen findest du auf GitHub.", releases: "Releases",
        kinds: { new: "Neu", fixed: "Behoben", removed: "Entfernt" },
        bugTitle: "Fehler gefunden?", bugSub: "Sende einen Bericht direkt aus dem Spiel oder eröffne ein Issue auf GitHub.",
        bug1: "Öffne die Issues-Seite und beschreibe, was passiert ist.", bug2: "Hänge bitte die Logdatei an:", bug3: "Schalte in den Optionen Debug-Protokoll ein, klicke auf Protokoll exportieren und hänge den neuen Ordner an.",
        open: "GitHub Issues öffnen", close: "Schließen",
        send: "Bericht senden", notePh: "Beschreibe, was passiert ist (optional, aber sehr hilfreich)", sending: "Wird gesendet…", addShots: "Screenshots hinzufügen", pickTitle: "Screenshots auswählen",
        pickSub: `Bis zu ${MAX_SHOTS}, neueste zuerst. Werden verkleinert gesendet, etwa 800 px breit.`, done: "Fertig", cancel: "Abbrechen",
        noShots: "Noch keine Screenshots. Mach einen im Fotomodus und komm zurück.", loading: "Wird geladen…",
        noConsent: "Zum direkten Senden in Optionen → Realistic EMS \"Ich stimme dem Senden von Berichten zu\" anhaken.",
        states: { sent: "Bericht gesendet. Danke!", failed: "Senden fehlgeschlagen. Prüfe die Verbindung oder nutze GitHub.", cancelled: "Nicht gesendet.", noconsent: "Zustimmung fehlt: siehe Optionen → Realistic EMS.", sending: "Wird gesendet…" } as Record<string, string>,
    },
};

// ---- Bug report animation: a bug runs in, writes an issue (title, text, log file), a green tick closes the loop.
const clamp = (p: number) => Math.max(0, Math.min(1, p));
const EO = (p: number) => 1 - (1 - clamp(p)) ** 3;
const BUG_SVG = `<svg viewBox="0 -100 600 500" preserveAspectRatio="xMidYMid meet">
<rect class="ncard" x="210" y="34" width="360" height="232" rx="24" fill="#131c2b" stroke="#2a374d" stroke-width="3"/>
<circle class="o" cx="248" cy="78" r="14" fill="none" stroke="#4ade80" stroke-width="5" transform="rotate(-90 248 78)"/><circle class="od" cx="248" cy="78" r="4" fill="#4ade80"/>
<path class="l l1" d="M278 78H520" stroke="#e8eef7" stroke-width="10" stroke-linecap="round" fill="none"/>
<path class="l l2" d="M238 128H540" stroke="#3a465c" stroke-width="8" stroke-linecap="round" fill="none"/>
<path class="l l3" d="M238 156H500" stroke="#3a465c" stroke-width="8" stroke-linecap="round" fill="none"/>
<path class="l l4" d="M238 184H460" stroke="#3a465c" stroke-width="8" stroke-linecap="round" fill="none"/>
<rect class="lchip" x="238" y="212" width="210" height="34" rx="17" fill="#182131" stroke="#3ea6ff" stroke-width="2"/>
<text class="lchip" x="343" y="235" text-anchor="middle" font-size="16" fill="#8fa0b8">RealisticEMS.log</text>
<circle class="ok" cx="530" cy="228" r="22" fill="none" stroke="#4ade80" stroke-width="5" stroke-linecap="round" transform="rotate(-90 530 228)"/>
<path class="tick" d="M519 228l8 8 15-17" fill="none" stroke="#4ade80" stroke-width="5" stroke-linecap="round" stroke-linejoin="round"/>
<g class="bug">
<g class="lg"><path d="M-14 -14L-8 -34" /><path d="M0 -14L6 -34" /><path d="M14 -14L20 -34" /><path d="M-14 14L-8 34" /><path d="M0 14L6 34" /><path d="M14 14L20 34" /></g>
<path d="M36 -6L54 -22M36 6L54 22" stroke="#7a1f1f" stroke-width="4" stroke-linecap="round" fill="none"/>
<ellipse rx="30" ry="22" fill="#ff5d5d"/><circle cx="34" r="12" fill="#c43b3b"/>
<circle cx="-8" cy="-8" r="5" fill="#8f2323"/><circle cx="6" cy="6" r="5" fill="#8f2323"/><circle cx="-14" cy="8" r="4" fill="#8f2323"/>
<circle cx="39" cy="-5" r="2.6" fill="#fff"/><circle cx="39" cy="5" r="2.6" fill="#fff"/>
</g></svg>`;

function mountBug(root: HTMLElement) {
    root.innerHTML = BUG_SVG;
    const q = (s: string) => root.querySelector(s) as SVGElement;
    const lines: [SVGElement, number, number][] = [[q(".l1"), 242, 1.9], [q(".l2"), 302, 2.4], [q(".l3"), 262, 2.8], [q(".l4"), 222, 3.2]];
    const legs = Array.from(root.querySelectorAll(".lg path")) as SVGElement[];
    legs.forEach(l => { l.setAttribute("stroke", "#7a1f1f"); l.setAttribute("stroke-width", "5"); l.setAttribute("stroke-linecap", "round"); l.setAttribute("fill", "none"); });
    const draw = (el: SVGElement, len: number, p: number) => {
        el.setAttribute("stroke-dasharray", `${p * len} ${len}`);
        el.setAttribute("opacity", p > 0 ? "1" : "0");
    };
    const card = q(".ncard"), bug = q(".bug"), o = q(".o"), od = q(".od"), ok = q(".ok"), tick = q(".tick");
    const chips = Array.from(root.querySelectorAll(".lchip"));
    const t0 = performance.now();
    let raf = 0, settled = false;
    const frame = () => {
        const t = (performance.now() - t0) / 1000;
        const walking = t < 1.5;
        const x = -60 + 170 * EO((t - 0.1) / 1.4);
        const y = 150 - (t > 1.6 ? Math.abs(Math.sin((t - 1.6) * 2.2)) * 8 : Math.sin(t * 14) * 2);
        bug.setAttribute("transform", `translate(${x.toFixed(1)} ${y.toFixed(1)})`);
        legs.forEach((l, i) => l.setAttribute("transform", `translate(${(Math.sin(t * (walking ? 20 : 4) + i * 1.6) * (walking ? 4 : 1.2)).toFixed(2)} 0)`));
        if (!settled) { // everything but the idle bug reaches its end state by 5.15 s; one pass past that, then idle
            settled = t >= 5.2;
            card.setAttribute("opacity", String(clamp(t / 0.4)));
            draw(o, 88, clamp((t - 1.5) / 0.5));
            od.setAttribute("opacity", t > 1.9 ? "1" : "0");
            lines.forEach(([el, len, at]) => draw(el, len, clamp((t - at) / 0.5)));
            chips.forEach(c => c.setAttribute("opacity", String(clamp((t - 3.7) / 0.4))));
            draw(ok, 138, clamp((t - 4.3) / 0.5));
            draw(tick, 40, clamp((t - 4.8) / 0.35));
        }
        raf = requestAnimationFrame(frame);
    };
    frame();
    return () => { cancelAnimationFrame(raf); root.innerHTML = ""; };
}

const BugAnim = () => {
    const ref = useRef<HTMLDivElement>(null);
    useEffect(() => (ref.current ? mountBug(ref.current) : undefined), []);
    return <div className="bugstage" ref={ref} />;
};

// M3 full-screen dialog inside the card: thumbnails 3 per row, tap to toggle (max MAX_SHOTS), check badge on picked ones.
const ShotPicker = ({ T, initial, onDone, onCancel }: { T: typeof TXT.en; initial: string[]; onDone: (p: string[]) => void; onCancel: () => void }) => {
    const shots: Shot[] = JSON.parse(useValue(shots$) || "[]");
    const [draft, setDraft] = useState<string[]>(initial);
    const toggle = (n: string) => setDraft(d => d.includes(n) ? d.filter(x => x !== n) : d.length < MAX_SHOTS ? [...d, n] : d);
    return (
        <div className="sp-picker">
            <div className="sp-head">
                <div>
                    <h2>{T.pickTitle}</h2>
                    <p className="sub">{T.pickSub}</p>
                </div>
                <span className="sp-count">{draft.length}/{MAX_SHOTS}</span>
            </div>
            <div className="sp-grid">
                {shots.length === 0 && <div className="sp-empty">{T.noShots}</div>}
                {shots.map(s => {
                    const on = draft.includes(s.name);
                    const full = !on && draft.length >= MAX_SHOTS;
                    return (
                        <button key={s.name} className={`sp-shot${on ? " sel" : ""}${full ? " full" : ""}`} onClick={() => toggle(s.name)}>
                            <div className="sp-img">
                                {s.url ? <img src={s.url} /> : <span className="sp-load">{T.loading}</span>}
                                {on && <i className="sp-badge">{draft.indexOf(s.name) + 1}</i>}
                            </div>
                            <span className="sp-time">{s.time}</span>
                        </button>
                    );
                })}
            </div>
            <div className="nav">
                <button id="back" onClick={onCancel}>{T.cancel}</button>
                <button className="go" onClick={() => onDone(draft)}>{T.done}</button>
            </div>
        </div>
    );
};

export const EmsNews = () => {
    const open = useValue(news$);
    const bug = useValue(newsBug$);
    const de = useLocalization().translate("RealisticEMS.Lang") === "de";
    const [page, setPage] = useState(0);
    const [picking, setPicking] = useState(false);
    const [picked, setPicked] = useState<string[]>([]);
    const [note, setNote] = useState("");
    let dark = false; // follows the main panel's dark-mode toggle
    try { dark = localStorage.getItem("realisticEMS.dark") === "1"; } catch { /* ignore */ }
    const canSend = useValue(canSend$);
    const reportState = useValue(reportState$);
    const shots: Shot[] = JSON.parse(useValue(shots$) || "[]");
    useEffect(() => { if (open) { setPage(bug ? 1 : 0); setPicking(false); } }, [open]);
    useEffect(() => { if (open && page === 1) trigger("realisticEMS", "listShots"); }, [open, page]); // refreshes consent + list
    useEffect(() => { if (reportState === "sent") { setPicked([]); setNote(""); } }, [reportState]);
    if (!open) return null;
    const T = de ? TXT.de : TXT.en;
    const close = () => trigger("realisticEMS", "closeNews");
    return (
        <div className={"ems-intro ems-news" + (dark ? " dark" : "")}>
            <div className="card">
                <div className="top welcome">
                    <div className="head">
                        <h2>{page === 0 ? T.logTitle : T.bugTitle}</h2>
                        <p className="sub">{page === 0 ? T.logSub : T.bugSub}</p>
                    </div>
                </div>
                {page === 0 ? (
                    <div className="nbody">
                        {LOG.map((e, n) => (
                            <div className="entry" key={e.v}>
                                <div className="ver">{e.v}{n === 0 && <span className="tagnew">{T.latest}</span>}</div>
                                {(de ? e.de : e.en).map(s => (
                                    <div key={s.kind}>
                                        <div className={"sec " + s.kind}>{T.kinds[s.kind]}</div>
                                        {s.items.map(t => <div className="li" key={t}><i /><span>{t}</span></div>)}
                                    </div>
                                ))}
                            </div>
                        ))}
                        <div className="older">
                            <span>{T.older}</span>
                            <div style={{ display: "flex", flexDirection: "row" }}>
                                <button className="chip" onClick={() => trigger("realisticEMS", "openReleases")}>{T.releases}</button>
                                <button className="chip" style={{ marginLeft: "8rem" }} onClick={() => trigger("realisticEMS", "openDiscord")}>Discord</button>
                            </div>
                        </div>
                    </div>
                ) : (
                    <>
                        <BugAnim />
                        <div className="bugtext">
                            <div>{T.bug1}</div>
                            <div>{T.bug2}</div>
                            <div className="file">Logs/RealisticEMS.log</div>
                            <div>{T.bug3}</div>
                            <div className="url">github.com/BrickCraftLP/Realistic-EMS-CS2/issues</div>
                        </div>
                        <div className="sp-strip">
                            {picked.map(n => {
                                const s = shots.find(x => x.name === n);
                                return (
                                    <button key={n} className="sp-mini" title={n} onClick={() => setPicked(picked.filter(x => x !== n))}>
                                        {s && s.url ? <img src={s.url} /> : null}
                                        <i className="sp-x">×</i>
                                    </button>
                                );
                            })}
                            <button className="sp-add" disabled={!canSend} onClick={() => setPicking(true)}>
                                <span className="sp-plus">+</span>{T.addShots}
                            </button>
                        </div>
                        <textarea className="bugnote" value={note} maxLength={1500} placeholder={T.notePh}
                            onChange={e => setNote(e.target.value)} />
                        <div className={`sp-hint${reportState === "failed" || reportState === "noconsent" ? " err" : ""}`}>
                            {!canSend ? T.noConsent : T.states[reportState] || ""}
                        </div>
                    </>
                )}
                <div className="nav">
                    {page === 0
                        ? <button className="go" onClick={() => setPage(1)}>{T.ok}</button>
                        : <>
                            <button className="go" disabled={!canSend || reportState === "sending"}
                                onClick={() => trigger("realisticEMS", "sendReport", picked.join("|") + String.fromCharCode(10) + note)}>
                                {reportState === "sending" ? T.sending : T.send}
                            </button>
                            <button className="ghost" onClick={() => trigger("realisticEMS", "openIssues")}>GitHub</button>
                            <button className="ghost" onClick={close}>{T.close}</button>
                        </>}
                </div>
                {picking && <ShotPicker T={T} initial={picked}
                    onDone={p => { setPicked(p); setPicking(false); }} onCancel={() => setPicking(false)} />}
                <div className="dots"><i className="on" /><i className={page === 1 ? "on" : ""} /></div>
            </div>
        </div>
    );
};
