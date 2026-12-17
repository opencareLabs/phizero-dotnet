"""Draw the README proof images from the evidence files in this repository.

Reads docs/proof/evidence/azure-*/summary.json and values.json, azure-cost.json, the spec-case logs and the
spec-case table in docs/proof/azure-and-fish-audio.md (the Azure card); docs/proof/evidence-v05/tricks.json
(the trick card); tests/PHIZero.Tests/V05Tests.cs, src/PHIZero.Redis/RedisVaultStore.cs and CHANGELOG.md
(the shared-vault card). Writes docs/assets/{proof-card,tricks,shared-vault}-{light,dark}.svg. No number in an
image is typed by hand. Standard library only; run from the repository root:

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
FINDER = {"local": "local finder (rules + NER)", "local+azure": "local finder + Azure de-id", "azure": "rules + Azure de-id"}
SINKS = ["llm_requests", "cloud_tts", "logs", "traces"]


def load(path):
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def run_row(name):
    s = load(EVIDENCE / name / "summary.json")
    cells = s["patients"] * 6
    values = load(EVIDENCE / name / "values.json")
    if isinstance(values, list):  # guarded runs: one entry per value, "-" means not found in that sink
        state = ["bad" if any(v[k] != "-" for k in SINKS) else "ok" for v in values]
    else:  # PHIZero-off runs keep counts only, so the fake values are not repeated
        leaked = max(s["leaks"][k]["values_found"] for k in SINKS)
        state = ["bad"] * leaked + ["ok"] * (cells - leaked)
    assert len(state) == cells, name
    off = s["guard"] == "off"
    what = f"PHIZero off, {s['patients']} patient" if off else FINDER[s["finder"]] + (f", {s['patients']} patient" if s["patients"] == 1 else "")
    return {"id": name, "what": what, "cells": state + ["none"] * (18 - cells), "leaked": state.count("bad"), "of": cells,
            "off": off, "summary": s}


def spec_cases():
    text = PROOF_DOC.read_text(encoding="utf-8-sig")
    table = text.split("### Shared spec cases", 1)[1].split("###", 1)[0]
    return [(m["finder"].strip(), int(m["p"]), int(m["n"]), int(m["f"]))
            for m in re.finditer(r"^\| (?P<finder>[^|]+) \| (?P<p>\d+) of (?P<n>\d+) \| (?P<f>\d+) \|", table, re.M)]


def hero():
    rows = [run_row(n) for n in GUARDED + CONTROLS]
    azure = [r["summary"]["sent"] for r in rows]
    spec_bytes = sum(int(x) for f in ("spec-deid-add.log", "spec-deid-replace.log")
                     for x in (EVIDENCE / f).read_text(encoding="utf-8-sig").split())
    cost = load(EVIDENCE / "azure-cost.json")
    span = re.search(r"(\d{4})-(\d{2})-(\d{2})\.\.\d{4}-\d{2}-(\d{2})", cost["query"])
    date = re.search(r"^Date: (\d+ \w+ \d{4})", PROOF_DOC.read_text(encoding="utf-8-sig"), re.M)[1]
    spec = spec_cases()
    local = next(c for c in spec if "no Azure" in c[0])
    with_azure = [c for c in spec if c is not local]
    full = [r for r in rows if not r["off"] and r["of"] == 18]
    off = [r for r in rows if r["off"]][0]
    assert all(r["leaked"] == 0 for r in rows if not r["off"])
    shape = {(r["summary"]["patients"], r["summary"]["calls"], r["summary"]["turns"]) for r in full}
    assert len(shape) == 1, shape
    patients, calls, turns = shape.pop()
    months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"]
    return {
        "title": (f"PHIZero for .NET proof with real Azure services: {full[0]['leaked']} of {full[0]['of']} fake patient values "
                  f"got out in each guarded run; {off['leaked']} of {off['of']} with PHIZero off."),
        "eyebrow": f"Proof · Azure Speech and Azure de-identification · {date} · fake patients only",
        "hero": (max(r["leaked"] for r in full), full[0]["of"],
                 f"fake patient values reached the AI model, the cloud TTS, the logs or the traces. {len(full)} guarded runs, "
                 f"{patients} patients, {calls} calls and {turns} turns each."),
        "side": (off["leaked"], off["of"], f"reached the AI model with PHIZero off ({off['summary']['turns']} turns, 1 patient)."),
        "rows": rows,
        "legend": [("ok", "caught"), ("bad", "reached the AI model"), ("none", "not in this run")],
        "stats": [
            (f"{local[1]} / {local[2]}", "shared spec cases, local finder"),
            (f"{min(c[1] for c in with_azure)} / {with_azure[0][2]}",
             f"with Azure de-id; {max(c[3] for c in with_azure)} over-mask, not a leak"),
            ("$0" if not cost["rows"] else "see cost file",
             f"Azure cost, {int(span[3])}–{int(span[4])} {months[int(span[2]) - 1]}"),
            (f"{sum(a['stt_audio_seconds'] for a in azure) / 60:.1f} min", f"Azure Speech STT audio, {cost['speech_sku_read']} (free tier)"),
        ],
        "footer": (f"Azure Speech TTS: {sum(a['cloud_tts_chars'] for a in azure):,} characters. Azure de-id: "
                   f"{(sum(a['deid_utf8_bytes'] for a in azure) + spec_bytes) / 1e6:.2f} MB of text. "
                   "Fish Audio was also used for STT and TTS in testing."),
        "source": "docs/proof/evidence",
    }


def shared_vault(t):
    test = (ROOT / "tests/PHIZero.Tests/V05Tests.cs").read_text(encoding="utf-8")
    store = (ROOT / "src/PHIZero.Redis/RedisVaultStore.cs").read_text(encoding="utf-8")
    changelog = (ROOT / "CHANGELOG.md").read_text(encoding="utf-8")
    body = test.split("public void RedisStoreSharedSealedExpiringPurged", 1)[1].split("static void TwoCopiesShareTokensConcurrent", 1)
    copies = body[0].count("ConnectionMultiplexer.Connect(")
    values = int(re.search(r"Enumerable\.Range\(0, (\d+)\)", body[1])[1])
    assert "AES-256-GCM" in changelog and "HMACSHA256" in store and "ScriptEvaluate" in store
    c = Card(t)
    y = c.eyebrow(58, "Shared vault · PHIZero.Redis · v0.5") + 70
    c.text(PAD, y, f"{copies} app copies, 1 locked store", 40, "ink", weight=700, spacing=-1)
    y = c.para(PAD, y + 42, "Before v0.5 each copy kept its own tokens, so copy B could not unmask copy A's [NAME_1].",
               MIN_FONT, "muted") + 20
    bw = (INNER - 24) / 2
    for i in range(copies):
        x = PAD + i * (bw + 24)
        c.out.append(f'<rect x="{x:.0f}" y="{y:.0f}" width="{bw:.0f}" height="116" rx="14" fill="{t["panel"]}" stroke="{t["edge"]}" stroke-width="2"/>')
        c.text(x + 20, y + 42, f"App copy {'AB'[i]}", 26, "ink", weight=700)
        c.out.append(f'<rect x="{x + 20:.0f}" y="{y + 60:.0f}" width="132" height="38" rx="8" fill="{t["ok"]}"/>')
        c.text(x + 86, y + 87, "[NAME_1]", MIN_FONT, "bg", weight=700, family=MONO, anchor="middle")
        mid = x + bw / 2
        c.out.append(f'<line x1="{mid:.0f}" y1="{y + 116:.0f}" x2="{mid:.0f}" y2="{y + 168:.0f}" stroke="{t["muted"]}" stroke-width="3"/>')
    y += 168
    lines = ["Values sealed with AES-256-GCM", "Keys are HMAC-SHA-256, never the raw value", "One Lua script makes each token",
             "Expires with a TTL; purged at session end"]
    h = 70 + len(lines) * 40
    c.out.append(f'<rect x="{PAD}" y="{y:.0f}" width="{INNER}" height="{h}" rx="14" fill="none" stroke="{t["ok"]}" stroke-width="3"/>')
    c.text(PAD + 20, y + 44, "One shared store (any Redis-compatible server)", MIN_FONT + 1, "ink", weight=700)
    for k, line in enumerate(lines):
        c.mark(PAD + 22, y + 66 + k * 40, "ok", 18, True)
        c.text(PAD + 52, y + 83 + k * 40, line, MIN_FONT, "muted")
    y += h + 30
    c.text(PAD, y + 40, f"{values} / {values}", 56, "ok", weight=700, spacing=-1.5)
    y = c.para(PAD, y + 80, f"same tokens on both copies: {values} values made from {copies} connections at the same time, "
                            "in the CI test against a Valkey server.", MIN_FONT, "ink") + 4
    y = c.para(PAD, y, "tests/PHIZero.Tests/V05Tests.cs", MIN_FONT, "muted", family=MONO)
    return c.svg(y + 22, f"Shared vault: {copies} app copies use one locked store; {values} of {values} tokens matched in the test.")


SHORT = {"trick-spelled-letters-dashes": "Letters with dashes", "trick-spelled-letters-spaces-and-dots": "Letters, spaces or dots",
         "trick-nato-alphabet": "NATO alphabet", "trick-reversed": "Reversed", "trick-digits-one-by-one": "Digits one by one",
         "trick-digits-split-over-sentences": "Digits over sentences", "trick-letters-split-over-sentences": "Letters over sentences",
         "trick-everyday-letters-kept": "Everyday letters kept", "stream-name-split-across-chunks": "Stream: name in chunks",
         "stream-token-split-across-chunks": "Stream: token in chunks",
         "stream-spelled-name-across-sentence-ends": "Stream: letter per sentence",
         "stream-number-across-sentence-ends": "Stream: number over sentences"}
FAIL = {"leak", "no stream API"}


def tricks(side, spec_path):
    ev = load(ROOT / "docs/proof/evidence-v05/tricks.json")["cases"]
    if spec_path:  # the .NET repo fetches spec/ at build time, so it checks the ids only when given a path
        ids = re.findall(r"^  - id: (\S+)", Path(spec_path).read_text(encoding="utf-8"), re.M)
        assert [c["id"] for c in ev] == ids, "tricks.json and spec/cases/tricks.yaml list different cases"
    before = sum(c[f"{side}_before"] in FAIL for c in ev)
    after = sum(c["after"] != "pass" for c in ev)
    nostream = sum(c[f"{side}_before"] == "no stream API" for c in ev)
    lang = {"python": "Python", "dotnet": ".NET"}[side]
    foot = f"{nostream} of the failing cases had no stream API before v0.5. " if nostream else ""
    return {
        "title": f"Trick tests ({lang}): {before} of {len(ev)} failing before v0.5, {after} of {len(ev)} now.",
        "eyebrow": f"Trick tests · {len(ev)} shared spec cases · {lang} before and after v0.5",
        "heads": [(f"{before} of {len(ev)}", "bad", "failing before v0.5"), (f"{after} of {len(ev)}", "ok", "failing now")],
        "cols": ["Before", "Now"],
        "rows": [(SHORT[c["id"]], ["bad" if c[f"{side}_before"] in FAIL else "ok", "ok" if c["after"] == "pass" else "bad"])
                 for c in ev],
        "legend": [("ok", "passes: value masked, or sent to the local voice"), ("bad", "fails: value leaks")],
        "footer": foot + "A value said letter by letter, in NATO words, backwards, or cut across sentences or stream chunks.",
        "source": "spec/cases/tricks.yaml, docs/proof/evidence-v05/tricks.json",
    }


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    save("proof-card", hero_card, hero())
    save("tricks", before_after_card, tricks("dotnet", None))
    for theme, t in THEMES.items():
        (OUT / f"shared-vault-{theme}.svg").write_text(shared_vault(t), encoding="utf-8", newline="\n")


# ---- drawing: one 640-wide column, so it reads at 375 px (every font >= 23 units = 12 px at 343 px wide) ----

W, PAD, MIN_FONT = 640, 32, 23
INNER = W - 2 * PAD
THEMES = {
    "light": {"bg": "#FBF8F2", "edge": "#E2DACB", "ink": "#122220", "muted": "#566B67", "rule": "#DDD5C6",
              "ok": "#0E8F5C", "bad": "#C8372D", "phi": "#A86A12", "empty": "#B9B1A2", "panel": "#F2EDE2"},
    "dark": {"bg": "#0F1E1C", "edge": "#2D4542", "ink": "#F1EADC", "muted": "#9DB3AF", "rule": "#2D4542",
             "ok": "#2BD08F", "bad": "#FF6B5E", "phi": "#F2B544", "empty": "#4A625E", "panel": "#162926"},
}
SANS = "-apple-system, 'Segoe UI', Helvetica, Arial, sans-serif"
MONO = "ui-monospace, SFMono-Regular, Consolas, 'Liberation Mono', monospace"


def text_width(s, size, family=SANS, weight=400):
    # shortcut: average glyph widths, not real font metrics; wrap() leaves a margin for that
    per = 0.61 if family == MONO else (0.58 if weight >= 600 else 0.53)
    return len(s) * size * per


def wrap(s, size, width, family=SANS, weight=400):
    lines, cur = [], ""
    for word in s.split():
        nxt = f"{cur} {word}".strip()
        if cur and text_width(nxt, size, family, weight) > width:
            lines.append(cur)
            cur = word
        else:
            cur = nxt
    return lines + [cur] if cur else lines


class Card:
    def __init__(self, t):
        self.t, self.out = t, []

    def text(self, x, y, s, size, color, weight=400, family=SANS, anchor="start", spacing=0):
        assert size >= MIN_FONT, (s, size)
        ls = f' letter-spacing="{spacing}"' if spacing else ""
        self.out.append(f'<text x="{x:.0f}" y="{y:.0f}" font-family="{family}" font-size="{size}" font-weight="{weight}" '
                        f'fill="{self.t[color]}" text-anchor="{anchor}"{ls}>{escape(s)}</text>')

    def para(self, x, y, s, size, color, width=INNER, weight=400, family=SANS, lh=1.32):
        """Write wrapped lines with their first baseline at y; return the baseline after the last line."""
        for line in wrap(s, size, width, family, weight):
            self.text(x, y, line, size, color, weight, family)
            y += size * lh
        return y

    def eyebrow(self, y, s):
        return self.para(PAD, y, s.upper(), MIN_FONT, "muted", weight=600, lh=1.35)

    def rule(self, y):
        self.out.append(f'<line x1="{PAD}" y1="{y:.0f}" x2="{W - PAD}" y2="{y:.0f}" stroke="{self.t["rule"]}" stroke-width="1.5"/>')

    def mark(self, x, y, state, size=24, round_=False):
        """One value or sentence. ok/bad/phi: filled; none: dashed outline; unheard: solid outline."""
        r = size / 2 if round_ else 5
        if state in ("none", "unheard"):
            dash = ' stroke-dasharray="4 4"' if state == "none" else ""
            self.out.append(f'<rect x="{x + 1:.1f}" y="{y + 1:.1f}" width="{size - 2}" height="{size - 2}" rx="{r - 1}" fill="none" '
                            f'stroke="{self.t["empty" if state == "none" else "muted"]}" stroke-width="2"{dash}/>')
        else:
            self.out.append(f'<rect x="{x:.1f}" y="{y:.1f}" width="{size}" height="{size}" rx="{r}" fill="{self.t[state]}"/>')

    def legend(self, y, items, round_=False):
        for state, label in items:
            self.mark(PAD, y - 20, state, 22, round_)
            y = self.para(PAD + 36, y, label, MIN_FONT, "muted", width=INNER - 36) + 6
        return y

    def stats(self, y, stats):
        col = INNER / 2
        for i in range(0, len(stats), 2):
            bottom = y
            for j, (big, label) in enumerate(stats[i:i + 2]):
                x = PAD + j * col
                self.text(x, y + 40, big, 46, "ink", weight=700, spacing=-1)
                bottom = max(bottom, self.para(x, y + 76, label, MIN_FONT, "muted", width=col - 20))
            y = bottom + 18
        return y

    def svg(self, h, title):
        head = (f'<svg xmlns="http://www.w3.org/2000/svg" width="{W}" height="{h:.0f}" viewBox="0 0 {W} {h:.0f}" role="img" '
                f'aria-labelledby="t">\n<title id="t">{escape(title)}</title>\n'
                f'<rect x="1" y="1" width="{W - 2}" height="{h - 2:.0f}" rx="22" fill="{self.t["bg"]}" stroke="{self.t["edge"]}" stroke-width="2"/>')
        return head + "\n" + "\n".join(self.out) + "\n</svg>\n"


def hero_card(d, t):
    """The leak-scan card: one square per fake value, one row per run."""
    c = Card(t)
    y = c.eyebrow(58, d["eyebrow"]) + 92
    n, of, caption = d["hero"]
    c.out.append(f'<text x="{PAD - 4}" y="{y:.0f}" font-family="{SANS}" font-size="112" font-weight="700" letter-spacing="-3" '
                 f'fill="{t["ink"]}"><tspan fill="{t["ok"]}">{n}</tspan> of {of}</text>')
    y = c.para(PAD, y + 48, caption, 26, "ink") + 22
    n, of, caption = d["side"]
    c.text(PAD, y + 50, f"{n} of {of}", 60, "bad", weight=700, spacing=-1.5)
    y = c.para(PAD, y + 92, caption, MIN_FONT, "muted") + 10
    c.rule(y)
    y += 52
    cell, step, group = 24, 31, 196
    for r in d["rows"]:
        if r["off"]:
            c.rule(y - 26)
            y += 14
        c.text(PAD, y, r["id"], MIN_FONT + 1, "ink", family=MONO)
        c.text(W - PAD, y, f"{r['leaked']} / {r['of']}", 28, "bad" if r["leaked"] else "ok", weight=700, anchor="end")
        y = c.para(PAD, y + 32, r["what"], MIN_FONT, "bad" if r["off"] else "muted", width=INNER - 90)
        for k, state in enumerate(r["cells"]):
            c.mark(PAD + (k // 6) * group + (k % 6) * step, y - 8, state, cell)
        y += 70
    y = c.legend(y, d["legend"])
    c.rule(y + 4)
    y = c.stats(y + 24, d["stats"])
    y = c.para(PAD, y + 26, d["footer"], MIN_FONT, "ink") + 4
    y = c.para(PAD, y, d["source"], MIN_FONT, "muted", family=MONO)
    return c.svg(y + 22, d["title"])


def before_after_card(d, t):
    """Trick cases: failing count before and after, then each case."""
    c = Card(t)
    y = c.eyebrow(58, d["eyebrow"]) + 90
    half = INNER / 2
    for j, (big, color, label) in enumerate(d["heads"]):
        x = PAD + j * half
        c.text(x, y, big, 76, color, weight=700, spacing=-2)
        c.para(x, y + 40, label, MIN_FONT, "muted", width=half - 24)
    y += 112
    c.rule(y)
    y += 50
    cx = [W - PAD - 150, W - PAD - 30]
    for x, h in zip(cx, d["cols"], strict=True):
        c.text(x + 12, y, h, MIN_FONT, "muted", weight=600, anchor="middle")
    y += 46
    for label, states in d["rows"]:
        c.text(PAD, y, label, MIN_FONT + 1, "ink")
        for x, s in zip(cx, states, strict=True):
            c.mark(x, y - 20, s, 24, round_=True)
        y += 44
    y = c.legend(y + 8, d["legend"], round_=True)
    y = c.para(PAD, y + 20, d["footer"], MIN_FONT, "ink") + 4
    y = c.para(PAD, y, d["source"], MIN_FONT, "muted", family=MONO)
    return c.svg(y + 22, d["title"])


def save(name, draw, d):
    for theme, t in THEMES.items():
        path = OUT / f"{name}-{theme}.svg"
        path.write_text(draw(d, t), encoding="utf-8", newline="\n")
        print(f"wrote {path.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
