"""Builds every Workshop preview image (Material 3, dark scheme) from the in-game photos in src/photos.
Run: python -I build.py   (needs playwright + msedge). Output: Thumbnail.png, Screenshot0-7.jpg."""
import pathlib
from playwright.sync_api import sync_playwright
from PIL import Image

R = pathlib.Path(__file__).parent
SRC = R / "src"
NAME = "Realistic Emergency Services"

CSS = """
@import url('https://fonts.googleapis.com/css2?family=Roboto+Flex:opsz,wght@8..144,400;8..144,500;8..144,600;8..144,700;8..144,900&display=swap');
/* Material 3 dark scheme, baseline purple seed (same tokens as the in-game panel) + three harmonised service roles. */
:root{--surface:#141218;--sc:#211F26;--sch:#2B2930;--on:#E6E0E9;--onv:#CAC4D0;--outline:#49454F;
--p:#D0BCFF;--onp:#381E72;--pc:#4F378B;--onpc:#EADDFF;
--amb:#FFB4AB;--ambc:#93000A;--onambc:#FFDAD6;
--pol:#A8C8FF;--polc:#0F4A85;--onpolc:#D6E3FF;
--fire:#FFB870;--firec:#7A4100;--onfirec:#FFDCBE;
--tea:#80D5D4;--teac:#004F50;--onteac:#9CF1F0}
*{box-sizing:border-box;margin:0}
body{width:1920px;height:1080px;background:var(--surface);color:var(--on);font-family:"Roboto Flex",Roboto,"Segoe UI",sans-serif;overflow:hidden;position:relative}
svg.i{width:1em;height:1em;fill:currentColor;flex:none}
.photo{position:absolute;overflow:hidden;background:var(--sc)}
.photo img{width:100%;height:100%;object-fit:cover;display:block}
.bar{position:absolute;left:64px;right:64px;top:44px;height:64px;display:flex;align-items:center;gap:20px;z-index:5}
.mark{width:64px;height:64px;border-radius:20px;background:var(--pc);color:var(--onpc);display:grid;place-items:center;font-size:36px}
.bar b{font-size:28px;font-weight:600;letter-spacing:.1px;color:var(--onv)}
.dots{margin-left:auto;display:flex;gap:10px;align-items:center}
.dots i{width:12px;height:12px;border-radius:6px;background:var(--outline)}
.dots i.on{width:40px;background:var(--p)}
.chip{align-self:flex-start;display:inline-flex;align-items:center;gap:12px;height:56px;padding:0 26px 0 18px;border-radius:16px;font-size:26px;font-weight:600}
.chip svg{font-size:30px}
.amb{background:var(--ambc);color:var(--onambc)}.pol{background:var(--polc);color:var(--onpolc)}.fire{background:var(--firec);color:var(--onfirec)}.pri{background:var(--pc);color:var(--onpc)}.tea{background:var(--teac);color:var(--onteac)}
.txt{position:absolute;left:64px;top:150px;width:800px}
h1{font-size:104px;line-height:1;font-weight:700;letter-spacing:-2px;margin-top:30px}
.sub{font-size:38px;font-weight:500;color:var(--p);margin-top:18px;line-height:1.2}
.list{margin-top:44px;display:flex;flex-direction:column;gap:26px}
.row{display:flex;gap:24px;align-items:flex-start}
.ic{width:68px;height:68px;border-radius:50%;display:grid;place-items:center;font-size:36px;flex:none}
.row h3{font-size:32px;font-weight:600;line-height:1.15;margin-top:4px}
.row p{font-size:25px;line-height:1.3;color:var(--onv);margin-top:5px}
.ph{left:936px;top:128px;width:920px;height:824px;border-radius:56px}
.inset{left:896px;top:716px;width:400px;height:252px;border-radius:36px;border:10px solid var(--surface);box-shadow:0 8px 28px rgba(0,0,0,.45)}
.badge{position:absolute;right:64px;bottom:48px;width:96px;opacity:.7;z-index:6}
"""

