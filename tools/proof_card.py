"""Draw the README proof images from the evidence files in this repository.

Reads docs/proof/evidence/azure-*/summary.json and values.json, azure-cost.json, the spec-case logs and the
spec-case table in docs/proof/azure-and-fish-audio.md (the Azure card); docs/proof/evidence-v05/tricks.json
(the trick card); tests/PHIZero.Tests/V05Tests.cs, src/PHIZero.Redis/RedisVaultStore.cs and CHANGELOG.md
(the shared-vault card); docs/proof/evidence-compare/ (the PHIZero vs Azure de-id card). Writes
docs/assets/{proof-card,tricks,shared-vault,vs-azure-deid}-{light,dark}.svg. No number in an image is typed by
hand. Drawing is in tools/proof_draw.py. Standard library only; run from the repository root:

    python tools/proof_card.py
"""
import json
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from proof_draw import INNER, MIN, PAD, THEMES, Svg, W, before_after_card, compare_card, rows_card  # noqa: E402

ROOT = Path(__file__).resolve().parent.parent
EVIDENCE = ROOT / "docs" / "proof" / "evidence"
COMPARE = ROOT / "docs" / "proof" / "evidence-compare"
PROOF_DOC = ROOT / "docs" / "proof" / "azure-and-fish-audio.md"
OUT = ROOT / "docs" / "assets"

# The card shows the Azure runs. The Fish Audio runs (STT and TTS for testing) are in the full report only.
GUARDED = ["azure-deid-only", "azure-deid", "azure-local-1p"]
CONTROLS = ["azure-off"]
NAME = {"azure-deid-only": "PHIZero rules + Azure de-id", "azure-deid": "PHIZero + Azure de-id",
        "azure-local-1p": "PHIZero, local finder", "azure-off": "PHIZero off"}
FINDER = {"local": "Local finder (rules + NER) on this computer", "local+azure": "Local finder and Azure de-id together",
          "azure": "Rules, with Azure de-id in place of the local NER"}
SINKS = ["llm_requests", "cloud_tts", "logs", "traces"]
MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"]


def load(path):
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def run_row(name):
    s = load(EVIDENCE / name / "summary.json")
    of = s["patients"] * 6
    values = load(EVIDENCE / name / "values.json")
    if isinstance(values, list):  # guarded runs: one entry per value, "-" means not found in that sink
        leaked = sum(any(v[k] != "-" for k in SINKS) for v in values)
        assert len(values) == of, name
    else:  # PHIZero-off runs keep counts only, so the fake values are not repeated
        leaked = max(s["leaks"][k]["values_found"] for k in SINKS)
    off = s["guard"] == "off"
    what = (f"Control run, {s['patients']} patient, {s['turns']} turns" if off
            else FINDER[s["finder"]] + f", {s['patients']} patient{'s' if s['patients'] > 1 else ''}")
    return {"id": name, "name": NAME[name], "what": what, "leaked": leaked, "of": of, "off": off, "summary": s,
            "figure": f"{leaked} of {of}", "color": "leak" if leaked else "safe", "parts": [(leaked / of, "leak")]}


def spec_cases():
    text = PROOF_DOC.read_text(encoding="utf-8-sig")
    table = text.split("### Shared spec cases", 1)[1].split("###", 1)[0]
    return [(m["finder"].strip(), int(m["p"]), int(m["n"]), int(m["f"]))
            for m in re.finditer(r"^\| (?P<finder>[^|]+) \| (?P<p>\d+) of (?P<n>\d+) \| (?P<f>\d+) \|", table, re.M)]


def azure_card(t):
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
    off = next(r for r in rows if r["off"])
    assert all(r["leaked"] == 0 for r in rows if not r["off"])
    shape = {(r["summary"]["patients"], r["summary"]["calls"], r["summary"]["turns"]) for r in full}
    assert len(shape) == 1, shape
    patients, calls, turns = shape.pop()
    worst = max(r["leaked"] for r in full)
    return rows_card(
        t, "fake patient values got out with PHIZero on",
        f"Real Azure Speech and Azure de-identification, {date}. Each guarded run: {patients} fake patients, {calls} calls, "
        f"{turns} turns. Checked: the AI model, the cloud voice, the logs and the traces.",
        rows,
        figures=[
            (f"{local[1]} of {local[2]}", "ink", "shared spec cases pass, local finder"),
            (f"{min(c[1] for c in with_azure)} of {with_azure[0][2]}", "ink",
             f"with Azure de-id: {max(c[3] for c in with_azure)} clinic name masked by mistake"),
            ("$0" if not cost["rows"] else "see file", "ink", f"Azure cost, {int(span[3])} to {int(span[4])} {MONTHS[int(span[2]) - 1]}"),
            (f"{sum(a['stt_audio_seconds'] for a in azure) / 60:.1f} min", "ink", f"speech heard by Azure, {cost['speech_sku_read']} free tier"),
        ],
        foot=[f"Azure text to speech: {sum(a['cloud_tts_chars'] for a in azure):,} characters. Azure de-id: "
              f"{(sum(a['deid_utf8_bytes'] for a in azure) + spec_bytes) / 1e6:.2f} MB of text. "
              "Fish Audio was also used for STT and TTS in testing.", "Source: docs/proof/evidence"],
        hero=(f"{worst} of {full[0]['of']}", "safe" if worst == 0 else "leak"),
        alt=(f"PHIZero for .NET with real Azure services: {worst} of {full[0]['of']} fake patient values got out in each guarded "
             f"run; {off['leaked']} of {off['of']} with PHIZero off."))


