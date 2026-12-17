"""Render the README proof cards: white card, Inter, Lucide icons, PHIZero logo colours, "stop by stop" layout.

A card is a title, a row of stops (icon + name), and lanes: one row per set-up, one pill per stop. HTML/CSS is
built here and rendered to PNG at 2x with headless Edge (or Chrome: set PROOF_BROWSER). The card is 900 CSS px
wide; GitHub shows it about 343 px wide on a 375 px phone, so 34 px here is 13 px there, and nothing is smaller.
Same card on GitHub light and dark pages (white card with its own soft shadow).

Assets in tools/proof-assets: Inter (SIL OFL 1.1), Lucide icons (ISC), the logo recoloured for white.
Needs Pillow for the crop. The same file is in opencareLabs/phizero and opencareLabs/phizero-dotnet.
"""
import base64
import html
import os
import pathlib
import re
import shutil
import subprocess
import tempfile

from PIL import Image

ASSETS = pathlib.Path(__file__).resolve().parent / "proof-assets"
MIN_PX = 34


def _b64(name):
    return base64.b64encode((ASSETS / name).read_bytes()).decode()


def icon(name, size=38, color="#0B1215", width=2):
    s = (ASSETS / "lucide" / f"{name}.svg").read_text(encoding="utf-8")
    s = re.sub(r"<!--.*?-->", "", s, flags=re.S)
    s = re.sub(r'class="[^"]*"', "", s).replace('width="24"', f'width="{size}"').replace('height="24"', f'height="{size}"')
    return s.replace('stroke="currentColor"', f'stroke="{color}"').replace('stroke-width="2"', f'stroke-width="{width}"')


CSS = """
@font-face { font-family: Inter; src: url(data:font/woff2;base64,%(font)s) format('woff2'); font-weight: 100 900; }
:root { --ink:#0B1215; --muted:#5E6B73; --soft:#F4F6F8; --brand:#15B275; --brand-ink:#0B7A50; --mint:#E9F8F1;
        --leak:#E5484D; --amber:#B7791F; --cream:#FBF4E4; }
* { box-sizing:border-box; margin:0; }
html,body { background:transparent; }
body { padding:40px; font-family:Inter, sans-serif; color:var(--ink); -webkit-font-smoothing:antialiased; }
.card { width:900px; background:#fff; border-radius:32px; padding:52px 56px 50px;
        box-shadow:0 1px 2px rgba(16,24,40,.06), 0 18px 48px -12px rgba(16,24,40,.18); }
.top { display:flex; align-items:center; justify-content:space-between; gap:24px; }
.logo { height:52px; display:block; }
h1 { font-size:44px; line-height:1.1; font-weight:750; letter-spacing:-.025em; }
.grid { display:grid; grid-template-columns:var(--lab) repeat(var(--n), 1fr); column-gap:14px; align-items:center; margin-top:44px; }
.stop { display:flex; flex-direction:column; align-items:center; gap:12px; font-size:34px; font-weight:600;
        letter-spacing:-.015em; text-align:center; line-height:1.1; }
.ic { width:84px; height:84px; border-radius:24px; background:var(--soft); display:grid; place-items:center; }
.lane { grid-column:1 / -1; display:grid; grid-template-columns:var(--lab) repeat(var(--n), 1fr); column-gap:14px;
        align-items:center; border-radius:22px; padding:18px 0; margin-top:16px; background:var(--soft); }
.lane.good { background:var(--mint); margin-top:34px; }
.lab { padding-left:24px; font-size:34px; font-weight:600; letter-spacing:-.02em; line-height:1.08; color:var(--muted); }
.good .lab { color:var(--brand-ink); font-weight:700; }
.pill { justify-self:center; min-width:112px; height:64px; padding:0 16px; white-space:nowrap; border-radius:32px; display:flex;
        align-items:center; justify-content:center; gap:8px; font-size:38px; font-weight:750; font-feature-settings:'tnum' 1; }
.ok { background:#fff; color:var(--brand-ink); } .bad { background:var(--leak); color:#fff; }
.zero { background:#fff; color:var(--muted); } .local { background:var(--cream); color:var(--amber); }
.plain { background:#fff; color:var(--ink); }
.big { margin-top:34px; display:flex; align-items:center; gap:22px; background:var(--mint); border-radius:22px; padding:22px 26px; }
.big b { font-size:64px; font-weight:800; letter-spacing:-.04em; color:var(--brand-ink); font-feature-settings:'tnum' 1; }
.big span { font-size:34px; font-weight:600; color:var(--brand-ink); }
.arrow { justify-self:center; }
"""


