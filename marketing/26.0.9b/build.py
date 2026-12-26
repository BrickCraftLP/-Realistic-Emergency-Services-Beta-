"""Builds the 26.0.9b update image (Screenshot0.jpg). Run: python -I build.py (needs playwright + msedge)."""
import pathlib, re
from playwright.sync_api import sync_playwright

R = pathlib.Path(__file__).parent
page_file = R / "src" / "Screenshot0.html"
head = page_file.read_text("utf-8").split("</style>")[0] + "</style>"   # shared Material 3 tokens

I = {
 "bolt": "M7 2v11h3v9l7-12h-4l4-8z",
 "car": "M18.92 6.01C18.72 5.42 18.16 5 17.5 5h-11c-.66 0-1.21.42-1.42 1.01L3 12v8c0 .55.45 1 1 1h1c.55 0 1-.45 1-1v-1h12v1c0 .55.45 1 1 1h1c.55 0 1-.45 1-1v-8l-2.08-5.99zM6.5 16c-.83 0-1.5-.67-1.5-1.5S5.67 13 6.5 13s1.5.67 1.5 1.5S7.33 16 6.5 16zm11 0c-.83 0-1.5-.67-1.5-1.5s.67-1.5 1.5-1.5 1.5.67 1.5 1.5-.67 1.5-1.5 1.5zM5 11l1.5-4.5h11L19 11H5z",
 "city": "M15 11V5l-3-3-3 3v2H3v14h18V11h-6zm-8 8H5v-2h2v2zm0-4H5v-2h2v2zm0-4H5V9h2v2zm6 8h-2v-2h2v2zm0-4h-2v-2h2v2zm0-4h-2V9h2v2zm0-4h-2V5h2v2zm6 12h-2v-2h2v2zm0-4h-2v-2h2v2z",
 "bed": "M7 13c1.66 0 3-1.34 3-3S8.66 7 7 7s-3 1.34-3 3 1.34 3 3 3zm12-6h-8v7H3V5H1v15h2v-3h18v3h2v-9c0-2.21-1.79-4-4-4z",
 "star": "M12 17.27L18.18 21l-1.64-7.03L22 9.24l-7.19-.61L12 2 9.19 8.63 2 9.24l5.46 4.73L5.82 21z",
 "bus": "M4 16c0 .88.39 1.67 1 2.22V20c0 .55.45 1 1 1h1c.55 0 1-.45 1-1v-1h8v1c0 .55.45 1 1 1h1c.55 0 1-.45 1-1v-1.78c.61-.55 1-1.34 1-2.22V6c0-3.5-3.58-4-8-4s-8 .5-8 4v10zm3.5 1c-.83 0-1.5-.67-1.5-1.5S6.67 14 7.5 14s1.5.67 1.5 1.5S8.33 17 7.5 17zm9 0c-.83 0-1.5-.67-1.5-1.5s.67-1.5 1.5-1.5 1.5.67 1.5 1.5-.67 1.5-1.5 1.5zM18 11H6V6h12v5z",
 "grid": "M3 13h8V3H3v10zm0 8h8v-6H3v6zm10 0h8V11h-8v10zm0-18v6h8V3h-8z",
}
def icon(n): return f'<svg class="i" viewBox="0 0 24 24"><path d="{I[n]}"/></svg>'
TONE = {"tea": "--teac --onteac", "pol": "--polc --onpolc", "fire": "--firec --onfirec", "pri": "--pc --onpc", "amb": "--ambc --onambc"}
def tile(area, style, body): return f'<div class="t" style="grid-area:{area};{style}">{body}</div>'
def card(area, tone, ic, title, text):
    bg, fg = TONE[tone].split()
    return tile(area, f"background:var({bg});color:var({fg})",
        f'<div class="ic c">{icon(ic)}</div><h3>{title}</h3><p>{text}</p>')
def photo(area, img, tone, ic, chip, title, text):
    return tile(area, "background:var(--sc)",
        f'<img class="bg" src="photos/{img}"><div class="shade"></div><span class="chip {tone} s">{icon(ic)}{chip}</span><h3>{title}</h3><p>{text}</p>')
def bar(label, width, color):
    return f'<div class="b"><span>{label}</span><i style="width:{width};background:{color}"></i></div>'

