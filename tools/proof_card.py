"""Draw the README proof card from the live cloud test evidence.

Reads docs/proof/evidence/azure-*/summary.json and values.json, azure-cost.json, the
spec-case logs and the spec-case table in docs/proof/azure-and-fish-audio.md. Writes
docs/assets/proof-card-light.svg and docs/assets/proof-card-dark.svg. No number in the card is typed
by hand. Standard library only; run from the repository root:

    python tools/proof_card.py
"""
import json
import re
from pathlib import Path
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parent.parent
EVIDENCE = ROOT / "docs" / "proof" / "evidence"
PROOF_DOC = ROOT / "docs" / "proof" / "azure-and-fish-audio.md"
OUT = ROOT / "docs" / "assets"

# The card shows the Azure runs. The Fish Audio runs (STT and TTS for testing) are in the full report only.
GUARDED = ["azure-deid-only", "azure-deid", "azure-local-1p"]
CONTROLS = ["azure-off"]
SPEECH = {"azure": "Azure Speech"}
FINDER = {"local": "local (rules + NER)", "local+azure": "local + Azure de-id", "azure": "rules + Azure de-id"}
SINKS = ["llm_requests", "cloud_tts", "logs", "traces"]

THEMES = {
    "light": {"bg": "#FBF8F2", "edge": "#E2DACB", "ink": "#122220", "muted": "#566B67", "rule": "#DDD5C6",
              "ok": "#0E8F5C", "bad": "#C8372D", "empty": "#B9B1A2"},
    "dark": {"bg": "#0F1E1C", "edge": "#2D4542", "ink": "#F1EADC", "muted": "#9DB3AF", "rule": "#2D4542",
             "ok": "#2BD08F", "bad": "#FF6B5E", "empty": "#4A625E"},
}
SANS = "-apple-system, 'Segoe UI', Helvetica, Arial, sans-serif"
MONO = "ui-monospace, SFMono-Regular, Consolas, 'Liberation Mono', monospace"


def load(name):
    return json.loads((EVIDENCE / name).read_text(encoding="utf-8-sig"))


def run_row(name):
    s = load(f"{name}/summary.json")
    cells = s["patients"] * 6
    values = load(f"{name}/values.json")
    if isinstance(values, list):  # guarded runs: one entry per value, "-" means not found in that sink
        state = ["bad" if any(v[k] != "-" for k in SINKS) else "ok" for v in values]
    else:  # PHIZero-off runs keep counts only, so the fake values are not repeated
        leaked = max(s["leaks"][k]["values_found"] for k in SINKS)
        state = ["bad"] * leaked + ["ok"] * (cells - leaked)
    assert len(state) == cells, name
    finder = "PHIZero off" if s["guard"] == "off" else FINDER[s["finder"]]
    return {"id": name, "what": f"{SPEECH[s['speech']]} · {finder}", "cells": state + ["none"] * (18 - cells),
            "leaked": state.count("bad"), "of": cells, "off": s["guard"] == "off", "summary": s}


def spec_cases():
    text = PROOF_DOC.read_text(encoding="utf-8-sig")
    table = text.split("### Shared spec cases", 1)[1].split("###", 1)[0]
    return [(m["finder"].strip(), int(m["p"]), int(m["n"]), int(m["f"]))
            for m in re.finditer(r"^\| (?P<finder>[^|]+) \| (?P<p>\d+) of (?P<n>\d+) \| (?P<f>\d+) \|", table, re.M)]


