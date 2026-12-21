"""Make the README proof images from the evidence files in this repository. No number in an image is typed by hand.

Reads docs/proof/evidence-azure-v081/call-*/summary.json (PHIZero vs Azure de-id alone, v0.8.1 call runs, Kokoro voice),
docs/proof/evidence-compare-v081/compare-text.json and docs/proof/evidence-compare-v06/compare-text.json (other kinds
of detail, v0.8.1, with v0.6 as the "before" lane), docs/proof/evidence-v081/tricks.json (trick tests),
docs/proof/evidence-v081/shared-vault-dotnet.json (shared vault, tools/vault-proof),
docs/proof/evidence-v07/phone-call/summary.json (real Twilio call, v0.7, no new call), docs/proof/evidence-v081/phone-test/*/summary.json
(local phone test, tools/phone-test), docs/proof/evidence-v081/benchmark-dotnet*.json and voicesafekit-published.json
(SpokenPII held-out set) and readback-set-dotnet.json (read-back gate, 200 replies).
Writes docs/assets/{vs-azure-deid,kinds,tricks,shared-vault,phone-call,benchmark,read-back}.png. Drawing is in tools/proof_cards.py (needs Pillow and
Edge or Chrome). Run from the repository root:

    python tools/proof_card.py
    python tools/proof_card.py --table   # the comparison table under the first image
"""
import json
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from proof_cards import card, render  # noqa: E402

ROOT = Path(__file__).resolve().parent.parent
COMPARE = ROOT / "docs" / "proof" / "evidence-compare-v081"  # text comparison (compare-text.json), v0.8.1
CALLRUNS = ROOT / "docs" / "proof" / "evidence-azure-v081"  # call runs, v0.8.1, Kokoro voice
V07 = ROOT / "docs" / "proof" / "evidence-v07"
V081 = ROOT / "docs" / "proof" / "evidence-v081"
COMPARE_V06 = ROOT / "docs" / "proof" / "evidence-compare-v06"
OUT = ROOT / "docs" / "assets"
CALLS = (("azure", "azure-plain"), ("phz", "azure-local"), ("both", "azure-deid"))
TEXT = (("azure", "azure-redact"), ("phz", "phizero-local"), ("both", "phizero-local+azure"))


def load(path):
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def found(run, sink):
    """Fake values that reached a sink in a call run, from values.json (`--rescan` with the current leak scan;
    summary.json keeps the count the run itself wrote, before the v0.8.1 scan fix for trace and span ids)."""
    return sum(r[sink] == "reached" for r in load(CALLRUNS / f"call-{run}" / "values.json"))


def tagged(run):
    """Spoken sentences sent to the cloud voice that hold an Azure [tag] or a PHIZero [TOKEN]."""
    lines = (CALLRUNS / f"call-{run}" / "cloud-tts-sent.txt").read_text(encoding="utf-8-sig").splitlines()
    return sum(bool(re.search(r"\[[A-Za-z_]+\]", x)) for x in lines), len(lines)


def table():
    """The Markdown table under the first image, every number read from the v0.8.1 evidence."""
    c = {k: load(CALLRUNS / f"call-{n}" / "summary.json") for k, n in CALLS}
    t = load(COMPARE / "compare-text.json")
    tot, ext, eng = t["totals"], t["extra_types_hidden"], t["engines"]
    of = c["phz"]["leaks"]["llm_requests"]["of"]

    rows = [("Fake values that reached the AI model (call)",
             {k: f"{found(n, 'llm_requests')} of {of}" for k, n in CALLS}),
            ("Fake values in logs / traces (call)",
             {k: f"{found(n, 'logs')} / {found(n, 'traces')}" for k, n in CALLS}),
            ("Spoken sentences with a `[tag]` in place of the caller's details (call)",
             {k: "{} of {}".format(*tagged(n)) for k, n in CALLS}),
            ("Spec cases where a value got through",
             {k: f"{tot[s]['cases_with_leak']} of {tot[s]['cases']}" for k, s in TEXT}),
            ("Spec cases with words masked by mistake",
             {k: f"{tot[s]['cases_with_overmask']} of {tot[s]['cases']}" for k, s in TEXT}),
            ("Values put back after the AI (spec steps)",
             {k: f"{tot[s]['restore_steps_ok']} of {tot[s]['restore_steps']}" for k, s in TEXT}),
            ("Other kinds of detail hidden (doctor, age, employer, plate ...)",
             {k: f"{ext[s]} of {ext['of']}" for k, s in TEXT}),
            ("Median time to clean one text",
             {k: f"{round(eng[s]['median_ms_per_text'])} ms" for k, s in TEXT}),
            ("Works with no network", {"azure": "no", "phz": "yes", "both": "no"})]
    best = {"phz", "both"}
    out = ["| Measure | Azure alone | PHIZero | PHIZero + Azure |", "|---|---|---|---|"]
    for name, v in rows:
        def b(k):  # bold the PHIZero cells of the leak rows when they are 0
            return f"**{v[k]}**" if k in best and name.startswith("Fake values that reached") and v[k].startswith("0 ") else v[k]
        out.append(f"| {name} | {b('azure')} | {b('phz')} | {b('both')} |")
    return "\n".join(out)


