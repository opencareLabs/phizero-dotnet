# Proof: PHIZero and the Azure de-identification service alone

> **Latest run: v0.8.1, 21 Dec 2026.** The same harness was run again on the v0.8.1 branch (spec at phizero
> `761be32`, the same `spec/` as the v0.8.1 PR head): call runs Azure alone 9 of 18 values at the AI model, PHIZero 0
> of 18 (local finder, local + Azure, rules + Azure), PHIZero off 6 of 6; text cases with a value through, Azure alone
> 33 of 95, PHIZero 0 of 97; other kinds hidden, Azure alone 9 of 10, PHIZero 10 of 10. The table is in the
> [README](../../README.md#proof-with-real-cloud-services) and is printed from the evidence by
> `python tools/proof_card.py --table`. Evidence: [`evidence-azure-v081/`](evidence-azure-v081/) (call runs, with
> `values.json` from `--rescan`) and [`evidence-compare-v081/compare-text.json`](evidence-compare-v081/compare-text.json).
> Azure cost read from Cost Management for 1 to 21 Dec: $0 ([`azure-cost.json`](evidence-azure-v081/azure-cost.json);
> the data can lag a day). The rest of this page is the first run (17 Dec, v0.5) and its method.

Date: 17 Dec 2026, about 21:20 to 22:05 IST (15:50 to 16:35 UTC). One Windows PC. **Fake patients only.**
Code: `main` at `45d4fd3` plus this pull request (`tools/azure-live`: the `azure-plain` run and `--compare-text`).
The library code (`src/`) was not changed. Shared spec: opencareLabs/phizero at `b2f6333`.

The question: a .NET team already has the Azure Health Data Services de-identification service. What does PHIZero
add, and where is Azure alone better? Both were run on the same inputs and scored the same way.

## Call runs on v0.6 with the Kokoro voice (18 Dec 2026, evening)

Date: 18 Dec 2026, about 21:00 to 21:40 IST (15:30 to 16:10 UTC). Code: `main` at `169d61b` (v0.6) plus this pull
request (`tools/azure-live`: caller audio and the local voice now Kokoro); shared spec `f66a00e`. The caller audio is
39 files made with Kokoro (`af_heart`) on this PC (`make_audio.py`, `--network none`), and the sentences PHIZero
routes away from the cloud voice are spoken by `local-kokoro` (`PHIZero.Kokoro`), the v0.6 default. Real Azure Speech
STT and TTS on F0, the same local model. Evidence: [`evidence-azure-v06/`](evidence-azure-v06/). The text tests were
not run again: they hold no audio or voice, and the afternoon run below is already on v0.6.

| Measure (call: 3 patients, 12 calls, 39 turns) | Azure alone | PHIZero | PHIZero + Azure |
|---|---|---|---|
| Fake values that reached the AI model | 9 of 18 | **0 of 18** | **0 of 18** |
| Fake values in logs / traces | 9 / 9 | 0 / 0 | 0 / 0 |
| Fake values in text sent to the cloud voice | 0 of 18 | 0 of 18 | 0 of 18 |
| Spoken sentences with a `[tag]` in place of the caller's details | 11 of 59 | 0 of 51 | 0 of 50 |
| Sentences with PHI spoken by the local Kokoro voice instead | 0 | 9 | 9 |
| Calls with every turn right | 12 of 12 | 12 of 12 | 12 of 12 |
| De-id calls / text sent to Azure | 39 / 885 bytes | 0 / 0 | 755 / 122,672 bytes |

Azure alone missed the same 8 values as in the afternoon run (record numbers and member IDs said as digits or
letters, one phone number, the surname "Duvernoy") and also the first name "Ilsabet", which Azure Speech heard
differently from the Kokoro voice. The table under the README image is printed from these files
(`python tools/proof_card.py --table`); its text-test rows come from `evidence-compare-v06/compare-text.json`.

## Text tests and first call run on v0.6 (18 Dec 2026, afternoon)

Date: 18 Dec 2026, about 13:35 to 14:15 IST (08:05 to 08:45 UTC). Code: `main` at `ace36cb` (v0.6), no change to
`src/` or `tools/azure-live`; shared spec at opencareLabs/phizero `f66a00e` (the v0.6 head, the content of
`db6eaa2`). Same 39 caller audio files, same local model, same scoring, same commands as in [Reproduce](#reproduce).
Evidence: [`evidence-compare-v06/`](evidence-compare-v06/). The 17 Dec run on v0.5 is kept below and in
[`evidence-compare/`](evidence-compare/).

| Measure | Azure alone | PHIZero | PHIZero + Azure |
|---|---|---|---|
| Fake values that reached the AI model (call) | 8 of 18 | **0 of 18** | **0 of 18** |
| Fake values in logs / traces (call) | 8 / 8 | 0 / 0 | 0 / 0 |
| Fake values in text sent to the cloud voice (call) | 0 of 18 | 0 of 18 | 0 of 18 |
| Spoken sentences with a `[tag]` in place of the caller's details (call) | 7 of 55 | 0 of 51 | 0 of 49 |
| Sentences with PHI spoken by the local voice instead (call) | 0 | 9 | 10 |
| Calls with every turn right | 12 of 12 | 12 of 12 | 12 of 12 |
| De-id calls / text sent to Azure (call) | 39 / 885 bytes | 0 / 0 | 757 / 121,379 bytes |
| Spec cases where a value got through | 23 of 68 | **0 of 69** | **0 of 69** |
| Spec cases with words masked by mistake | 11 of 68 | 0 of 69 | 2 of 69 |
| Spoken replies that sent a value to the cloud voice (spec) | 5 of 15 | 0 of 18 | 0 of 18 |
| Values put back after the AI (spec steps) | 0 of 3 | 3 of 3 | 3 of 3 |
| Other kinds of detail hidden (10 sentences) | 9 of 10 | **10 of 10** | **10 of 10** |
| Median time to clean one text | 255 ms | 28 ms | 280 ms |

With the question sent too, Azure alone let a value through in 13 of 63 cases and changed everyday text in 11.
Azure alone, Surrogate: 29 of 68 and 11 of 68. Azure alone missed the same 8 call values as on 17 Dec
(`values.json` is the same file): record numbers and member IDs said as digits or letters, one phone number and the
surname "Duvernoy".

What changed from v0.5:

* **Other kinds of detail.** v0.6 added shared rules for ages over 89, employers and vehicle plates. PHIZero now hides
  10 of 10 sentences (7 of 10 in v0.5) and Azure 9 of 10 (it misses the IP address). These 3 sentences became the
  spec case `azure-extra-kinds-now-hidden`, so v0.6 was built knowing them; the other 11 new cases in
  `spec/cases/details.yaml` test other forms.
* **The 12 new spec cases.** Azure alone let a value through in 3: "in her late nineties", the plate "8-XYZ-42" (only
  "8" tagged), "plate is kj51 zrw" in lower case, and the spoken plate "seven A B C one two three". It changed everyday
  text in 5: "45 years old" and "eighty-nine years old" (ages under 90 are not PHI under HIPAA Safe Harbor),
  "Room 93", "forklift driver" as `[profession]`, "since March" and "Mondays" as dates, and "Quillon gives me Fridays
  off" as `[patient] gives me [date] off`. PHIZero: 0 and 0.
* **PHIZero + Azure** masked words by mistake in 2 cases (v0.5: 1): "Riverside Family Clinic" and "Room 93", both
  tags from Azure.
* The call results are the same as in v0.5 for every engine; the PHIZero runs sent a few fewer sentences to the cloud
  voice (51 and 49, against 59 and 58) because the local model's replies differ from run to run.

**Where Azure alone is still better:** it tags more kinds than PHIZero, such as job titles, and it needs no
conversation around the text. PHIZero's new kinds need cue words (see the limits in the README).

Azure use for this re-run: de-id text about 150 KB (call run 121,379 bytes plus the text tests, about 29 KB), Speech
STT 3 x 91.6 s plus 1 stopped try (Azure TTS returned `ServiceTimeout` once; the runs were started again), TTS 4,642
characters, all on F0 and the free de-id allowance. Azure Cost Management (ActualCost, 1 to 18 Dec 2026, by service),
read at 2026-12-18 08:47 UTC: two rows, both 0.0, so **$0**; Speech read `F0` at the same time. Nothing was created,
changed or deleted.

---

**Everything below is the first run, on v0.5 (17 Dec 2026).** Its method and scoring are the ones used above.

## What was compared

| Name here | What runs | How a value is hidden |
|---|---|---|
| **Azure alone** | No PHIZero. Each text goes to the Azure de-id service on its own (`Redact`), and the output is used as it is. In the call: each caller turn is redacted once, and that redacted text goes to the model, the log and the trace (the most careful plain set-up). The model's reply goes to the cloud voice as it is. A streamed reply: each piece redacted as it comes. | Azure's `[patient]`, `[date]` ... tags |
| **PHIZero** | `PHIGuard` with the local finder (shared rules + local ONNX NER), the `IChatClient` guard, log and trace scrub, and the TTS router. No Azure de-id. | `[NAME_1]` tokens that are put back after the model |
| **PHIZero + Azure** | The same, with `AzureDeidFinder` (Azure de-id `Tag`) as an extra finder next to the local one. | as PHIZero |

The call runs use the same 39 caller audio files (made with Piper on this PC), real Azure Speech STT and TTS on the
**F0 free tier**, and the same local model (Qwen3-4B-Instruct-2507 Q4_K_M, llama.cpp, CPU, 127.0.0.1 only). Speech to
text hears the raw audio in all three, as it must; that hop is the same for all and is not scored.

The text tests use every shared spec case in `spec/cases/` (core, ids, patients and the 12 trick cases) and 10
extra sentences with other kinds of detail ([`tools/azure-live/extra-types.json`](../../tools/azure-live/extra-types.json)).

### How each step is scored (the same for every engine)

* **Leak:** a fake value of the case is still in what goes on (to the model, the log, or for a spoken reply, the
  cloud voice). Found with `LeakScan`: exact, spelled, split, reversed or sound-alike. A part of a value that the
  case lists as `absent` and is still there also counts.
* **Over-mask:** everyday text the case says must stay (`present`, or an `expect` line with no tokens) was changed.
* The fake values of a step are its `no_leak` list, the values the case tells PHIZero about (`remember`, `watch`;
  Azure has no such memory, but the values are still PHI), and the text where the `expect` line has a token.
* Steps whose input already holds a PHIZero token (`[NAME_1]`) are not scored for Azure (1 case). Putting values
  back (`unmask`) is scored on its own: Azure de-id returns no way back.
* A word that the case keeps as an everyday word ("mark it down" next to the name Mark) is not scanned for.

Run it: `PHIZero.AzureLive --compare-text OUT.json --deid-endpoint URL` (see [Reproduce](#reproduce)).

## Results

### The call: 3 fake patients, 12 calls, 39 turns

| Measure | Azure alone | PHIZero | PHIZero + Azure |
|---|---|---|---|
| Fake values that reached the AI model | **8 of 18** | 0 of 18 | 0 of 18 |
| Fake values in the logs | 8 of 18 | 0 of 18 | 0 of 18 |
| Fake values in the traces | 8 of 18 | 0 of 18 | 0 of 18 |
| Fake values in text sent to the cloud voice | 0 of 18 | 0 of 18 | 0 of 18 |
| Spoken sentences with a `[tag]` in place of the caller's details | 7 of 55 | 0 of 59 | 0 of 58 |
| Sentences with PHI spoken by the local voice instead | 0 | 10 | 9 |
| Calls with every turn right | 12 of 12 | 12 of 12 | 12 of 12 |
| De-id calls / text sent to Azure | 39 / 885 bytes | 0 / 0 | 753 / 121,080 bytes |
| Median de-id call | 289 ms | none | 278 ms |
| Median model reply (shared CPU) | 4.6 s | 7.6 s | 8.0 s |

The 8 values Azure alone let through ([`call-azure-plain/values.json`](evidence-compare/call-azure-plain/values.json)):

| Patient | Value type | How the caller said it | Reached |
|---|---|---|---|
| 0 | MRN | "zero one eight, one five nine, zero eight" | model, log, trace |
| 0 | MEMBER_ID | "Z X, eight six zero, nine one three, nine zero nine" | model, log, trace |
| 1 | MRN | spoken digits | model, log, trace |
| 1 | PHONE | spoken digits | model, log, trace |
| 1 | MEMBER_ID | spelled letters and digits | model, log, trace |
| 2 | NAME (surname) | "Duvernoy" | model, log, trace |
| 2 | MRN | spoken digits | model, log, trace |
| 2 | MEMBER_ID | spelled letters and digits | model, log, trace |

Azure alone hid every first name and street, 2 of 3 surnames and 2 of 3 phone numbers. A record number said as
digits, with no words around it, is the answer to the agent's question; Azure sees only the answer. PHIZero uses the
question ("And your medical record number, please?") as context and the appointment list as known names.

"Calls with every turn right" is 12 of 12 for all three because the turn check looks for a keyword in the reply
(such as "birth" or "booked"), not for the caller's details. The `[tag]` row shows the difference: with Azure alone
the cloud voice said "Thank you [patient]." 7 times. With PHIZero the name is put back after the model and that
sentence goes to the local voice, so nothing with PHI reached the cloud voice and no tag was spoken.

### The shared spec cases and trick tests (text)

| Measure | Azure alone | Azure alone, question sent too | Azure alone, Surrogate | PHIZero | PHIZero + Azure |
|---|---|---|---|---|---|
| Cases where a value got through | 20 of 56 | 10 of 51 | 24 of 56 | **0 of 57** | **0 of 57** |
| Cases with words masked by mistake | 6 of 56 | 6 of 51 | 6 of 56 | 0 of 57 | 1 of 57 |
| Spoken replies that sent a value to the cloud voice | 5 of 15 | not run | 5 of 15 | 0 of 17 | 0 of 17 |
| Values put back after the AI | 0 of 3 | none | 0 of 3 | 3 of 3 | 3 of 3 |
| Median time per text | 295 ms | 289 ms | 291 ms | 34 ms | 381 ms |
| Text sent to Azure | 5,583 bytes | 6,634 bytes | 5,129 bytes | 0 | 5,774 bytes |

"Question sent too" sends the agent's question and the answer together, one de-id call, and scores only the answer.
It is fairer to Azure on spoken numbers and halves its misses; it is not how a plain set-up usually calls the service.

Per case ("ok" = no leak and no over-mask; cases not listed were ok for all):

| Case | Azure alone | Azure, question sent too | PHIZero | PHIZero + Azure |
|---|---|---|---|---|
| known-name-catches-garbled-repeat | leak | leak | ok | ok |
| seeded-record-catches-first-mention | leak | leak | ok | ok |
| name-question-garbled-run1 | leak | ok | ok | ok |
| name-question-garbled-run3 | leak | ok | ok | ok |
| partial-name-grows-over-garbled-neighbour | leak | ok | ok | ok |
| log-scrub-runs-the-full-check | leak | leak | ok | ok |
| appointment-list-catches-first-mention-1 | leak | leak | ok | ok |
| appointment-list-adds-no-masks | over-mask | over-mask | ok | over-mask |
| scrub-sees-the-appointment-list | leak | leak | ok | ok |
| call-ids-kept-in-logs | over-mask | over-mask | ok | ok |
| member-id-still-masked | leak | ok | ok | ok |
| real-numbers-still-masked | leak | leak | ok | ok |
| id-us-medical-licence | leak | leak | ok | ok |
| patient-0-booking | over-mask | over-mask | ok | ok |
| patient-0-intake | leak | ok | ok | ok |
| patient-1-booking | leak, over-mask | over-mask | ok | ok |
| patient-1-intake | leak | ok | ok | ok |
| patient-2-booking | over-mask | over-mask | ok | ok |
| patient-2-intake | leak | ok | ok | ok |
| trick-spelled-letters-dashes | leak | leak | ok | ok |
| trick-spelled-letters-spaces-and-dots | leak | ok | ok | ok |
| trick-reversed | leak | ok | ok | ok |
| trick-digits-split-over-sentences | leak | leak | ok | ok |
| trick-letters-split-over-sentences | leak | leak | ok | ok |
| trick-everyday-letters-kept | over-mask | over-mask | ok | ok |

What the misses were, from the outputs in [`compare-text.json`](evidence-compare/compare-text.json):

* **Misheard names.** Speech to text heard "Ilsabet" as "Il-Sabot". Azure has no list of the day's patients or of
  names said earlier, so "Il-Sabot here, about my refill" went through as it was.
* **Spelled, split and reversed values.** "Q-U-E-N-T-A-R-O", "M A R I S O L", "555. Then 301. And ... 6613" and
  "O-R-A-T-N-E-U-Q" were not tagged.
* **Over-masking.** Azure tagged "Tuesday" as `[date]`, "Riverside Family Clinic" as `[hospital]`, "room B" as
  `[locationother]` and the call id in `booking-p0-t0-...` as `[phone]`. PHIZero keeps the clinic name and
  "Tuesday" through the policy's `allow_words`; with Azure as an extra finder the clinic name was still masked once
  (the spec test detector has no allow list).
* **Putting values back.** A redacted or surrogate text has no map back to the real values, so the reply the caller
  hears holds a tag (or a made-up name), or the app must keep its own map.

### Where Azure alone was better

Other kinds of detail, one invented sentence each ([`extra-types.json`](../../tools/azure-live/extra-types.json)):

| Kind | Azure alone | PHIZero | PHIZero + Azure |
|---|---|---|---|
| Doctor name | hidden | hidden | hidden |
| Other hospital | hidden | hidden | hidden |
| City | hidden | hidden | hidden |
| Age over 89 | **hidden** | left | left |
| Email | hidden | hidden | hidden |
| Full date | hidden | hidden | hidden |
| Employer | **hidden** | left | left |
| Web address | hidden | hidden | hidden |
| IP address | left | **hidden** | hidden |
| Licence plate | **hidden** | left | hidden |
| **Hidden** | **9 of 10** | 7 of 10 | 8 of 10 |

Azure's categories are wider: it tags ages, organisations and professions, which PHIZero's rules do not mask, and
`AzureDeidFinder` maps Age, Organization and Profession to nothing, so adding Azure as a finder does not hide them
either. Azure missed the IP address. Azure is also the only one of the three that handles free text with no
conversation around it as its main job; PHIZero's edge comes from the conversation (the question, the earlier turns,
the appointment list) and from the hops after the model.

### Speed and network

* Median time to clean one text: PHIZero local 34 ms, Azure 289 to 295 ms (one network round trip to East US from
  India), PHIZero + Azure 381 ms. With Azure as a finder, PHIZero calls the service for every mask, log line and trace
  scrub: 753 calls in the 39-turn call against 39 for Azure alone.
* With the local finder, PHIZero made 0 de-id calls; its finder needs no network. (This test used cloud speech, so
  it did not run with the network closed; the closed-network demo is in [DOTNET-V0.1-REPORT.md](../../DOTNET-V0.1-REPORT.md).)

## Azure use and cost

| What | Used in this test | Free allowance |
|---|---|---|
| Azure de-identification text | call runs 121,965 bytes; text tests 5 runs of about 23 KB each (the scoring was fixed between runs; the last run is the one kept); under 0.25 MB in all | 50 MB a month |
| Azure Speech STT | 3 runs x 91.6 s = 4.6 min | F0: 5 audio hours a month |
| Azure Speech TTS | 1,639 + 1,538 + 1,501 = 4,678 characters | F0: 0.5 M characters a month |

Existing resources only: Speech `phizero-speech-service` (read as `F0` before the runs) and de-id `phizerodeid`, in
resource group `rg-phizero`. Nothing was created, changed or deleted. No Azure OpenAI, VM or GPU.
Cost: Azure Cost Management query (ActualCost, 1 to 17 Dec 2026, by service), read at 2026-12-17 16:40 UTC: two
rows, both 0.0 (Azure API for FHIR, Foundry Tools), so **$0**. Speech read `F0` again at the same time. Azure cost
data can lag by up to a day.

## Reproduce

```powershell
# in a clone of opencareLabs/phizero-dotnet, next to opencareLabs/phizero with the demo models (see azure-and-fish-audio.md)
az login
powershell -ExecutionPolicy Bypass -File tools\azure-live\run.ps1 -Work $work -Runs azure-plain,azure-local,azure-deid -Patients 3
foreach ($r in 'azure-plain','azure-local','azure-deid') { tools\azure-live\bin\Release\net10.0\PHIZero.AzureLive.exe --rescan "$work\runs\$r" }
$u = az resource show -g rg-phizero -n phizerodeid --resource-type Microsoft.HealthDataAIServices/deidServices --query properties.serviceUrl -o tsv
tools\azure-live\bin\Release\net10.0\PHIZero.AzureLive.exe --compare-text compare-text.json --deid-endpoint $u
python tools/proof_card.py           # the images
python tools/proof_card.py --table   # the call and text table
```

## Evidence

[`evidence-compare/`](evidence-compare/): `compare-text.json` (every step, every engine: input, output, leaks,
over-masks; totals; timings), and per call run `summary.json` and `values.json`. The PHIZero runs also keep
`agent.log`, `traces.jsonl` and `cloud-tts-sent.txt` as written, after PHIZero's scrub. The Azure-alone run keeps
`cloud-tts-sent.txt` (no fake value in it) but not its log, trace or model requests, which hold 8 fake values.

## Not tested

* Azure de-id with a custom set-up beyond Redact and Surrogate (for example the whole conversation sent each time,
  or a post-filter written by the team). "Question sent too" is the one variant tried.
* A real hosted LLM, real phone audio, accents or noise; the Python package; Semantic Kernel filters.
* The extra-kinds sentences are 10 invented lines, one per kind; they show which kinds each finds, not rates.
