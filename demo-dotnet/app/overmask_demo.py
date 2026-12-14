"""Count normal words masked by mistake in one demo run (counts only, fake data).

For each caller turn, two counts of words missing from what the LLM received for that turn:
* script words: words of the scripted sentence that are not PHI (not part of the fake patient's
  name, date of birth, address or spoken digits) and that Whisper really heard;
* heard words: every word Whisper wrote that is not PHI and does not sound like a PHI word
  (this catches a garbled everyday word, such as "Listenapril" for lisinopril, being masked).
Writes /out/overmask.json.
Run inside the boundary (--network none): python overmask_demo.py /rundir
"""
import json
import re
import sys
from collections import Counter
from pathlib import Path

from phizero.evals import fake_patients
from phizero.fuzzy import similar

run = Path(sys.argv[1])
o, v = run / "out", run / "vault"
WORD = re.compile(r"[a-z']+")
DIGITS = {"zero", "oh", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "z", "x"}
TOKEN = re.compile(r"\[[A-Z][A-Z_]*_\d+\]")


def words(t: str) -> list[str]:
    return [w.strip("'") for w in WORD.findall(t.lower()) if w.strip("'")]


calls = json.loads((v / "calls.json").read_text())["calls"]
reqs = [json.loads(line) for line in (o / "llm-received.jsonl").read_text().splitlines() if line.strip()]
# group requests by call: a new call starts when the user-message count does not grow
groups, last_n = [], 0
for r in reqs:
    users = [m["content"] for m in r["messages"] if m["role"] == "user"]
    if len(users) <= last_n or not groups:
        groups.append(users)
    else:
        groups[-1] = users
    last_n = len(users)
patients = fake_patients(10)
lost, total, turns, unmatched = Counter(), 0, 0, 0
heard_lost, heard_total = Counter(), 0
for c, masked_users in zip(calls, groups, strict=False):
    pi = int(c["call"].split("-")[-3][1:])
    p = patients[pi]
    phi = set(words(p.name)) | set(words(p.dob_spoken)) | set(words(p.address)) | DIGITS
    heard = [json.loads(line)["heard"] for line in (v / f"heard-{c['call']}.jsonl").read_text().splitlines() if line.strip()]
    for t, h, m in zip(c["turns"], heard, masked_users, strict=False):
        turns += 1
        # every heard word that is not PHI (and does not sound like it), missing from what the LLM got
        left = Counter(words(TOKEN.sub(" ", m)))
        for w in words(h):
            if w in phi or any(len(x) >= 4 and (similar(w, x) or (len(w) >= 4 and w in x)) for x in phi):
                continue
            heard_total += 1
            if left[w] > 0:
                left[w] -= 1
            else:
                heard_lost[w] += 1
        have_h, have_m = Counter(words(h)), Counter(words(TOKEN.sub(" ", m)))
        for w in words(t["said"]):
            if w in phi or have_h[w] == 0:
                continue  # PHI, or Whisper did not hear it
            total += 1
            have_h[w] -= 1
            if have_m[w] > 0:
                have_m[w] -= 1
            else:
                lost[w] += 1
    unmatched += max(0, len(c["turns"]) - len(masked_users))
res = {"turns_compared": turns, "turns_without_llm_request": unmatched,
       "script_words_not_phi": total, "script_words_masked": sum(lost.values()), "script_masked": dict(lost.most_common()),
       "heard_words_not_phi": heard_total, "heard_words_masked": sum(heard_lost.values()),
       "heard_masked": dict(heard_lost.most_common())}
(o / "overmask.json").write_text(json.dumps(res, indent=1))
print(json.dumps(res))