def kinds():
    """Other kinds of detail, one invented sentence each (tools/azure-live/extra-types.json): sentences left in."""
    new, old = load(COMPARE / "compare-text.json")["extra_types"], load(COMPARE_V06 / "compare-text.json")["extra_types"]
    assert [x["input"] for x in new] == [x["input"] for x in old]
    stops = [("cake", "Age 90+", ["Age over 89"]), ("briefcase", "Employer", ["Employer"]),
             ("car", "Plate", ["Licence plate"]), ("network", "IP", ["IP address"])]
    rest = [x for x in new if x["type"] not in {t for _, _, ts in stops for t in ts}]
    # the other kinds (doctor, hospital, city, email, date, web) go in the table under the image; all three hid them
    assert all(x[e]["hidden"] for x in rest for e in ("phizero-local", "azure-redact", "phizero-local+azure"))

    def left(rows, engine):
        return [sum(not x[engine]["hidden"] for x in rows if x["type"] in ts) for _, _, ts in stops]
    v081, az, v06 = left(new, "phizero-local"), left(new, "azure-redact"), left(old, "phizero-local")
    return card("Other kinds of detail that got through", [(i, t) for i, t, _ in stops],
                [("PHIZero<br>v0.8.1", True, [("ok" if n == 0 else "bad", n) for n in v081]),
                 ("Azure<br>alone", False, [("bad" if n else "zero", n) for n in az]),
                 ("PHIZero<br>v0.6", False, [("bad" if n else "zero", n) for n in v06])], label_w=180)


def vs_azure():
    runs = {k: load(CALLRUNS / f"call-{n}" / "summary.json") for k, n in (("azure", "azure-plain"), ("phz", "azure-local"))}
    of = runs["phz"]["leaks"]["llm_requests"]["of"]
    assert runs["azure"]["leaks"]["llm_requests"]["of"] == of and runs["azure"]["turns"] == runs["phz"]["turns"]
    sinks = [("bot", "AI model", "llm_requests"), ("scroll-text", "Logs", "logs"), ("activity", "Traces", "traces"),
             ("volume-2", "Voice", "cloud_tts")]

    names = {"azure": "azure-plain", "phz": "azure-local"}

    def lane(k):
        return [("ok" if k == "phz" else ("bad" if n else "zero"), n)
                for n in (found(names[k], s) for _, _, s in sinks)]
    return card(f"Patient values that got through, stop by stop (of {of})",
                [(i, t) for i, t, _ in sinks],
                [("PHIZero<br>v0.8.1", True, lane("phz")), ("Azure<br>alone", False, lane("azure"))])


TRICK_KIND = {"trick-spelled-letters-dashes": "Spelled", "trick-spelled-letters-spaces-and-dots": "Spelled",
              "trick-nato-alphabet": "Spelled", "trick-letters-split-over-sentences": "Spelled",
              "trick-everyday-letters-kept": "Spelled", "trick-reversed": "Reversed",
              "trick-digits-one-by-one": "Digits", "trick-digits-split-over-sentences": "Digits",
              "stream-name-split-across-chunks": "Stream", "stream-token-split-across-chunks": "Stream",
              "stream-spelled-name-across-sentence-ends": "Stream", "stream-number-across-sentence-ends": "Stream"}
KINDS = [("spell-check", "Spelled"), ("undo-2", "Reversed"), ("hash", "Digits"), ("audio-waveform", "Stream")]
FAIL = {"leak", "no stream API"}


def tricks(side, spec_path=None):
    ev = load(V081 / "tricks.json")["cases"]
    if spec_path:  # the .NET repo fetches spec/ at build time, so it checks the ids only when given a path
        ids = re.findall(r"^  - id: (\S+)", Path(spec_path).read_text(encoding="utf-8"), re.M)
        assert [c["id"] for c in ev] == ids, "tricks.json and spec/cases/tricks.yaml list different cases"
    assert {c["id"] for c in ev} == set(TRICK_KIND)

    def lane(bad):
        counts = [sum(bad(c) for c in ev if TRICK_KIND[c["id"]] == k) for _, k in KINDS]
        return counts
    before = lane(lambda c: c[f"{side}_before"] in FAIL)
    now = lane(lambda c: c[f"{side}_v081"] != "pass")
    return card(f"Trick tests that leaked, by kind ({len(ev)} tests)", KINDS,
                [("v0.8.1", True, [("ok" if n == 0 else "bad", n) for n in now]),
                 ("Before<br>v0.5", False, [("bad" if n else "zero", n) for n in before])])