ICO = {
 "cross":"M19 3H5c-1.1 0-1.99.9-1.99 2L3 19c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2zm-1 11h-4v4h-4v-4H6v-4h4V6h4v4h4v4z",
 "shield":"M12 1L3 5v6c0 5.55 3.84 10.74 9 12 5.16-1.26 9-6.45 9-12V5l-9-4z",
 "fire":"M13.5.67s.74 2.65.74 4.8c0 2.06-1.35 3.73-3.41 3.73-2.07 0-3.63-1.67-3.63-3.73l.03-.36C5.21 7.51 4 10.62 4 14c0 4.42 3.58 8 8 8s8-3.58 8-8C20 8.61 17.41 3.8 13.5.67z",
 "home":"M10 20v-6h4v6h5v-8h3L12 3 2 12h3v8z",
 "bed":"M7 13c1.66 0 3-1.34 3-3S8.66 7 7 7s-3 1.34-3 3 1.34 3 3 3zm12-6h-8v7H3V5H1v15h2v-3h18v3h2v-9c0-2.21-1.79-4-4-4z",
 "call":"M6.62 10.79c1.44 2.83 3.76 5.14 6.59 6.59l2.2-2.2c.27-.27.67-.36 1.02-.24 1.12.37 2.33.57 3.57.57.55 0 1 .45 1 1V20c0 .55-.45 1-1 1-9.39 0-17-7.61-17-17 0-.55.45-1 1-1h3.5c.55 0 1 .45 1 1 0 1.25.2 2.45.57 3.57.11.35.03.74-.25 1.02l-2.2 2.2z",
 "back":"M12 5V1L7 6l5 5V7c3.31 0 6 2.69 6 6s-2.69 6-6 6-6-2.69-6-6H4c0 4.42 3.58 8 8 8s8-3.58 8-8-3.58-8-8-8z",
 "doc":"M20 6h-4V4c0-1.1-.9-2-2-2h-4c-1.1 0-2 .9-2 2v2H4c-1.1 0-2 .9-2 2v11c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V8c0-1.1-.9-2-2-2zM10 4h4v2h-4V4zm6 11h-3v3h-2v-3H8v-2h3v-3h2v3h3v2z",
 "heli":"M3 4h18v2H13v2.1c2.9.5 5 3 5 5.9v3c0 .6-.4 1-1 1h-1.5l1 2H15l-1-2h-4l-1 2H7l1-2H7c-.6 0-1-.4-1-1v-3c0-2.9 2.1-5.4 5-5.9V6H3V4zm5 10v2h8v-2c0-2.2-1.8-4-4-4s-4 1.8-4 4z",
 "badge":"M20 7h-5V4c0-1.1-.9-2-2-2h-2c-1.1 0-2 .9-2 2v3H4c-1.1 0-2 .9-2 2v11c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V9c0-1.1-.9-2-2-2zM11 4h2v5h-2V4zm-1 12c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2zm6 .5h-4V15h4v1.5z",
 "store":"M20 4H4v2h16V4zm1 10v-2l-1-5H4l-1 5v2h1v6h10v-6h4v6h2v-6h1zm-9 4H6v-4h6v4z",
 "clock":"M11.99 2C6.47 2 2 6.48 2 12s4.47 10 9.99 10C17.52 22 22 17.52 22 12S17.52 2 11.99 2zM12 20c-4.42 0-8-3.58-8-8s3.58-8 8-8 8 3.58 8 8-8 8-8 8zm.5-13H11v6l5.25 3.15.75-1.23-4.5-2.67z",
 "timer":"M15 1H9v2h6V1zm-4 13h2V8h-2v6zm8.03-6.61l1.42-1.42c-.43-.51-.9-.99-1.41-1.41l-1.42 1.42C16.07 4.74 14.12 4 12 4c-4.97 0-9 4.03-9 9s4.02 9 9 9 9-4.03 9-9c0-2.12-.74-4.07-1.97-5.61zM12 20c-3.87 0-7-3.13-7-7s3.13-7 7-7 7 3.13 7 7-3.13 7-7 7z",
 "lock":"M18 8h-1V6c0-2.76-2.24-5-5-5S7 3.24 7 6v2H6c-1.1 0-2 .9-2 2v10c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V10c0-1.1-.9-2-2-2zm-6 9c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2zm3.1-9H8.9V6c0-1.71 1.39-3.1 3.1-3.1 1.71 0 3.1 1.39 3.1 3.1v2z",
 "park":"M13 3H6v18h4v-6h3c3.31 0 6-2.69 6-6s-2.69-6-6-6zm.2 8H10V7h3.2c1.1 0 2 .9 2 2s-.9 2-2 2z",
 "swap":"M6.99 11L3 15l3.99 4v-3H14v-2H6.99v-3zM21 9l-3.99-4v3H10v2h7.01v3L21 9z",
 "route":"M21 3L3 10.53v.98l6.84 2.65L12.48 21h.98L21 3z",
 "bell":"M12 22c1.1 0 2-.9 2-2h-4c0 1.1.9 2 2 2zm6-6v-5c0-3.07-1.63-5.64-4.5-6.32V4c0-.83-.67-1.5-1.5-1.5s-1.5.67-1.5 1.5v.68C7.64 5.36 6 7.92 6 11v5l-2 2v1h16v-1l-2-2z",
 "lang":"M12.87 15.07l-2.54-2.51.03-.03c1.74-1.94 2.98-4.17 3.71-6.53H17V4h-7V2H8v2H1v1.99h11.17C11.5 7.92 10.44 9.75 9 11.35 8.07 10.32 7.3 9.19 6.69 8h-2c.73 1.63 1.73 3.17 2.98 4.56l-5.09 5.02L4 19l5-5 3.11 3.11.76-2.04zM18.5 10h-2L12 22h2l1.12-3h4.75L21 22h2l-4.5-12zm-2.62 7l1.62-4.33L19.12 17h-3.24z",
 "dash":"M3 13h8V3H3v10zm0 8h8v-6H3v6zm10 0h8V11h-8v10zm0-18v6h8V3h-8z",
 "hospital":"M19 3H5c-1.1 0-1.99.9-1.99 2L3 19c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2zm-1 11h-4v4h-4v-4H6v-4h4V6h4v4h4v4z",
}
def ico(k): return f'<svg class="i" viewBox="0 0 24 24"><path d="{ICO[k]}"/></svg>'
ROLE = {"amb":("amb","cross","Ambulance"),"pol":("pol","shield","Police"),"fire":("fire","fire","Fire brigade"),"pri":("pri","dash","One mod")}
RIC = {"amb":"background:var(--ambc);color:var(--onambc)","pol":"background:var(--polc);color:var(--onpolc)","fire":"background:var(--firec);color:var(--onfirec)","pri":"background:var(--pc);color:var(--onpc)","tea":"background:var(--teac);color:var(--onteac)"}
def img(n, pos="50% 50%"):
    src = f"assets/{n}.png" if n.startswith("dashboard") else f"photos/{n}.jpg"
    return f'<img src="{src}" style="width:100%;height:100%;object-fit:cover;display:block;object-position:{pos}">'
