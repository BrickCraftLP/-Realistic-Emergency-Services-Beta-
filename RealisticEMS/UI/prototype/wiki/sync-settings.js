// Embeds the option texts of Setting.cs (de/en) plus Data/lang/fr.json and es.json into dashboard-preview/index.html (const SXT).
// Run from anywhere: node wiki/sync-settings.js
const fs = require("fs"), p = require("path"), R = p.join(__dirname, "..", "..", "..");
const cs = fs.readFileSync(p.join(R, "Setting.cs"), "utf8"), fr = JSON.parse(fs.readFileSync(p.join(R, "Data/lang/fr.json"), "utf8")), es = JSON.parse(fs.readFileSync(p.join(R, "Data/lang/es.json"), "utf8"));
const lit = '"(?:[^"\\\\]|\\\\.)*"', expr = `${lit}(?:\\s*\\+\\s*${lit})*`, miss = [];
const val = e => [...e.matchAll(new RegExp(lit, "g"))].map(m => JSON.parse(m[0])).join("");
const T4 = (de, en, what) => { const o = { en, de, fr: fr[en], es: es[en] }; for (const l of ["fr", "es"]) if (!o[l]) { miss.push(l + " " + what); o[l] = en; } return o; };
const rows = {}, words = {};
for (const m of cs.matchAll(new RegExp(`Opt\\(nameof\\(Setting\\.(\\w+)\\),\\s*(${expr}),\\s*(${expr}),\\s*(${expr}),\\s*(${expr})\\)`, "g")))
  rows[m[1]] = { l: T4(val(m[2]), val(m[3]), m[1] + " label"), d: T4(val(m[4]), val(m[5]), m[1] + " description") };
for (const m of cs.matchAll(new RegExp(`(?:Tab|Group)\\([\\w.]+,\\s*(${lit}),\\s*(${lit})\\)|\\bT\\((${lit}),\\s*(${lit})\\)`, "g"))) {
  const de = JSON.parse(m[1] || m[3]), en = JSON.parse(m[2] || m[4]); words[en] = T4(de, en, "word " + en);
}
const f = p.join(R, "..", "dashboard-preview", "index.html"), h = fs.readFileSync(f, "utf8");
const json = JSON.stringify({ rows, words }).replace(/<\//g, "<\\/");
if (!/\/\*SXT\*\/[\s\S]*?\/\*END-SXT\*\//.test(h)) throw new Error("markers missing in dashboard-preview/index.html");
fs.writeFileSync(f, h.replace(/\/\*SXT\*\/[\s\S]*?\/\*END-SXT\*\//, () => `/*SXT*/${json}/*END-SXT*/`));
console.log(Object.keys(rows).length + " options embedded" + (miss.length ? "; missing fr/es (English shown): " + miss.join(", ") : ""));
