// Best hospital type for every hospital of the city ("All hospitals" window of the Wards page). Pure, so checks/ward-suggest.check.mjs can run it.
export interface SuggestHosp { id: number; beds: number; x: number; z: number; }

// share of the city's beds per hospital type, index = PRESETS in wards.tsx: general, trauma, internal, maternity, children
// ponytail: fixed shares from the ward demand table; use the city's own call mix if the suggestions feel off
const SHARE = [.5, .15, .2, .05, .1];
const NEAR = 3000; // m: a specialised hospital needs a general one this close (the detour ambulances accept, see Wards.cs)

/** Largest hospitals first. General unless a general hospital is near and the city lacks at least half a hospital of a special type. */
export function suggestTypes(hospitals: SuggestHosp[], available: (type: number) => boolean): Record<number, number> {
    const out: Record<number, number> = {}, have = SHARE.map(() => 0), general: SuggestHosp[] = [];
    const total = hospitals.reduce((n, h) => n + h.beds, 0);
    for (const h of [...hospitals].sort((a, b) => b.beds - a.beds || a.id - b.id)) {
        let best = 0;
        if (general.some(g => Math.hypot(g.x - h.x, g.z - h.z) <= NEAR)) {
            const lack = (i: number) => SHARE[i] * total - have[i];
            for (let i = 1; i < SHARE.length; i++) if (available(i) && lack(i) >= h.beds / 2 && lack(i) > lack(best)) best = i;
        }
        out[h.id] = best; have[best] += h.beds; if (best === 0) general.push(h);
    }
    return out;
}