def page(body, w=1920, h=1080, extra=""): return f'<!doctype html><meta charset="utf-8"><style>{CSS}{extra}</style><body style="width:{w}px;height:{h}px">{body}</body>'
def dots(n): return '<div class="dots">' + "".join(f'<i class="{"on" if i == n else ""}"></i>' for i in range(1, 8)) + "</div>"
def bar(n): return f'<div class="bar"><div class="mark">{ico("cross")}</div><b>{NAME}</b>{dots(n)}</div>'
BADGE = '<img class="badge" src="assets/eu-ai-modified-white.svg">'

def slide(n, role, title, sub, items, photo, pos, inset=None, ipos="50% 50%", ins_img=None):
    cls, ic, label = ROLE[role]
    rows = "".join(f'<div class="row"><div class="ic" style="{RIC[r]}">{ico(i)}</div><div><h3>{t}</h3><p>{p}</p></div></div>' for r, i, t, p in items)
    insetH = f'<div class="photo inset">{img(inset, ipos)}</div>' if inset else ""
    return page(f'{bar(n)}<div class="txt"><span class="chip {cls}">{ico(ic)}{label}</span><h1>{title}</h1><div class="sub">{sub}</div><div class="list">{rows}</div></div>'
                f'<div class="photo ph">{img(photo, pos)}</div>{insetH}{BADGE}')

