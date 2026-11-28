// Smooth outlines for the coarse ground grid (one char per cell, row-major): marching squares over the cell
// centres traces closed loops, then Chaikin corner cutting rounds the staircase into Google-Maps-like curves.
// Loops are in grid units (cell centre of cell (x, z) = x + 0.5, z + 0.5); fill them with "evenodd" so lakes keep their islands.

// Segments per marching-squares case (TL*8 + TR*4 + BR*2 + BL); edges 0 top, 1 right, 2 bottom, 3 left.
const CASES: number[][] = [[], [3, 2], [2, 1], [3, 1], [0, 1], [3, 0, 2, 1], [0, 2], [3, 0], [3, 0], [0, 2], [0, 1, 3, 2], [0, 1], [3, 1], [2, 1], [3, 2], []];

export const outlines = (g: string, n: number, cls: string, smooth = 2): number[][] => {
    if (g.length !== n * n) return [];
    const on = (x: number, z: number) => x >= 0 && z >= 0 && x < n && z < n && g[z * n + x] === cls;
    const m = n + 2; // corners -1..n, so every loop closes inside the padded border
    // Edge key: horizontal edge right of corner (x, z) = even, vertical edge below it = odd.
    const key = (x: number, z: number, e: number) =>
        e === 0 ? ((z + 1) * m + x + 1) * 2 : e === 2 ? ((z + 2) * m + x + 1) * 2 : e === 3 ? ((z + 1) * m + x + 1) * 2 + 1 : ((z + 1) * m + x + 2) * 2 + 1;
    const point = (k: number): [number, number] => {
        const c = k >> 1, x = (c % m) - 1, z = Math.floor(c / m) - 1;
        return k & 1 ? [x + 0.5, z + 1] : [x + 1, z + 0.5];
    };
    const links = new Map<number, number[]>();
    const link = (a: number, b: number) => { (links.get(a) ?? links.set(a, []).get(a)!).push(b); (links.get(b) ?? links.set(b, []).get(b)!).push(a); };
    for (let z = -1; z < n; z++)
        for (let x = -1; x < n; x++) {
            const seg = CASES[(on(x, z) ? 8 : 0) | (on(x + 1, z) ? 4 : 0) | (on(x + 1, z + 1) ? 2 : 0) | (on(x, z + 1) ? 1 : 0)];
            for (let s = 0; s < seg.length; s += 2) link(key(x, z, seg[s]), key(x, z, seg[s + 1]));
        }
    const loops: number[][] = [];
    for (const start of links.keys()) { // entries consumed by an earlier walk are skipped by Map iteration
        let pts: [number, number][] = [], prev = -1, k = start;
        while (links.has(k)) { // each edge point has exactly two neighbours; consume as we walk
            const nb = links.get(k)!;
            links.delete(k);
            pts.push(point(k));
            const next = nb[0] !== prev || nb.length < 2 ? nb[0] : nb[1];
            prev = k; k = next;
        }
        for (let i = 0; i < smooth; i++)
            pts = pts.flatMap((p, j) => { const q = pts[(j + 1) % pts.length]; return [[p[0] * 0.75 + q[0] * 0.25, p[1] * 0.75 + q[1] * 0.25], [p[0] * 0.25 + q[0] * 0.75, p[1] * 0.25 + q[1] * 0.75]] as [number, number][]; });
        loops.push(pts.flat());
    }
    return loops;
};