def pill(kind, text):
    """kind: ok (green, with a tick), bad (red), zero (grey 0 on a bad lane), local (amber: kept on this computer), plain."""
    tick = icon("check", 30, "#0B7A50", 3) if kind == "ok" and str(text).isdigit() else ""
    return f"<div class='pill {kind}'>{tick}{html.escape(str(text))}</div>"


def card(title, stops, lanes, label_w=170, big=None):
    """stops: [(icon, name)]; lanes: [(label, good, [(kind, text)])], label may hold <br>; big: (figure, words)."""
    assert len(re.sub("<[^>]+>", " ", title).split()) <= 12, title
    n = len(stops)
    head = "".join(f"<div class='stop'><div class='ic'>{icon(i)}</div>{html.escape(t)}</div>" for i, t in stops)
    rows = ""
    for label, good, pills in lanes:
        assert len(pills) == n, label
        rows += (f"<div class='lane {'good' if good else ''}'><div class='lab'>{label}</div>"
                 + "".join(pill(k, t) for k, t in pills) + "</div>")
    # shortcut: average Inter bold width 0.6 em, not real metrics; a pill wider than its column fails here
    col = (788 - label_w - 14 * n) / n
    assert all(len(str(t)) * 38 * 0.6 + 32 + (44 if k == "ok" and str(t).isdigit() else 0) <= col for _, _, ps in lanes for k, t in ps), title
    extra = f"<div class='big'><b>{html.escape(big[0])}</b><span>{html.escape(big[1])}</span></div>" if big else ""
    body = (f"<div class='top'><h1>{title}</h1><img class='logo' src='data:image/png;base64,{_b64('logo-onwhite.png')}'></div>"
            f"<div class='grid' style='--n:{n};--lab:{label_w}px'><div></div>{head}{rows}</div>{extra}")
    return (f"<!doctype html><html><head><meta charset='utf-8'><style>{CSS % {'font': _b64('inter-latin.woff2')}}</style>"
            f"</head><body><div class='card'>{body}</div></body></html>")


def _browser():
    for p in (os.environ.get("PROOF_BROWSER"), r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
              shutil.which("msedge"), shutil.which("google-chrome"), shutil.which("chromium")):
        if p and pathlib.Path(p).exists():
            return p
    raise FileNotFoundError("set PROOF_BROWSER to Edge or Chrome")


def render(page, out):
    """Write out (PNG, 2x), cropped to the card and its shadow."""
    out = pathlib.Path(out)
    with tempfile.TemporaryDirectory() as d:
        src = pathlib.Path(d) / "card.html"
        src.write_text(page, encoding="utf-8")
        subprocess.run([_browser(), "--headless=new", "--disable-gpu", "--hide-scrollbars", "--force-device-scale-factor=2",
                        "--default-background-color=00000000", "--window-size=980,1400", f"--screenshot={out}", src.as_uri()],
                       check=True, capture_output=True, timeout=120)
    im = Image.open(out).convert("RGBA")
    box = im.getchannel("A").point(lambda a: 255 if a > 2 else 0).getbbox()
    assert box[3] < im.height - 4, "card taller than the window"
    im.crop(box).save(out, optimize=True)
    print(f"wrote {out}")