def crop(name, cx, cy, w, out, aspect=296/246, fy=.42):
    h = int(w / aspect); im = Image.open(SRC / "photos" / f"{name}.jpg")
    x0 = int(min(max(0, cx - w / 2), im.width - w)); y0 = int(min(max(0, cy - fy * h), im.height - h))
    im.crop((x0, y0, x0 + w, y0 + h)).save(SRC / "photos" / f"{out}.jpg", quality=90)
crop("p16", 1040, 860, 480, "t_police", fy=.5); crop("p08", 840, 390, 800, "t_scene", fy=.38)
crop("p13", 940, 565, 800, "t_corridor", fy=.4); crop("p14", 945, 565, 900, "t_doctor", fy=.36)
P = {}
# 1 title: full-bleed night photo, M3 surface scrim, language chips
P["Screenshot1"] = page(f'''<div class="photo" style="inset:24px;border-radius:64px">{img("p12","50% 60%")}</div>
<div style="position:absolute;inset:24px;border-radius:64px;background:linear-gradient(90deg,rgba(20,18,24,.92) 0%,rgba(20,18,24,.7) 38%,rgba(20,18,24,0) 70%),linear-gradient(0deg,rgba(20,18,24,.85),rgba(20,18,24,0) 45%)"></div>
{bar(1).replace('left:64px','left:88px')}
<div style="position:absolute;left:88px;bottom:110px;width:1100px"><div style="display:flex;gap:14px"><span class="chip amb">{ico("cross")}Ambulance</span><span class="chip pol">{ico("shield")}Police</span><span class="chip fire">{ico("fire")}Fire brigade</span></div>
<div style="font-size:48px;font-weight:500;color:var(--p);margin-top:44px;letter-spacing:6px">REALISTIC</div>
<h1 style="font-size:150px;margin-top:6px;letter-spacing:-4px">Emergency<br>Services</h1>
<div class="sub" style="color:var(--onv);font-size:34px;margin-top:26px">Dispatch, crews and emergency driving for Cities: Skylines II</div>
</div>{BADGE}<div style="position:absolute;right:210px;bottom:76px;font-size:15px;color:var(--onv);text-align:right;line-height:1.35">Designed with AI. Labelled under Article 50 of the EU AI Act,<br>Regulation (EU) 2024/1689.</div>''', extra=".badge{right:88px;bottom:72px}")

P["Screenshot2"] = slide(2, "amb", "Depots &amp; dispatch", "Calls are handled like a real service.", [
 ("amb","home","Ambulance depots","Many ambulances, no beds. Hospitals stop dispatching once one exists."),
 ("pri","back","Back home first","Returning units take no new call until they are at their depot."),
 ("tea","bed","A bed decides","Patients go to a hospital with a free bed and the right care."),
 ("pol","call","Every call has a code","The code decides what is sent: ambulance, doctor, police or fire."),
], "p01", "38% 50%", "dashboard-dark", "0% 0%")
P["Screenshot3"] = slide(3, "amb", "Calls &amp; crews", "Ambulance, doctor, police or fire brigade.", [
 ("pri","doc","AMPDS call codes","The Vienna code list, with live call status in the vehicle panel."),
 ("amb","cross","Emergency doctor car","Sent from hospitals for the serious calls. A helicopter flies along as backup."),
 ("tea","badge","Callsign builder","Snap blocks together. One button names every station."),
], "p14", "47% 50%", "p13", "47% 50%")
P["Screenshot4"] = slide(4, "pol", "Police", "Joins the ambulance and the fire brigade.", [
 ("pol","call","Sent along by code","Matching call codes bring police to the scene."),
 ("pol","shield","One patrol per address","One patrol serves every patient in a building."),
 ("pri","lock","Locked doors wait","Care waits until police and fire have opened the door."),
 ("fire","fire","Road blocks at fires","Only vehicles with blue lights get through."),
], "p16", "66% 50%", "p12", "50% 55%")
P["Screenshot5"] = slide(5, "fire", "Fire &amp; rescue", "More engines for bigger fires.", [
 ("fire","fire","Alarm levels","More engines and police by building and street. Next alarm if it still burns."),
 ("fire","timer","Setup time","0 to 15 minutes of size-up and hose lines. High-rises get a large first alarm."),
 ("fire","bell","Volunteer brigades","Crews drive in first and the roof siren sounds."),
 ("pri","route","Closest station","Option: stations ignore districts and the nearest one rolls."),
], "p06", "0% 50%", "p01", "40% 50%")
P["Screenshot6"] = slide(6, "amb", "On scene", "The crew cares for the patient before transport.", [
 ("amb","timer","Care time","Configurable. Driving time does not count."),
 ("pri","lock","Locked doors wait","No care until police and fire have opened the door."),
 ("tea","park","Parked off the road","Sidewalk, parking lane or corner, not the traffic lane."),
], "p08", "69% 50%")
P["Screenshot7"] = slide(7, "pri", "Emergency driving", "Lights on, traffic reacts.", [
 ("pri","route","Emergency corridor","Traffic moves to the edges and the unit passes between."),
 ("amb","swap","Overtake and turn","Oncoming lane when it is free, any lane to turn, red lights cleared."),
 ("tea","cross","Stuck guard","No more vanishing ambulances."),
], "p13", "47% 50%", "p10", "88% 50%")

