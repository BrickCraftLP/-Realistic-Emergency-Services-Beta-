// Run: node --experimental-strip-types checks/ground-outline.check.mjs
import { outlines } from "../src/mods/ground-outline.ts";

const grid = (rows) => rows.join("");
const eq = (a, b, what) => { if (a !== b) throw new Error(`${what}: ${a} !== ${b}`); };

// One cell: one diamond loop of 4 edge midpoints around its centre (0.5, 0.5) when unsmoothed.
const one = outlines(grid(["1"]), 1, "1", 0);
eq(one.length, 1, "single cell loops"); eq(one[0].length, 8, "single cell points");
// Lake with an island: outer loop + hole loop.
eq(outlines(grid(["111", "101", "111"]), 3, "1", 0).length, 2, "ring loops");
// Two separate blobs, other class ignored.
eq(outlines(grid(["1022", "0000", "0001", "0000"]), 4, "1").length, 2, "blob count");
// Smoothing keeps loops closed and quadruples points per 2 passes.
eq(outlines(grid(["1"]), 1, "1", 2)[0].length, 8 * 4, "smoothed points");
console.log("ground-outline ok");