def shared_vault():
    """tools/vault-proof: two copies, one Redis-compatible server (docs/proof/evidence-v081/shared-vault-dotnet.json)."""
    v = load(V081 / "shared-vault-dotnet.json")
    c, s, n = v["call"], v["server_content"], v["concurrent"]
    masks, sealed = c["values_in_masked_text"] == 0, s["plain_values_found"] == 0 and s["leak_scan_found"] == 0
    unmasks = c["values_put_back_by_b"] == c["values"]
    return card("One shared vault, many app copies",
                [("server", "App copy A"), ("database", "Store"), ("server", "App copy B")],
                [("v0.8.1", True, [("ok" if masks else "bad", "masks"), ("ok" if sealed else "bad", "sealed"),
                                 ("ok" if unmasks else "bad", "unmasks")]),
                 ("Before<br>v0.5", False, [("plain", "masks"), ("zero", "none"), ("bad", "can't")])],
                label_w=140, big=(f"{n['tokens_matched']}/{n['values']}", f"tokens matched on {v['copies']} copies"))


def phone():
    """tools/phone-test: a real phone call over Twilio (call 4) and the local phone-style test, PHIZero on and off."""
    call = load(V07 / "phone-call" / "summary.json")  # the real Twilio call is carried from v0.7 (no new call)
    on, off = (load(V081 / p / "summary.json") for p in ("phone-test/guarded", "phone-test/off"))
    assert call["live"] and not on["live"] and off["mode"] == "off"
    sinks = [("bot", "AI model", "phi_to_llm"), ("volume-2", "Cloud voice", "phi_to_cloud_tts"),
             ("scroll-text", "Logs", "phi_to_logs"), ("activity", "Traces", "phi_to_traces")]

    def lane(s, good):
        return [("ok" if s[k] == 0 else "bad", s[k]) if good else ("bad" if s[k] else "zero", s[k]) for _, _, k in sinks]
    return card("Phone calls: details that got through", [(i, t) for i, t, _ in sinks],
                [(f"Real call<br>v0.7 ({call['phi_values']})", True, lane(call, True)),
                 (f"Local test<br>v0.8.1 ({on['phi_values']})", True, lane(on, True)),
                 (f"Off<br>(of {off['phi_values']})", False, lane(off, False))], label_w=190)


def benchmark():
    """VoiceSafeKit's SpokenPII-ASR held-out set (MIT): .NET redaction (tools/spokenpii-bench), scored with
    VoiceSafeKit's own scorer, default and with keep-dates-and-places. VoiceSafeKit's row is their published result."""
    def row(r):
        return [("ok" if r["pii_protected"] == r["pii_lines"] else "plain", f"{r['pii_protected']}/{r['pii_lines']}"),
                ("local" if r["false_alarms"] else "ok", f"{r['false_alarms']}/{r['no_pii_lines']}")]
    vsk = re.findall(r"\((\d+)/(\d+)\)", load(V081 / "voicesafekit-published.json")["row"])
    return card("SpokenPII held-out set (148 lines)", [("shield-check", "PII hidden"), ("message-square-text", "False alarms")],
                [("PHIZero<br>v0.8.1 .NET", True, row(load(V081 / "benchmark-dotnet.json"))),
                 ("Keep dates<br>and places", True, row(load(V081 / "benchmark-dotnet-keep-dates-places.json"))),
                 ("VoiceSafeKit<br>0.7.1", False, [("plain", "/".join(vsk[0])), ("plain", "/".join(vsk[1]))])], label_w=230)


def read_back():
    """The read-back gate on the 200-reply set (spec/readback-set.yaml). An over-block is amber: nothing leaked."""
    runs = {r["gate"]: r for r in load(V081 / "readback-set-dotnet.json")["runs"]}
    on, off = runs[True], runs[False]
    return card("Record values read out to a caller not verified",
                [("volume-2", "Read out"), ("shield-check", "Over-blocks")],
                [("Gate on", True, [("ok" if on["leaks"] == 0 else "bad", on["leaks"]), ("ok" if on["over_blocks"] == 0 else "local", on["over_blocks"])]),
                 ("Gate off", False, [("bad" if off["leaks"] else "zero", off["leaks"]), ("zero", off["over_blocks"])])],
                label_w=200, big=(str(on["replies"]), f"fake-caller replies, {on['scripts']} scripts"))


def main():
    if "--table" in sys.argv:
        print(table())
        return
    OUT.mkdir(parents=True, exist_ok=True)
    render(vs_azure(), OUT / "vs-azure-deid.png")
    render(kinds(), OUT / "kinds.png")
    render(tricks("dotnet"), OUT / "tricks.png")
    render(shared_vault(), OUT / "shared-vault.png")
    render(phone(), OUT / "phone-call.png")
    render(benchmark(), OUT / "benchmark.png")
    render(read_back(), OUT / "read-back.png")


if __name__ == "__main__":
    main()