# 0 overview: bento of cards, photos from the game
def card(area, inner, bg="var(--sc)", color="var(--on)", pad=26, extra=""):
    return f'<div style="grid-area:{area};background:{bg};color:{color};border-radius:40px;position:relative;overflow:hidden;padding:{pad}px;display:flex;flex-direction:column;{extra}">{inner}</div>'
def pcard(area, photo, pos, title, text, role, icon, label):
    cls = ROLE[role][0]
    return card(area, f'<div style="position:absolute;inset:0">{img(photo,pos)}</div><div style="position:absolute;inset:0;background:linear-gradient(0deg,rgba(20,18,24,.94) 8%,rgba(20,18,24,.35) 55%,rgba(20,18,24,0) 80%)"></div>'
        f'<span class="chip {cls}" style="position:relative;height:44px;font-size:20px;padding:0 18px 0 12px;border-radius:14px">{ico(icon)}{label}</span>'
        f'<div style="margin-top:auto;position:relative"><div style="font-size:30px;font-weight:700;line-height:1.1">{title}</div><div style="font-size:19px;color:var(--onv);margin-top:6px;line-height:1.3">{text}</div></div>', pad=22)
def tcard(area, role, icon, title, text, bg, fg, extra_top=""):
    return card(area, f'<div class="ic" style="width:60px;height:60px;font-size:32px;background:rgba(255,255,255,.14);color:{fg}">{ico(icon)}</div>{extra_top}<div style="margin-top:auto"><div style="font-size:28px;font-weight:700;line-height:1.1">{title}</div><div style="font-size:19px;opacity:.85;margin-top:6px;line-height:1.3">{text}</div></div>', bg, fg)
