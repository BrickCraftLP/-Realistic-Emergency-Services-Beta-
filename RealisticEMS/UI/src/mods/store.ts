// Drop-in for localStorage: the game does not keep localStorage between restarts, so the values live in
// Setting.UiStore (one JSON object, saved by the mod). Reads are synchronous from the copy below.
import { bindValue, trigger } from "cs2/api";

const store$ = bindValue<string>("realisticEMS", "uiStore", "{}");
let data: Record<string, string> = {};
const load = (json: string) => { try { data = JSON.parse(json || "{}") ?? {}; } catch { data = {}; } };
load(store$.value);
store$.subscribe(load);
const save = () => trigger("realisticEMS", "setUiStore", JSON.stringify(data));

export const store = {
    getItem: (k: string): string | null => data[k] ?? null,
    setItem: (k: string, v: string) => { if (data[k] === v) return; data[k] = v; save(); },
    removeItem: (k: string) => { if (!(k in data)) return; delete data[k]; save(); },
};
