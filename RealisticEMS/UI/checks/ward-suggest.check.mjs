// Run: node --experimental-strip-types checks/ward-suggest.check.mjs
import { suggestTypes } from "../src/mods/ward-suggest.ts";

const city = (n, gap = 100, beds = 60) => Array.from({ length: n }, (_, i) => ({ id: i + 1, beds, x: i * gap, z: 0 }));
const eq = (a, b, what) => { if (JSON.stringify(a) !== JSON.stringify(b)) throw new Error(`${what}: ${JSON.stringify(a)} !== ${JSON.stringify(b)}`); };
const all = () => true, types = r => Object.values(r);

eq(suggestTypes([], all), {}, "no hospitals");
eq(types(suggestTypes(city(1), all)), [0], "a single hospital is general");
eq(types(suggestTypes(city(2), all)), [0, 0], "two hospitals stay general");
eq(types(suggestTypes(city(8, 5000), all)), Array(8).fill(0), "far apart: all general");
const big = types(suggestTypes(city(20), all));
eq([0, 1, 2, 3, 4].map(t => big.filter(x => x === t).length), [10, 3, 4, 1, 2], "20 hospitals follow the shares");
if (types(suggestTypes(city(20), t => t !== 1 && t !== 2)).some(t => t === 1 || t === 2)) throw new Error("locked types suggested");
eq(suggestTypes([{ id: 1, beds: 20, x: 0, z: 0 }, { id: 2, beds: 200, x: 0, z: 0 }], all)[2], 0, "largest is general");
console.log("ward-suggest ok");