def vault_card(t):
    test = (ROOT / "tests/PHIZero.Tests/V05Tests.cs").read_text(encoding="utf-8")
    store = (ROOT / "src/PHIZero.Redis/RedisVaultStore.cs").read_text(encoding="utf-8")
    changelog = (ROOT / "CHANGELOG.md").read_text(encoding="utf-8")
    body = test.split("public void RedisStoreSharedSealedExpiringPurged", 1)[1].split("static void TwoCopiesShareTokensConcurrent", 1)
    copies = body[0].count("ConnectionMultiplexer.Connect(")
    values = int(re.search(r"Enumerable\.Range\(0, (\d+)\)", body[1])[1])
    assert "AES-256-GCM" in changelog and "HMACSHA256" in store and "ScriptEvaluate" in store
    c = Svg(t)
    y = c.head(f"{copies} app copies, 1 shared vault",
               "Before v0.5 each copy kept its own tokens, so copy B could not put back a name that copy A masked.")
    bw = (INNER - 20) / copies
    for i in range(copies):  # the copies, side by side, each joined to the store below
        x = PAD + i * (bw + 20)
        c.rect(x, y, bw, 92, "panel", 12)
        c.text(x + 22, y + 40, f"App copy {'AB'[i]}", 25, "ink", weight=600)
        c.text(x + 22, y + 72, "masks and restores", 23, "muted")
        c.rect(x + bw / 2 - 2, y + 92, 4, 36, "muted")
    y += 128
    facts = ["Values sealed with AES-256-GCM", "Keys are HMAC-SHA-256 hashes", "One Lua script makes each token",
             "Expires, and is wiped at session end"]
    h = 104 + len(facts) * 36
    c.rect(PAD, y, INNER, h, "panel", 12)
    c.text(PAD + 22, y + 42, "One shared store", 25, "ink", weight=600)
    c.text(PAD + 22, y + 74, "any Redis-compatible server", 23, "muted")
    for k, f in enumerate(facts):
        assert c.para(PAD + 22, y + 118 + k * 36, f, 23, "ink", width=INNER - 44) <= y + 118 + k * 36 + 32, f
    y += h + 24
    y = c.figures(y, [(f"{values} of {values}", "safe", f"tokens the same on both copies, {values} values made at once "
                                                        "by 2 connections, in the CI test on a Valkey server")], cols=1)
    y = c.foot(y + 6, ["Source: tests/PHIZero.Tests/V05Tests.cs"])
    return c.svg(y + 14, f"Shared vault: {copies} app copies use one locked store; {values} of {values} tokens matched in the test.")


SHORT = {"trick-spelled-letters-dashes": "Letters with dashes", "trick-spelled-letters-spaces-and-dots": "Letters, spaces or dots",
         "trick-nato-alphabet": "NATO alphabet", "trick-reversed": "Said backwards", "trick-digits-one-by-one": "Digits one by one",
         "trick-digits-split-over-sentences": "Digits over sentences", "trick-letters-split-over-sentences": "Letters over sentences",
         "trick-everyday-letters-kept": "Everyday letters kept", "stream-name-split-across-chunks": "Stream: name in pieces",
         "stream-token-split-across-chunks": "Stream: token in pieces",
         "stream-spelled-name-across-sentence-ends": "Stream: one letter a sentence",
         "stream-number-across-sentence-ends": "Stream: number over sentences"}
FAIL = {"leak", "no stream API"}