css = """<style>
.g{position:absolute;inset:0;padding:24px;display:grid;gap:16px;grid-template-columns:repeat(6,1fr);grid-template-rows:repeat(4,1fr)}
.t{border-radius:40px;position:relative;overflow:hidden;padding:26px;display:flex;flex-direction:column}
.t>h3,.t>p{position:relative}.t>h3{font-size:28px;line-height:1.1;margin-top:auto}.t>p{font-size:19px;line-height:1.3;opacity:.85;margin-top:6px}
.t>.c{width:60px;height:60px;font-size:32px;background:rgba(255,255,255,.14)}
.bg{position:absolute;inset:0;width:100%;height:100%;object-fit:cover}
.shade{position:absolute;inset:0;background:linear-gradient(0deg,rgba(20,18,24,.95) 12%,rgba(20,18,24,.4) 55%,rgba(20,18,24,0) 80%)}
.chip.s{position:relative;height:44px;font-size:20px;padding:0 18px 0 12px;border-radius:14px}
.b{display:flex;align-items:center;gap:20px;font-size:26px;font-weight:600;color:var(--onv)}
.b span{width:52px}.b i{height:40px;border-radius:12px}
</style>"""

tiles = [
 # hero: the performance claim
 tile("1/1/4/4", "background:var(--sc);padding:48px",
   f'<span class="chip pri">{icon("bolt")}Update 26.0.9b</span>'
   '<div style="font-size:36px;font-weight:600;color:var(--onv);margin-top:40px">Up to</div>'
   '<div style="font-size:300px;font-weight:900;line-height:.92;letter-spacing:-12px;color:var(--p)">3×</div>'
   '<div style="font-size:60px;font-weight:700;line-height:1.05;letter-spacing:-1px">more performance per frame</div>'
   '<div style="font-size:30px;color:var(--onv);margin-top:12px">than V1 emergency driving, with the new Corridor V2 (beta).</div>'
   '<div style="margin-top:auto;display:flex;flex-direction:column;gap:14px">'
   + bar("V1", "260px", "var(--outline)") + bar("V2", "780px", "var(--p)") +
   '<div style="font-size:18px;color:var(--onv);margin-top:4px">Performance per frame, best case. Switch under Settings › Driving.</div></div>'),
 photo("1/4/3/6", "t_corridor.jpg", "pri", "car", "Corridor V2 (beta)", "A big step, especially in cities",
   "Lights-on vehicles keep left and cars move right. Free bus lanes are used. Up to 140 km/h past highway queues."),
 card("1/6/2/7", "tea", "city", "Cities", "Draw them with a new tool. Ambulances stay in their city."),
 card("2/6/3/7", "pri", "bed", "Ward planning", "Draw wards floor by floor. Beta, off by default."),
 photo("3/4/4/5", "t_police.jpg", "pol", "grid", "Police", "Patrol routes", "Night cars, styles, colors, undo."),
 photo("3/5/4/6", "t_scene.jpg", "amb", "star", "Ambulance", "On-scene check", "The crew finds out how bad it is."),
 card("3/6/4/7", "fire", "star", "Skill tree", "Calls earn research points that unlock wards. Beta."),
 card("4/1/5/2", "tea", "bed", "New bed balance", "About 60 beds per hospital, 20 per clinic."),
 card("4/2/5/3", "pol", "car", "Cleaner parking", "Units drive to their spot and stand straight."),
 card("4/3/5/4", "fire", "bus", "Closed streets", "Buses skip closed stops, trams turn around."),
 card("4/4/5/5", "pri", "car", "Fewer stuck units", "Ambulances queue at the station exit."),
 photo("4/5/5/6", "t_doctor.jpg", "amb", "star", "Ambulance", "Station colors", "New color schemes per station."),
 tile("4/6/5/7", "background:#000;justify-content:center;align-items:center;text-align:center",
   '<img src="assets/eu-ai-modified-white.svg" style="width:52%;margin:auto 0 12px">'
   '<div style="font-size:15px;color:#ddd;line-height:1.35">Layout and icons designed with AI. Photos are in-game screenshots.</div>'
   '<div style="font-size:13px;color:#999;line-height:1.35;margin-top:8px">Labelled under Article 50 of the EU AI Act, Regulation (EU) 2024/1689.</div>'),
]
page_file.write_text(f'<!doctype html><meta charset="utf-8">{head}{css}<body><div class="g">{"".join(tiles)}</div></body>', "utf-8")

with sync_playwright() as p:
    b = p.chromium.launch(channel="msedge")
    pg = b.new_page(viewport={"width": 1920, "height": 1080})
    pg.goto(page_file.resolve().as_uri(), wait_until="networkidle")
    pg.evaluate("document.fonts.ready")
    # fails if any tile's content no longer fits
    assert pg.evaluate("[...document.querySelectorAll('.t')].every(t=>t.scrollHeight<=t.clientHeight)"), "tile overflow"
    pg.screenshot(path=str(R / "Screenshot0.jpg"), type="jpeg", quality=92)
    b.close()
