"""Make the README proof images from the evidence files in this repository. No number in an image is typed by hand.

Reads docs/proof/evidence-compare/call-*/summary.json (PHIZero vs Azure de-id alone), docs/proof/evidence-v05/tricks.json
(trick tests), tests/PHIZero.Tests/V05Tests.cs, src/PHIZero.Redis/RedisVaultStore.cs and CHANGELOG.md (shared vault).
Writes docs/assets/{vs-azure-deid,tricks,shared-vault}.png. Drawing is in tools/proof_cards.py (needs Pillow and
Edge or Chrome). Run from the repository root:

    python tools/proof_card.py
"""
import json
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from proof_cards import card, render  # noqa: E402

ROOT = Path(__file__).resolve().parent.parent
COMPARE = ROOT / "docs" / "proof" / "evidence-compare"
OUT = ROOT / "docs" / "assets"


def load(path):
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def vs_azure():
    runs = {k: load(COMPARE / f"call-{n}" / "summary.json") for k, n in (("azure", "azure-plain"), ("phz", "azure-local"))}
    of = runs["phz"]["leaks"]["llm_requests"]["of"]
    assert runs["azure"]["leaks"]["llm_requests"]["of"] == of and runs["azure"]["turns"] == runs["phz"]["turns"]
    sinks = [("bot", "AI model", "llm_requests"), ("scroll-text", "Logs", "logs"), ("activity", "Traces", "traces"),
             ("volume-2", "Voice", "cloud_tts")]

    def lane(k):
        return [("ok" if k == "phz" else ("bad" if n else "zero"), n)
                for n in (runs[k]["leaks"][s]["values_found"] for _, _, s in sinks)]
    return card(f"Patient values that got through, stop by stop (of {of})",
                [(i, t) for i, t, _ in sinks],
                [("PHIZero", True, lane("phz")), ("Azure<br>alone", False, lane("azure"))])


TRICK_KIND = {"trick-spelled-letters-dashes": "Spelled", "trick-spelled-letters-spaces-and-dots": "Spelled",
              "trick-nato-alphabet": "Spelled", "trick-letters-split-over-sentences": "Spelled",
              "trick-everyday-letters-kept": "Spelled", "trick-reversed": "Reversed",
              "trick-digits-one-by-one": "Digits", "trick-digits-split-over-sentences": "Digits",
              "stream-name-split-across-chunks": "Stream", "stream-token-split-across-chunks": "Stream",
              "stream-spelled-name-across-sentence-ends": "Stream", "stream-number-across-sentence-ends": "Stream"}
KINDS = [("spell-check", "Spelled"), ("undo-2", "Reversed"), ("hash", "Digits"), ("audio-waveform", "Stream")]
FAIL = {"leak", "no stream API"}


def tricks(side, spec_path=None):
    ev = load(ROOT / "docs/proof/evidence-v05/tricks.json")["cases"]
    if spec_path:  # the .NET repo fetches spec/ at build time, so it checks the ids only when given a path
        ids = re.findall(r"^  - id: (\S+)", Path(spec_path).read_text(encoding="utf-8"), re.M)
        assert [c["id"] for c in ev] == ids, "tricks.json and spec/cases/tricks.yaml list different cases"
    assert {c["id"] for c in ev} == set(TRICK_KIND)

    def lane(bad):
        counts = [sum(bad(c) for c in ev if TRICK_KIND[c["id"]] == k) for _, k in KINDS]
        return counts
    before = lane(lambda c: c[f"{side}_before"] in FAIL)
    now = lane(lambda c: c["after"] != "pass")
    return card(f"Trick tests that leaked, by kind ({len(ev)} tests)", KINDS,
                [("v0.5", True, [("ok" if n == 0 else "bad", n) for n in now]),
                 ("Before<br>v0.5", False, [("bad" if n else "zero", n) for n in before])])


def shared_vault():
    test = (ROOT / "tests/PHIZero.Tests/V05Tests.cs").read_text(encoding="utf-8")
    store = (ROOT / "src/PHIZero.Redis/RedisVaultStore.cs").read_text(encoding="utf-8")
    changelog = (ROOT / "CHANGELOG.md").read_text(encoding="utf-8")
    body = test.split("public void RedisStoreSharedSealedExpiringPurged", 1)[1].split("static void TwoCopiesShareTokensConcurrent", 1)
    copies = body[0].count("ConnectionMultiplexer.Connect(")
    values = int(re.search(r"Enumerable\.Range\(0, (\d+)\)", body[1])[1])
    assert copies == 2 and "AES-256-GCM" in changelog and "HMACSHA256" in store and "ScriptEvaluate" in store
    return card("One shared vault, many app copies",
                [("server", "App copy A"), ("database", "Store"), ("server", "App copy B")],
                [("v0.5", True, [("ok", "masks"), ("ok", "sealed"), ("ok", "unmasks")]),
                 ("Before<br>v0.5", False, [("plain", "masks"), ("zero", "none"), ("bad", "can't")])],
                label_w=140, big=(f"{values}/{values}", f"tokens matched on {copies} copies"))


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    render(vs_azure(), OUT / "vs-azure-deid.png")
    render(tricks("dotnet"), OUT / "tricks.png")
    render(shared_vault(), OUT / "shared-vault.png")


if __name__ == "__main__":
    main()
