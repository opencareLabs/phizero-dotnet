"""Dependency licence gate for an Apache-2.0 project.

Reads CycloneDX JSON SBOMs (and pip-licenses JSON, as in opencareLabs/phizero) and
fails when a dependency is under a strong copyleft or non-commercial licence
(GPL, AGPL, SSPL, ...), or under a licence nobody has reviewed yet.

Weak copyleft (LGPL, MPL) passes: PHIZero only depends on these packages and
does not copy or change their code. An "A OR B" choice passes when one side
passes.

    python tools/license_check.py --cyclonedx phizero-dotnet.cdx.json
"""

from __future__ import annotations

import argparse
import json
import os
import re
import sys
from pathlib import Path

ALLOW, REVIEW, DENY = 0, 1, 2
WORDS = {ALLOW: "allow", REVIEW: "review", DENY: "deny"}

_DENY = re.compile(
    r"\bA?GPL\b|\bA?GPL-?v?\d|\bAGPL|General Public License|\bSSPL|Server Side Public|Commons Clause|"
    r"\bBUSL|Business Source|\bCC-BY-NC|Non-?Commercial|\bEUPL",
    re.I,
)
_WEAK = re.compile(r"Lesser|Library|\bLGPL", re.I)
_ALLOW = re.compile(
    r"^(?:MIT(?:-0|-CMU)?(?: License| license)?|Apache(?:-2\.0| 2\.0| Software License| License 2\.0)|"
    r"BSD(?:-[234]-Clause)?(?: License)?|[23]-Clause BSD License|BSD [23]-Clause License|0BSD|ISC(?: License)?(?: \(ISCL\))?|"
    r"PSF-2\.0|Python Software Foundation License|CNRI-Python|MPL-2\.0|Mozilla Public License 2\.0 \(MPL 2\.0\)|"
    r"Zlib|CC0-1\.0|Unlicense|The Unlicense \(Unlicense\)|Public Domain|BSL-1\.0|HPND|Unicode-3\.0|"
    r"LGPL(?:-[23]\.[01](?:-only|-or-later)?)?|GNU Library or Lesser General Public License \(LGPL\)|"
    r"GNU Lesser General Public License v[23] (?:or later )?\(LGPLv[23]\+?\))$",
    re.I,
)

# Packages whose licence a person has read. Name (lower case) -> why it is fine.
# shortcut: keyed by name, not version; re-read the licence when a major version lands.
REVIEWED = {
    "microsoft.cognitiveservices.speech": "Optional PHIZero.Azure package only. Microsoft Speech SDK licence (proprietary, "
                                          "redistributable). Not copyleft.",
    "microsoft.ml.onnxruntime": "MIT (LICENSE file in the package; github.com/microsoft/onnxruntime/blob/main/LICENSE).",
    "microsoft.ml.onnxruntime.managed": "MIT (LICENSE file in the package; github.com/microsoft/onnxruntime/blob/main/LICENSE).",
}


def term_verdict(term: str) -> int:
    t = term.strip()
    while t.startswith("(") and t.endswith(")"):
        t = t[1:-1].strip()
    t = t.lstrip("(").rstrip(")") if t.count("(") != t.count(")") else t  # "(A OR B" halves from split
    if not t or t.upper() in {"UNKNOWN", "NOASSERTION", "NONE"}:
        return REVIEW
    if _DENY.search(t) and not _WEAK.search(t):
        return DENY
    return ALLOW if _ALLOW.match(t) else REVIEW


def licence_verdict(text: str) -> int:
    """'; ' joins several statements of the licence (worst wins), OR is a choice (best wins), AND/WITH: worst wins."""
    worst = ALLOW
    for part in (text or "").split(";"):
        best = DENY
        # SPDX operators are upper case; "GNU Library or Lesser ..." is one licence name.
        for alt in re.split(r"\s+OR\s+", part.strip()):
            best = min(best, max(term_verdict(x) for x in re.split(r"\s+(?:AND|WITH)\s+", alt)))
        worst = max(worst, best)
    return worst


def from_pip_licenses(path: Path) -> list[tuple[str, str, str]]:
    return [(p["Name"], p["Version"], p["License"]) for p in json.loads(path.read_text(encoding="utf-8"))]


def from_cyclonedx(path: Path) -> list[tuple[str, str, str]]:
    out = []
    for c in json.loads(path.read_text(encoding="utf-8")).get("components", []):
        names = []
        for entry in c.get("licenses") or []:
            lic = entry.get("license") or {}
            names.append(entry.get("expression") or lic.get("id") or lic.get("name") or "")
        out.append((c.get("name", "?"), c.get("version", "?"), "; ".join(n for n in names if n) or "NOASSERTION"))
    return out


def check(packages: list[tuple[str, str, str]], skip: set[str]) -> tuple[list[tuple], int]:
    rows, failed = [], 0
    for name, version, lic in sorted(packages, key=lambda p: p[0].lower()):
        if name.lower() in skip:
            continue
        v = licence_verdict(lic)
        note = ""
        if v == REVIEW and name.lower() in REVIEWED:
            v, note = ALLOW, "reviewed: " + REVIEWED[name.lower()]
        failed += v != ALLOW
        rows.append((name, version, lic, WORDS[v], note))
    return rows, failed


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--pip-licenses", type=Path, action="append", default=[])
    ap.add_argument("--cyclonedx", type=Path, action="append", default=[])
    ap.add_argument("--skip", action="append", default=["phizero"], help="package names to leave out (the project itself)")
    a = ap.parse_args(argv)
    pkgs = [p for f in a.pip_licenses for p in from_pip_licenses(f)] + [p for f in a.cyclonedx for p in from_cyclonedx(f)]
    rows, failed = check(pkgs, {s.lower() for s in a.skip})
    lines = ["| Package | Version | Licence | Result | Note |", "|---|---|---|---|---|"]
    lines += [f"| {n} | {v} | {lic} | {r} | {note} |" for n, v, lic, r, note in rows]
    counts = {w: sum(r[3] == w for r in rows) for w in WORDS.values()}
    lines.append(f"\n{len(rows)} packages: {counts['allow']} allow, {counts['review']} review, {counts['deny']} deny.")
    text = "\n".join(lines)
    print(text)
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as f:
            f.write("## Dependency licences\n\n" + text + "\n")
    if failed:
        print(f"FAIL: {failed} package(s) need a fix or a review entry in tools/license_check.py", file=sys.stderr)
    return 1 if failed else 0


if __name__ == "__main__":
    raise SystemExit(main())
