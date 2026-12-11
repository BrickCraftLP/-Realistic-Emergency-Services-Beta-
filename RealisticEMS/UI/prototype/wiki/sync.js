// Validates wiki.json, then embeds it into ../home-android-auto.html (so the prototype also works from file://).
// Run from anywhere: node wiki/sync.js
const fs = require("fs"), p = require("path");
const json = JSON.stringify(JSON.parse(fs.readFileSync(p.join(__dirname, "wiki.json"), "utf8")));
const d = JSON.parse(json), err = [], TYPES = ["p", "h", "list", "steps", "callout", "table"];
const cats = new Set(d.categories.map(c => c.id)), ids = d.articles.map(a => a.id);
const tx = v => typeof v === "string" || (v && typeof v.en === "string") || err.push("text needs an en value: " + JSON.stringify(v));
d.categories.forEach(c => { tx(c.title); tx(c.summary); });
const dash = fs.readFileSync(p.join(__dirname, "..", "..", "..", "..", "dashboard-preview", "index.html"), "utf8");
Object.entries(d.settings || {}).forEach(([k, l]) => { tx(l); dash.includes("\"" + k + "\"") || err.push("setting " + k + " is not on the settings page (dashboard-preview/index.html)"); });
d.articles.forEach(a => {
  tx(a.title); tx(a.summary);
  if (!cats.has(a.category)) err.push(a.id + ": unknown category " + a.category);
  if (ids.filter(i => i === a.id).length > 1) err.push("duplicate id " + a.id);
  (a.settings || []).forEach(k => (d.settings || {})[k] || err.push(a.id + ": unknown setting " + k));
  (a.related || []).forEach(r => ids.includes(r) || err.push(a.id + ": unknown related " + r));
  a.blocks.forEach(b => {
    TYPES.includes(b.type) || err.push(a.id + ": unknown block type " + b.type);
    JSON.stringify(b).replace(/\[\[([\w-]+)\]\]/g, (_, i) => ids.includes(i) || err.push(a.id + ": broken link [[" + i + "]]"));
  });
});
if (err.length) { console.error("wiki.json problems:\n- " + err.join("\n- ")); process.exit(1); }
const f = p.join(__dirname, "..", "home-android-auto.html");
const out = fs.readFileSync(f, "utf8").replace(/\/\*WIKI-DATA\*\/[\s\S]*?\/\*END-WIKI-DATA\*\//, () => `/*WIKI-DATA*/${json.replace(/<\//g, "<\\/")}/*END-WIKI-DATA*/`);
fs.writeFileSync(f, out);
console.log("wiki.json ok, embedded (" + json.length + " bytes)");