def tricks_card(t, side, spec_path):
    ev = load(ROOT / "docs/proof/evidence-v05/tricks.json")["cases"]
    if spec_path:  # the .NET repo fetches spec/ at build time, so it checks the ids only when given a path
        ids = re.findall(r"^  - id: (\S+)", Path(spec_path).read_text(encoding="utf-8"), re.M)
        assert [c["id"] for c in ev] == ids, "tricks.json and spec/cases/tricks.yaml list different cases"
    before = sum(c[f"{side}_before"] in FAIL for c in ev)
    after = sum(c["after"] != "pass" for c in ev)
    nostream = sum(c[f"{side}_before"] == "no stream API" for c in ev)
    lang = {"python": "Python", "dotnet": ".NET"}[side]

    def word(bad):
        return ("leaks", "leak") if bad else ("safe", "muted")
    return before_after_card(
        t, f"Trick tests: {before} of {len(ev)} leaked before v0.5, {after} now",
        f"A name or number said letter by letter, backwards, in NATO words, or cut across sentences or stream pieces. "
        f"{lang}, {len(ev)} shared spec cases.",
        [(f"{before} of {len(ev)}", "leak" if before else "safe", "leaked before v0.5"),
         (f"{after} of {len(ev)}", "leak" if after else "safe", "leak now")],
        ["Before", "Now"],
        [(SHORT[c["id"]], [word(c[f"{side}_before"] in FAIL), word(c["after"] != "pass")]) for c in ev],
        foot=([f"{nostream} of the cases that leaked had no stream API before v0.5."] if nostream else [])
        + ["Source: spec/cases/tricks.yaml, docs/proof/evidence-v05/tricks.json"],
        alt=f"Trick tests ({lang}): {before} of {len(ev)} failing before v0.5, {after} of {len(ev)} now.")


ENGINES = [("azure", "Azure alone"), ("local", "PHIZero"), ("both", "PHIZero + Azure")]


def compare_data():
    text = load(COMPARE / "compare-text.json")
    tot = text["totals"]
    by = {"azure": tot["azure-redact"], "local": tot["phizero-local"], "both": tot["phizero-local+azure"]}
    runs = {k: load(COMPARE / f"call-{n}" / "summary.json") for k, n in
            (("azure", "azure-plain"), ("local", "azure-local"), ("both", "azure-deid"))}
    eng = text["engines"]
    ms = {"azure": eng["azure-redact"]["median_ms_per_text"], "local": eng["phizero-local"]["median_ms_per_text"],
          "both": eng["phizero-local+azure"]["median_ms_per_text"]}
    extra = text["extra_types_hidden"]
    return text, by, runs, ms, extra


EXTRA = {"azure": "azure-redact", "local": "phizero-local", "both": "phizero-local+azure"}
RUN = {"azure": "azure-plain", "local": "azure-local", "both": "azure-deid"}


def tag_lines(k):
    """Sentences sent to the cloud voice that carry a [tag] in place of a detail, and all sentences spoken."""
    s = load(COMPARE / f"call-{RUN[k]}" / "summary.json")
    sent = (COMPARE / f"call-{RUN[k]}" / "cloud-tts-sent.txt").read_text(encoding="utf-8").splitlines()
    assert len(sent) == s["sent"]["cloud_tts_calls"], k
    return sum(bool(re.search(r"\[[A-Za-z][A-Za-z_]*\d*\]", x)) for x in sent), len(sent) + s["sent"]["local_tts_sentences"]


def call_leaks(s, sinks):
    return max(s["leaks"][k]["values_found"] for k in sinks)


def compare_card_svg(t):
    text, by, runs, ms, extra = compare_data()
    of = {k: runs[k]["leaks"]["llm_requests"]["of"] for k in runs}
    assert len(set(of.values())) == 1, of
    n_of = of["local"]

    def block(question, value, total, good=False, fmt="{v} of {n}"):
        rows = []
        for k, name in ENGINES:
            v, n = value(k), total(k)
            rows.append((name, v / n if n else 0, fmt.format(v=v, n=n), "safe" if good else "leak"))
        return question, rows
    tags = {k: tag_lines(k) for k in runs}  # (spoken sentences with a [tag] in place of the caller's details, all sentences)
    blocks = [
        block("Fake values that reached the AI model", lambda k: runs[k]["leaks"]["llm_requests"]["values_found"], lambda k: n_of),
        block("Fake values in the logs or traces", lambda k: call_leaks(runs[k], ["logs", "traces"]), lambda k: n_of),
        block("Spec cases where a value got through", lambda k: by[k]["cases_with_leak"], lambda k: by[k]["cases"]),
        block("Spec cases with words masked by mistake", lambda k: by[k]["cases_with_overmask"], lambda k: by[k]["cases"]),
        block("Spoken replies that sent a value to the cloud voice", lambda k: by[k]["tts_steps_with_value_to_cloud_tts"],
              lambda k: by[k]["tts_steps"]),
        block("Spoken sentences where the caller hears a [tag], not their details", lambda k: tags[k][0], lambda k: tags[k][1]),
        block("Other kinds of detail hidden (doctor, age, employer and more)", lambda k: extra[EXTRA[k]], lambda k: extra["of"],
              good=True),
    ]
    kinds = text["extra_types"]
    azure_only = ", ".join(x["type"].lower() for x in kinds if x["azure-redact"]["hidden"] and not x["phizero-local"]["hidden"])
    local_only = ", ".join(x["type"] for x in kinds if x["phizero-local"]["hidden"] and not x["azure-redact"]["hidden"])
    lat = max(ms.values())
    blocks.append(("Median time to clean one text",
                   [(name, ms[k] / lat, f"{ms[k]:.0f} ms", "muted") for k, name in ENGINES]))
    return compare_card(
        t, "PHIZero and the Azure de-id service, side by side",
        f"Same fake patients, same calls ({runs['local']['patients']} patients, {runs['local']['turns']} turns) and the same "
        f"{by['local']['cases']} shared spec cases. Azure alone: each text sent on its own, the plain way.",
        blocks,
        foot=[f"Azure found more of the other kinds: {azure_only} (PHIZero alone missed them). "
              + (f"PHIZero alone found {local_only}, which Azure missed. " if local_only else "")
              + "Source: docs/proof/evidence-compare"],
        alt="PHIZero versus Azure de-identification alone, measured on the same fake-patient cases.")