pill = lambda t, c: f'<span style="font-size:19px;font-weight:700;padding:7px 0;border-radius:999px;{c}">{t}</span>'
OV = f'''<div style="position:absolute;inset:0;padding:24px;display:grid;gap:16px;grid-template-columns:repeat(6,1fr);grid-template-rows:repeat(4,1fr)">
{card("1/1/4/4", f'<div style="position:absolute;inset:0">{img("p06","30% 50%")}</div><div style="position:absolute;inset:0;background:linear-gradient(0deg,rgba(20,18,24,.95) 5%,rgba(20,18,24,.4) 45%,rgba(20,18,24,0) 70%)"></div><div style="position:relative;display:flex;gap:10px"><span class="chip amb" style="height:46px;font-size:21px">{ico("cross")}Ambulance</span><span class="chip pol" style="height:46px;font-size:21px">{ico("shield")}Police</span><span class="chip fire" style="height:46px;font-size:21px">{ico("fire")}Fire brigade</span></div><div style="margin-top:auto;position:relative"><div style="font-size:26px;font-weight:500;letter-spacing:5px;color:var(--p)">REALISTIC</div><div style="font-size:84px;font-weight:700;line-height:.98;letter-spacing:-2px;margin-top:4px">Emergency Services</div><div style="font-size:24px;color:var(--onv);margin-top:12px">Dispatch, crews and emergency driving for Cities: Skylines II</div></div>', pad=32)}
{card("1/4/3/6", f'<span class="chip pri" style="height:44px;font-size:20px;position:relative;z-index:2">{ico("dash")}One panel</span><img src="assets/dashboard-dark.png" style="position:absolute;left:24px;top:84px;width:640px;border-radius:26px;box-shadow:0 10px 34px rgba(0,0,0,.5)"><img src="assets/dashboard-light.png" style="position:absolute;left:140px;top:170px;width:640px;border-radius:26px;box-shadow:0 10px 34px rgba(0,0,0,.5)"><div style="margin-top:auto;position:relative;margin:auto -26px -26px;padding:60px 26px 26px;background:linear-gradient(rgba(43,41,48,0),#2B2930 45%)"><div style="font-size:36px;font-weight:700">Your own dashboard</div><div style="font-size:19px;color:var(--onv);margin-top:6px">Drag, resize and restyle widgets. Calls, units and places in one panel.</div></div>', "var(--sch)")}
{card("1/6/2/7", '<div style="display:flex;gap:8px;flex-wrap:wrap"><span style="width:44px;height:44px;border-radius:22px;background:#D0BCFF"></span><span style="width:44px;height:44px;border-radius:22px;background:#FFB4AB"></span><span style="width:44px;height:44px;border-radius:22px;background:#A8D99C"></span><span style="width:44px;height:44px;border-radius:22px;background:#80D5D4"></span><span style="width:44px;height:44px;border-radius:22px;background:#FFB870"></span><span style="width:44px;height:44px;border-radius:22px;background:#A8C8FF"></span></div><div style="margin-top:auto"><div style="font-size:28px;font-weight:700">Your accent colour</div><div style="font-size:19px;opacity:.85;margin-top:6px;line-height:1.3">Six palettes, light and dark.</div></div>', "var(--pc)", "var(--onpc)")}
{tcard("2/6/3/7","fire","timer","Setup time at fires","0 to 15 minutes of size-up and hose lines.","var(--firec)","var(--onfirec)")}
{pcard("3/4/4/5","t_police","50% 50%","Police on scene","One patrol serves every patient in a building.","pol","shield","Police")}
{pcard("3/5/4/6","t_scene","50% 50%","On-scene care","The crew stays with the patient before transport.","amb","cross","Ambulance")}
{tcard("3/6/4/7","fire","fire","Alarm levels","More engines by building and street.","var(--firec)","var(--onfirec)")}
{tcard("4/1/5/2","tea","badge","Callsign builder","Snap blocks, name every station.","var(--pc)","var(--onpc)")}
{pcard("4/2/5/3","t_corridor","50% 50%","Emergency corridor","Traffic moves to the edges.","pri","route","Driving")}
{tcard("4/3/5/4","tea","hospital","Nearest fitting hospital","Free bed, right care, shortest drive.","var(--teac)","var(--onteac)")}
{pcard("4/4/5/5","t_doctor","50% 50%","Emergency doctor","NEF cars from hospitals.","amb","doc","Ambulance")}
{tcard("4/5/5/6","fire","bell","Volunteer brigades","Crews drive in, the siren sounds.","var(--firec)","var(--onfirec)")}
{card("4/6/5/7", '<img src="assets/eu-ai-modified-white.svg" style="width:52%;margin:auto 0 12px"><div style="font-size:15px;color:#ddd;text-align:center;line-height:1.35">Layout and icons designed with AI. Photos are in-game screenshots.</div><div style="font-size:13px;color:#999;text-align:center;line-height:1.35;margin-top:8px">Labelled under Article 50 of the EU AI Act, Regulation (EU) 2024/1689.</div>', "#000", "#fff", 22, "justify-content:center;align-items:center")}
</div>'''
P["Screenshot0"] = page(OV)

