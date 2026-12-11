// Android-style heads-up notification shown when a module fails (Guard.Critical -> binding realisticEMS.crash = module name).
// Slides in from the top; swipe it sideways or press Dismiss to hide it. "Share logs" opens Options on the "Errors & logs" tab.
// Once per module and session (Guard). Gameface: flexbox with margins, no CSS variables.
import { useEffect, useRef, useState } from "react";
import { store } from "./store";
import { bindValue, trigger, useValue } from "cs2/api";
import { pick, useLang } from "./i18n";
import "./crash.scss";

const crash$ = bindValue<string>("realisticEMS", "crash", "");
const PAGE = "RealisticEMS.RealisticEMS.Setting"; // ModSetting.id: assembly.namespace.class
const LOGS_TAB = PAGE + ".Logs"; // Setting.Logs
const OPTIONS_SCREEN = 14; // GameScreenUISystem.GameScreen.Options
const OUT_MS = 280; // matches the .ec-card transition
const SWIPE = 120; // px: release past this to dismiss

const TXT = {
    en: { now: "now", title: "Something went wrong", share: "Share logs", dismiss: "Dismiss",
        body: (m: string) => `The ${m} module crashed. It restarts on its own, but sharing the log helps fix it for good.` },
    de: { now: "jetzt", title: "Etwas ist schiefgelaufen", share: "Protokoll senden", dismiss: "Ausblenden",
        body: (m: string) => `Das Modul ${m} ist abgestürzt. Es startet von selbst neu, aber mit dem Protokoll lässt sich der Fehler dauerhaft beheben.` },
    fr: { now: "maintenant", title: "Un problème est survenu", share: "Partager le journal", dismiss: "Ignorer",
        body: (m: string) => `Le module ${m} a planté. Il redémarre tout seul, mais partager le journal aide à le corriger pour de bon.` },
    es: { now: "ahora", title: "Algo ha fallado", share: "Compartir registro", dismiss: "Descartar",
        body: (m: string) => `El módulo ${m} ha fallado. Se reinicia solo, pero compartir el registro ayuda a corregirlo del todo.` },
};

// "ResponderDispatch" -> "Responder Dispatch"
const nice = (m: string) => m.replace(/([a-z0-9])([A-Z])/g, "$1 $2");

const openLogSettings = () => {
    trigger("options", "selectPage", PAGE, LOGS_TAB, false);
    trigger("game", "setActiveScreen", OPTIONS_SCREEN);
    setTimeout(() => trigger("options", "selectPage", PAGE, LOGS_TAB, false), 150); // in case opening reset the page
};

// Text button with a Material ripple from the press point.
const Action = ({ primary, label, onClick }: { primary?: boolean; label: string; onClick: () => void }) => {
    const [ripple, setRipple] = useState<{ x: number; y: number; k: number } | null>(null);
    return (
        <button className={"ec-act" + (primary ? " primary" : "")}
            onMouseDown={e => {
                e.stopPropagation(); // not a swipe
                const r = (e.currentTarget as HTMLElement).getBoundingClientRect();
                setRipple({ x: e.clientX - r.left, y: e.clientY - r.top, k: (ripple?.k ?? 0) + 1 });
            }}
            onClick={onClick}>
            {ripple && <span key={ripple.k} className="ec-ripple" style={{ left: ripple.x + "px", top: ripple.y + "px" }} />}
            <span className="ec-label">{label}</span>
        </button>
    );
};

export const EmsCrash = () => {
    const module = useValue(crash$);
    const lang = useLang();
    const [leave, setLeave] = useState<"" | "up" | "left" | "right">("");
    const [dx, setDx] = useState(0);
    const drag = useRef<{ x: number; dx: number } | null>(null);

    useEffect(() => { setLeave(""); setDx(0); }, [module]); // a new module re-enters (keyed below)

    const close = (how: "up" | "left" | "right", then?: () => void) => {
        if (leave) return;
        setLeave(how);
        setTimeout(() => { trigger("realisticEMS", "dismissCrash"); then?.(); }, OUT_MS);
    };

    useEffect(() => {
        const move = (e: MouseEvent) => { if (drag.current) { drag.current.dx = e.clientX - drag.current.x; setDx(drag.current.dx); } };
        const up = () => {
            const d = drag.current;
            drag.current = null;
            if (!d) return;
            if (Math.abs(d.dx) > SWIPE) close(d.dx > 0 ? "right" : "left");
            else setDx(0); // springs back through the transition
        };
        window.addEventListener("mousemove", move);
        window.addEventListener("mouseup", up);
        return () => { window.removeEventListener("mousemove", move); window.removeEventListener("mouseup", up); };
    }, [leave]);

    if (!module) return null;
    const T = pick(lang, TXT);
    let dark = false; // follows the main panel's dark-mode toggle
    try { dark = store.getItem("realisticEMS.dark") === "1"; } catch { /* ignore */ }

    const dragging = drag.current != null;
    const style = leave === "" ? {
        transform: `translateX(${dx}px)`,
        opacity: Math.max(0.2, 1 - Math.abs(dx) / 400),
        transition: dragging ? "none" : undefined,
    } : undefined;

    return (
        <div className={"ems-crash" + (dark ? " dark" : "")}>
            {/* outer: swipe and exit (inline transform); inner: enter animation, which would override an inline transform */}
            <div key={module} className={"ec-swipe" + (leave ? " out-" + leave : "")} style={style}
                onMouseDown={e => { if (!leave) drag.current = { x: e.clientX, dx: 0 }; }}>
            <div className="ec-card">
                <div className="ec-head">
                    <div className="ec-icon"><div className="ec-pulse" /><span>!</span></div>
                    <span className="ec-app">Realistic Emergency Services</span>
                    <span className="ec-dot">•</span>
                    <span className="ec-time">{T.now}</span>
                </div>
                <div className="ec-title">{T.title}</div>
                <div className="ec-body">{T.body(nice(module))}</div>
                <div className="ec-bar"><div className="ec-bar-run" /></div>
                <div className="ec-actions">
                    <Action primary label={T.share} onClick={() => close("up", openLogSettings)} />
                    <Action label={T.dismiss} onClick={() => close("up")} />
                </div>
            </div>
            </div>
        </div>
    );
};
