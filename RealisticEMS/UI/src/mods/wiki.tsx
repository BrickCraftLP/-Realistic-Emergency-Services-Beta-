// Wiki app: renders UI/prototype/wiki/wiki.json (how to write it: prototype/wiki/WIKI-GUIDE.md). Left = search + article list, right = article.
import { ReactNode, useMemo, useState } from "react";
import { Scrollable } from "cs2/ui";
import styles from "./wiki.module.scss";
import WIKI from "../../prototype/wiki/wiki.json";
import { Lang, useLang } from "./i18n";
import { Ic } from "./home";

type LT = string | { en: string; de?: string; fr?: string; es?: string };
type Block = { type: string; text?: LT; items?: LT[]; headers?: LT[]; rows?: LT[][]; ordered?: boolean; variant?: string };
interface Article { id: string; category: string; title: LT; summary: LT; group?: LT; tags?: string[]; related?: string[]; settings?: string[]; blocks: Block[]; }
interface Doc { categories: { id: string; color: string; title: LT }[]; settings?: Record<string, LT>; articles: Article[]; }
const DOC = WIKI as unknown as Doc;

const UI = {
    en: { search: "Search the wiki", none: "Nothing found for", pick: "Pick an article", rel: "Related", set: "Settings", go: "Open in settings" },
    de: { search: "Wiki durchsuchen", none: "Nichts gefunden für", pick: "Artikel wählen", rel: "Siehe auch", set: "Einstellungen", go: "In den Einstellungen öffnen" },
    fr: { search: "Rechercher dans le wiki", none: "Aucun résultat pour", pick: "Choisissez un article", rel: "Voir aussi", set: "Réglages", go: "Ouvrir dans les réglages" },
    es: { search: "Buscar en la wiki", none: "Sin resultados para", pick: "Elige un artículo", rel: "Relacionado", set: "Ajustes", go: "Abrir en los ajustes" },
};
const byId = new Map(DOC.articles.map(a => [a.id, a]));
const tx = (v: LT | undefined, l: Lang) => (v == null ? "" : typeof v === "string" ? v : v[l === "ru" ? "en" : l] ?? v.en ?? "");

/** Inline markup: [[article-id]] link, **bold**, *italic*, `code`. */
/** Inline markup ([[link]], **bold**, *italic*, `code`) as a wrapping row of words: in the game UI, text next to an inline element
 *  breaks onto its own line, so every word is its own box and words without a space between them (link + ".") stay glued. */
const inline = (v: LT | undefined, l: Lang, go: (id: string) => void): ReactNode => {
    const words: ReactNode[][] = []; let glue = false;
    tx(v, l).split(/(\[\[[\w-]+\]\]|\*\*.+?\*\*|\*.+?\*|`.+?`)/g).forEach((p, i) => {
        if (!p) return;
        let text = p, wrap = (w: string, k: string): ReactNode => <span key={k}>{w}</span>;
        if (p.startsWith("[[")) { const a = byId.get(p.slice(2, -2)); text = a ? tx(a.title, l) : p.slice(2, -2); if (a) wrap = (w, k) => <a key={k} onClick={() => go(a.id)}>{w}</a>; }
        else if (p.startsWith("**")) { text = p.slice(2, -2); wrap = (w, k) => <b key={k}>{w}</b>; }
        else if (p.startsWith("*") && p.length > 2) { text = p.slice(1, -1); wrap = (w, k) => <i key={k}>{w}</i>; }
        else if (p.startsWith("`")) { text = p.slice(1, -1); wrap = (w, k) => <code key={k}>{w}</code>; }
        text.split(/(\s+)/).forEach((w, j) => {
            if (!w) return;
            if (/^\s+$/.test(w)) { glue = false; return; }
            const el = wrap(w, `${i}.${j}`);
            if (glue && words.length) words[words.length - 1].push(el); else words.push([el]);
            glue = true;
        });
    });
    return <span className={styles.flow}>{words.map((g, k) => <span key={k} className={styles.word}>{g}</span>)}</span>;
};

const flat = (a: Article, l: Lang) => [tx(a.title, l), tx(a.summary, l), (a.tags ?? []).join(" "), ...(a.settings ?? []).map(k => tx(DOC.settings?.[k], l)),
    ...a.blocks.map(b => [b.text, ...(b.items ?? []), ...(b.headers ?? []), ...(b.rows ?? []).flat()].map(x => tx(x, l)).join(" "))].join(" ").toLowerCase();

const Rows = ({ b, l, go }: { b: Block; l: Lang; go: (id: string) => void }) => {
    const i = (v: LT | undefined) => inline(v, l, go);
    if (b.type === "p") return <div className={styles.row}><div>{i(b.text)}</div></div>;
    if (b.type === "list" || b.type === "steps") return <>{b.items!.map((x, k) => <div key={k} className={styles.row}>{b.ordered || b.type === "steps" ? <span className={styles.num}>{k + 1}</span> : <span className={styles.bullet} />}<div>{i(x)}</div></div>)}</>;
    if (b.type === "callout") return <div className={`${styles.row} ${styles.callout} ${styles[b.variant ?? "info"]}`}><Ic id={b.variant === "warn" ? "Fire" : "Pin"} size={22} /><div>{i(b.text)}</div></div>;
    if (b.type === "table") {
        const n = b.headers!.length, cell = (v: LT, k: number) => <div key={k} style={{ width: `${100 / n}%` }}>{i(v)}</div>;
        return <><div className={`${styles.row} ${styles.th}`}>{b.headers!.map(cell)}</div>{b.rows!.map((r, k) => <div key={k} className={`${styles.row} ${styles.tr}`}>{r.map(cell)}</div>)}</>;
    }
    return null;
};
/** A heading starts a new labelled section; the rows after it share one rounded group. */
const Body = ({ blocks, l, go }: { blocks: Block[]; l: Lang; go: (id: string) => void }) => {
    const out: ReactNode[] = []; let cur: ReactNode[] | null = null;
    blocks.forEach((b, k) => {
        if (b.type === "h") { cur = null; out.push(<div key={k} className={styles.label}>{inline(b.text, l, go)}</div>); return; }
        if (!cur) { cur = []; out.push(<div key={k} className={styles.sec}>{cur}</div>); }
        cur.push(<Rows key={k} b={b} l={l} go={go} />);
    });
    return <>{out}</>;
};