# 8 teaser: heavily blurred police photo, no feature named on purpose
P["Screenshot8"] = page(f'''<div class="photo" style="inset:0;overflow:hidden"><img src="photos/p12.jpg" style="width:100%;height:100%;object-fit:cover;filter:blur(15px) saturate(1.2);transform:scale(1.06);object-position:50% 60%"></div>
<div style="position:absolute;inset:0;background:radial-gradient(ellipse at 50% 50%,rgba(20,18,24,.62),rgba(20,18,24,.3) 80%)"></div>
{bar(8)}
<div style="position:absolute;left:64px;right:64px;top:170px;bottom:150px;display:flex;flex-direction:column;justify-content:center">
<div style="display:flex;gap:16px"><span class="chip pol" style="height:64px;font-size:30px;padding:0 32px 0 22px;border-radius:20px">{ico("shield")}Police</span><span class="chip pri" style="height:64px;font-size:30px;padding:0 32px 0 22px;border-radius:20px">{ico("clock")}Coming soon</span></div>
<h1 style="font-size:132px;margin-top:30px">What comes next<br>for the police</h1>
<div style="display:flex;gap:24px;margin-top:56px"><div style="flex:1;background:rgba(43,41,48,.88);border-radius:44px;padding:36px 34px;text-align:left"><div class="ic" style="width:88px;height:88px;font-size:48px;background:var(--polc);color:var(--onpolc)">{ico("route")}</div><div style="font-size:44px;font-weight:700;margin-top:28px;line-height:1.1">Patrol routes</div><div style="font-size:28px;color:var(--onv);margin-top:12px;line-height:1.3">Police cars patrol routes through your city.</div></div><div style="flex:1;background:rgba(43,41,48,.88);border-radius:44px;padding:36px 34px;text-align:left"><div class="ic" style="width:88px;height:88px;font-size:48px;background:var(--polc);color:var(--onpolc)">{ico("dash")}</div><div style="font-size:44px;font-weight:700;margin-top:28px;line-height:1.1">Police dashboard</div><div style="font-size:28px;color:var(--onv);margin-top:12px;line-height:1.3">An extra dashboard just for the police.</div></div><div style="flex:1;background:rgba(43,41,48,.88);border-radius:44px;padding:36px 34px;text-align:left"><div class="ic" style="width:88px;height:88px;font-size:48px;background:var(--polc);color:var(--onpolc)">{ico("lock")}</div><div style="font-size:44px;font-weight:700;margin-top:28px;line-height:1.1">Crime overhaul</div><div style="font-size:28px;color:var(--onv);margin-top:12px;line-height:1.3">The crime system, reworked.</div></div></div></div>
{BADGE}<div style="position:absolute;right:210px;bottom:56px;font-size:15px;color:var(--onv);text-align:right;line-height:1.35">Blurred teaser, designed with AI. Labelled under Article 50 of the EU AI Act,<br>Regulation (EU) 2024/1689.</div>''')

# thumbnail: perfect square, full bleed, no rounded or transparent corners
THUMB = f'''<div class="photo" style="inset:0">{img("p06","27% 50%")}</div>
<div style="position:absolute;inset:0;background:linear-gradient(0deg,rgba(20,18,24,.97) 6%,rgba(20,18,24,.78) 34%,rgba(20,18,24,0) 62%)"></div>
<div style="position:absolute;left:56px;top:56px;display:flex;gap:16px">
<span class="ic amb" style="width:104px;height:104px;font-size:60px;border-radius:32px">{ico("cross")}</span><span class="ic pol" style="width:104px;height:104px;font-size:60px;border-radius:32px">{ico("shield")}</span><span class="ic fire" style="width:104px;height:104px;font-size:60px;border-radius:32px">{ico("fire")}</span></div>
<div style="position:absolute;left:56px;right:56px;bottom:60px"><div style="font-size:60px;font-weight:600;letter-spacing:12px;color:var(--p)">REALISTIC</div>
<div style="font-size:150px;font-weight:800;line-height:.95;letter-spacing:-4px;margin-top:8px">Emergency<br>Services</div></div>'''
P["Thumbnail"] = page(THUMB, 1024, 1024)

def main():
    (SRC).mkdir(exist_ok=True)
    with sync_playwright() as p:
        b = p.chromium.launch(channel="msedge")
        for name, html in P.items():
            f = SRC / f"{name}.html"; f.write_text(html, encoding="utf-8")
            sq = name == "Thumbnail"
            pg = b.new_page(viewport={"width": 1024 if sq else 1920, "height": 1024 if sq else 1080})
            pg.goto(f.resolve().as_uri()); pg.evaluate("document.fonts.ready"); pg.wait_for_timeout(900)
            out = R / (f"{name}.png" if sq else f"{name}.png")
            pg.screenshot(path=str(out)); pg.close()
            if not sq:
                Image.open(out).convert("RGB").save(R / f"{name}.jpg", quality=92); out.unlink()
            print(name)
        b.close()
main()