def gather():
    rows = [run_row(n) for n in GUARDED + CONTROLS]
    azure = [r["summary"]["sent"] for r in rows]
    spec_bytes = sum(int(x) for f in ("spec-deid-add.log", "spec-deid-replace.log")
                     for x in (EVIDENCE / f).read_text(encoding="utf-8-sig").split())
    cost = load("azure-cost.json")
    span = re.search(r"(\d{4})-(\d{2})-(\d{2})\.\.\d{4}-\d{2}-(\d{2})", cost["query"])
    date = re.search(r"^Date: (\d+ \w+ \d{4})", PROOF_DOC.read_text(encoding="utf-8-sig"), re.M)[1]
    spec = spec_cases()
    local = next(c for c in spec if "no Azure" in c[0])
    with_azure = [c for c in spec if c is not local]
    full = [r for r in rows if r["summary"]["guard"] == "on" and r["of"] == 18]
    off = [r for r in rows if r["summary"]["guard"] == "off"]
    assert all(r["leaked"] == 0 for r in rows if r["summary"]["guard"] == "on")
    assert len({(r["leaked"], r["of"], r["summary"]["patients"]) for r in off}) == 1
    shape = {(r["summary"]["patients"], r["summary"]["calls"], r["summary"]["turns"]) for r in full}
    assert len(shape) == 1, shape
    patients, calls, turns = shape.pop()
    months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"]
    return {
        "eyebrow": f"Proof · real Azure services · {date} · fake patients only",
        "hero": (max(r["leaked"] for r in full), full[0]["of"],
                 ["fake patient values reached the AI model, the cloud", f"TTS, the logs or the traces, in each of the {len(full)}",
                  f"guarded runs with {patients} patients ({calls} calls, {turns} turns)."]),
        "side": (off[0]["leaked"], off[0]["of"],
                 ["reached the AI model with PHIZero off",
                  f"(same calls with Azure Speech, {off[0]['summary']['patients']} patient)"]),
        "rows": rows,
        "stats": [
            (f"{local[1]} / {local[2]}", ["shared spec cases,", "local finder"]),
            (f"{min(c[1] for c in with_azure)} / {with_azure[0][2]}",
             ["with Azure de-id;", f"{max(c[3] for c in with_azure)} over-mask, not a leak"]),
            ("$0" if not cost["rows"] else "see cost file",
             ["Azure cost, Cost Management,", f"{int(span[3])}–{int(span[4])} {months[int(span[2]) - 1]}"]),
            (f"{sum(a['stt_audio_seconds'] for a in azure) / 60:.1f} min", ["Azure Speech STT audio,", f"{cost['speech_sku_read']} (free tier)"]),
        ],
        "footer": (f"Azure Speech TTS: {sum(a['cloud_tts_chars'] for a in azure):,} characters.   Azure de-id: "
                   f"{(sum(a['deid_utf8_bytes'] for a in azure) + spec_bytes) / 1e6:.2f} MB of text.   "
                   "Fish Audio was also used for STT and TTS in testing."),
        "source": "Source: docs/proof/evidence in this repository",
        "col2": "SPEECH · FINDER",
        "legend_ok": "caught: not found in model requests, cloud TTS, logs or traces",
        "hero_where": "each guarded run with Azure Speech and Azure de-identification",
    }