/** dock search: articles whose text contains every word, and settings (by their wiki name) containing the text */
const flatCache = new Map<string, string>();
export const searchWiki = (q: string, l: Lang) => {
    const words = q.toLowerCase().split(/\s+/).filter(Boolean);
    return DOC.articles.filter(a => { const k = `${l}:${a.id}`; if (!flatCache.has(k)) flatCache.set(k, flat(a, l)); return words.every(w => flatCache.get(k)!.includes(w)); }).map(a => ({ id: a.id, title: tx(a.title, l), sub: tx(a.summary, l) }));
};
export const searchSettings = (q: string, l: Lang) => Object.entries(DOC.settings ?? {}).map(([name, v]) => ({ name, title: tx(v, l) })).filter(x => x.title.toLowerCase().includes(q.toLowerCase()));
/** articles that explain a setting (its Wiki buttons in the settings page) */
export const wikiFor = (name: string, l: Lang) => DOC.articles.filter(a => a.settings?.includes(name)).map(a => ({ id: a.id, title: tx(a.title, l) }));
export const WikiPage = ({ onSetting, start }: { onSetting: (name: string) => void; start?: string }) => {
    const l = useLang(), u = UI[l === "ru" ? "en" : l], [q, setQ] = useState(""), [art, setArt] = useState<string | null>(start ?? null);
    const query = q.trim().toLowerCase();
    const flats = useMemo(() => new Map(DOC.articles.map(a => [a.id, flat(a, l)])), [l]);
    const items = query ? DOC.articles.filter(a => query.split(/\s+/).every(w => flats.get(a.id)!.includes(w))) : DOC.articles;
    const cur = byId.get(items.some(a => a.id === art) ? art! : items[0]?.id ?? ""), groups = new Map<string, Article[]>(); // one section per category (or article group), in category order
    DOC.categories.forEach(c => items.filter(a => a.category === c.id).forEach(a => { const k = tx(a.group, l) || tx(c.title, l); groups.set(k, [...(groups.get(k) ?? []), a]); }));
    const go = (id: string) => { setArt(id); setQ(""); };
    const rel = (cur?.related ?? []).map(r => byId.get(r)).filter((a): a is Article => !!a), sets = (cur?.settings ?? []).filter(k => DOC.settings?.[k]);
    return (
        <div className={styles.wiki} data-tour="page-Wiki">
            <div className={styles.left}>
                <label className={styles.search}><Ic id="Search" size={24} /><input value={q} placeholder={u.search} onChange={e => setQ(e.target.value)} onKeyDown={e => e.stopPropagation()} /></label>
                <Scrollable className={styles.list} vertical>
                    {items.length === 0 ? <div className={styles.empty}>{u.none} “{q.trim()}”</div> : [...groups].map(([k, g]) => (
                        <div key={k}><div className={styles.ghead}>{k}</div>
                            {g.map(a => <button key={a.id} className={`${styles.item} ${a.id === cur?.id ? styles.on : ""}`} onClick={() => setArt(a.id)}>
                                <span className={styles.ic} style={{ backgroundColor: DOC.categories.find(c => c.id === a.category)?.color }}>{tx(a.title, l).charAt(0).toUpperCase()}</span>
                                <div className={styles.itext}><b>{tx(a.title, l)}</b><small>{tx(a.summary, l)}</small></div></button>)}</div>))}
                </Scrollable>
            </div>
            <Scrollable key={cur?.id} className={styles.doc} vertical>
                {cur ? <div className={styles.docIn}>
                    <h2>{tx(cur.title, l)}</h2><div className={styles.sum}>{tx(cur.summary, l)}</div>
                    <Body blocks={cur.blocks} l={l} go={go} />
                    {sets.length > 0 && <><div className={styles.label}>{u.set}</div><div className={styles.sec}>{sets.map(k => <button key={k} className={`${styles.row} ${styles.btn}`} onClick={() => onSetting(k)}><span><b>{tx(DOC.settings![k], l)}</b><small>{u.go}</small></span><Ic id="Cog" size={22} /></button>)}</div></>}
                    {rel.length > 0 && <><div className={styles.label}>{u.rel}</div><div className={styles.sec}>{rel.map(a => <button key={a.id} className={`${styles.row} ${styles.btn}`} onClick={() => go(a.id)}><span><b>{tx(a.title, l)}</b><small>{tx(a.summary, l)}</small></span></button>)}</div></>}
                </div> : <div className={styles.empty}>{u.pick}</div>}
            </Scrollable>
        </div>
    );
};