def compare_table():
    """The comparison as a markdown table (python tools/proof_card.py --table), for the README and the proof doc."""
    text, by, runs, ms, extra = compare_data()
    tags = {k: tag_lines(k) for k in runs}
    eng = text["engines"]
    sent = {"azure": eng["azure-redact"]["utf8_bytes_sent_to_azure"], "local": 0,
            "both": eng["phizero-local+azure (Azure part)"]["utf8_bytes_sent_to_azure"]}
    rows = [
        ("Call: fake values that reached the AI model", lambda k: f"{runs[k]['leaks']['llm_requests']['values_found']} of 18"),
        ("Call: fake values in the logs", lambda k: f"{runs[k]['leaks']['logs']['values_found']} of 18"),
        ("Call: fake values in the traces", lambda k: f"{runs[k]['leaks']['traces']['values_found']} of 18"),
        ("Call: fake values in text sent to the cloud voice", lambda k: f"{runs[k]['leaks']['cloud_tts']['values_found']} of 18"),
        ("Call: spoken sentences with a [tag] in place of the caller's details", lambda k: f"{tags[k][0]} of {tags[k][1]}"),
        ("Call: sentences with PHI spoken by the local voice", lambda k: str(runs[k]["sent"]["local_tts_sentences"])),
        ("Call: calls with every turn right", lambda k: f"{runs[k]['calls_all_turns_ok']} of {runs[k]['calls']}"),
        ("Call: de-id calls / text sent to Azure", lambda k: f"{runs[k]['sent']['deid_calls']} / {runs[k]['sent']['deid_utf8_bytes']:,} B"),
        ("Spec cases where a value got through", lambda k: f"{by[k]['cases_with_leak']} of {by[k]['cases']}"),
        ("Spec cases with words masked by mistake", lambda k: f"{by[k]['cases_with_overmask']} of {by[k]['cases']}"),
        ("Spec: spoken replies that sent a value to the cloud voice",
         lambda k: f"{by[k]['tts_steps_with_value_to_cloud_tts']} of {by[k]['tts_steps']}"),
        ("Spec: values put back after the AI", lambda k: f"{by[k]['restore_steps_ok']} of {by[k]['restore_steps']}"),
        ("Other kinds of detail hidden", lambda k: f"{extra[EXTRA[k]]} of {extra['of']}"),
        ("Median time to clean one text", lambda k: f"{ms[k]:.0f} ms"),
        ("Text sent to Azure in the text tests", lambda k: f"{sent[k]:,} B"),
    ]
    out = ["| Measure | " + " | ".join(n for _, n in ENGINES) + " |", "|---|" + "---|" * len(ENGINES)]
    out += [f"| {label} | " + " | ".join(f(k) for k, _ in ENGINES) + " |" for label, f in rows]
    return "\n".join(out)


def main():
    if "--table" in sys.argv:
        print(compare_table())
        return
    OUT.mkdir(parents=True, exist_ok=True)
    cards = {"proof-card": azure_card, "tricks": lambda t: tricks_card(t, "dotnet", None), "shared-vault": vault_card}
    if (COMPARE / "compare-text.json").exists():
        cards["vs-azure-deid"] = compare_card_svg
    for name, draw in cards.items():
        for theme, t in THEMES.items():
            path = OUT / f"{name}-{theme}.svg"
            path.write_text(draw(t), encoding="utf-8", newline="\n")
            print(f"wrote {path.relative_to(ROOT)}")


assert W - 2 * PAD == INNER and MIN >= 23

if __name__ == "__main__":
    main()