def svg(d, t):
    w, pad = 1200, 56
    out = []
    add = out.append

    def text(x, y, s, size, color, family=SANS, weight=400, anchor="start", spacing=0):
        ls = f' letter-spacing="{spacing}"' if spacing else ""
        add(f'<text x="{x}" y="{y}" font-family="{family}" font-size="{size}" font-weight="{weight}" fill="{color}" '
            f'text-anchor="{anchor}"{ls}>{escape(s)}</text>')

    rows = d["rows"]
    grid_top, row_h, gap = 380, 46, 16
    last_row = grid_top + (len(rows) - 1) * row_h + gap
    legend_y = last_row + 62
    rule2 = legend_y + 30
    stats_y = rule2 + 64
    footer_y = stats_y + 88
    h = footer_y + 56

    text(pad, 72, d["eyebrow"].upper(), 16, t["muted"], weight=600, spacing=1.6)
    # hero: the guarded result
    n, of, lines = d["hero"]
    add(f'<text x="{pad - 4}" y="196" font-family="{SANS}" font-size="120" font-weight="700" letter-spacing="-3" fill="{t["ink"]}">'
        f'<tspan fill="{t["ok"]}">{n}</tspan> of {of}</text>')
    for i, line in enumerate(lines):
        text(pad, 240 + i * 30, line, 22, t["ink"])
    # side: the control
    n, of, lines = d["side"]
    sx = 760
    add(f'<text x="{sx}" y="160" font-family="{SANS}" font-size="72" font-weight="700" letter-spacing="-1.5" fill="{t["bad"]}">{n} of {of}</text>')
    text(sx, 200, lines[0], 20, t["ink"])
    text(sx, 228, lines[1], 18, t["muted"])
    add(f'<line x1="{pad}" y1="312" x2="{w - pad}" y2="312" stroke="{t["rule"]}" stroke-width="1"/>')

    # value grid: one square per fake value, three patients of six values each
    cx, cell, step, group = 620, 18, 23, 151
    text(pad, 350, "RUN", 14, t["muted"], weight=600, spacing=1.4)
    text(240, 350, d["col2"], 14, t["muted"], weight=600, spacing=1.4)
    for p in range(3):
        text(cx + p * group, 350, f"PATIENT {p}", 14, t["muted"], weight=600, spacing=1.4)
    text(w - pad, 350, "REACHED", 14, t["muted"], weight=600, anchor="end", spacing=1.4)
    for i, r in enumerate(rows):
        y = grid_top + i * row_h + (gap if r["off"] else 0)
        text(pad, y + 14, r["id"], 18, t["ink"], family=MONO)
        text(240, y + 14, r["what"], 18, t["bad"] if r["off"] else t["muted"])
        for k, state in enumerate(r["cells"]):
            x = cx + (k // 6) * group + (k % 6) * step
            if state == "none":
                add(f'<rect x="{x + 0.75}" y="{y + 0.75}" width="{cell - 1.5}" height="{cell - 1.5}" rx="4" fill="none" '
                    f'stroke="{t["empty"]}" stroke-width="1.5" stroke-dasharray="3 3"/>')
            else:
                add(f'<rect x="{x}" y="{y}" width="{cell}" height="{cell}" rx="4" fill="{t[state]}"/>')
        text(w - pad, y + 15, f"{r['leaked']} / {r['of']}", 22, t["bad"] if r["leaked"] else t["ok"], weight=700, anchor="end")
    # legend
    lx = pad
    for state, label in (("ok", d["legend_ok"]),
                         ("bad", "reached the AI model"), ("none", "not in this run")):
        if state == "none":
            add(f'<rect x="{lx + 0.75}" y="{legend_y - 13.25}" width="12.5" height="12.5" rx="3" fill="none" stroke="{t["empty"]}" '
                f'stroke-width="1.5" stroke-dasharray="3 3"/>')
        else:
            add(f'<rect x="{lx}" y="{legend_y - 14}" width="14" height="14" rx="3" fill="{t[state]}"/>')
        text(lx + 22, legend_y, label, 16, t["muted"])
        lx += 22 + len(label) * 8.2 + 34
    add(f'<line x1="{pad}" y1="{rule2}" x2="{w - pad}" y2="{rule2}" stroke="{t["rule"]}" stroke-width="1"/>')
    # stats
    col = (w - 2 * pad) / len(d["stats"])
    for i, (big, label) in enumerate(d["stats"]):
        x = pad + i * col
        text(x, stats_y, big, 46, t["ink"], weight=700, spacing=-1)
        for j, line in enumerate(label):
            text(x, stats_y + 32 + j * 22, line, 17, t["muted"])
    text(pad, footer_y, d["footer"], 17, t["ink"])
    text(pad, footer_y + 26, d["source"], 15, t["muted"])

    alt = (f"PHIZero proof card. {d['hero'][0]} of {d['hero'][1]} fake patient values reached the AI model, cloud TTS, logs or traces "
           f"in {d['hero_where']}; {d['side'][0]} of {d['side'][1]} reached the model with PHIZero off.")
    head = (f'<svg xmlns="http://www.w3.org/2000/svg" width="{w}" height="{h}" viewBox="0 0 {w} {h}" role="img" '
            f'aria-labelledby="t">\n<title id="t">{escape(alt)}</title>\n'
            f'<rect x="0.5" y="0.5" width="{w - 1}" height="{h - 1}" rx="20" fill="{t["bg"]}" stroke="{t["edge"]}"/>')
    return head + "\n" + "\n".join(out) + "\n</svg>\n"


def main():
    d = gather()
    OUT.mkdir(parents=True, exist_ok=True)
    for name, theme in THEMES.items():
        path = OUT / f"proof-card-{name}.svg"
        path.write_text(svg(d, theme), encoding="utf-8", newline="\n")
        print(f"wrote {path.relative_to(ROOT)}")
    print(d["footer"])


if __name__ == "__main__":
    main()
