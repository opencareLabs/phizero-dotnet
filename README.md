<p align="center">
  <img src="docs/assets/phizero-banner.svg" alt="PHIZero for .NET: zero PHI leaks across STT, AI, TTS and evals" width="100%">
</p>

<p align="center">
  <a href="https://github.com/opencareLabs/phizero-dotnet/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/opencareLabs/phizero-dotnet/actions/workflows/ci.yml/badge.svg?branch=main"></a>
  <a href="https://scorecard.dev/viewer/?uri=github.com/opencareLabs/phizero-dotnet"><img alt="OpenSSF Scorecard" src="https://api.scorecard.dev/projects/github.com/opencareLabs/phizero-dotnet/badge"></a>
  <a href="LICENSE"><img alt="License: Apache-2.0" src="https://img.shields.io/badge/license-Apache--2.0-blue"></a>
  <a href="Directory.Build.props"><img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4"></a>
  <a href="#quick-start"><img alt="Not on NuGet yet: build from source" src="https://img.shields.io/badge/NuGet-not%20yet%2C%20build%20from%20source-lightgrey"></a>
</p>

PHIZero keeps patient data (PHI / ePHI) out of every hop of a healthcare voice
or AI pipeline: speech-to-text, the AI model, tool calls, text-to-speech, logs,
traces and eval exports. Then it writes a report that shows what reached each hop.

This is the .NET 10 library. It plugs into `Microsoft.Extensions.AI`
(`IChatClient`), Semantic Kernel, `ILogger`, `Microsoft.Extensions.Compliance`
and OpenTelemetry. The Python library is
[opencareLabs/phizero](https://github.com/opencareLabs/phizero). Both read one
rules file and pass the same shared test cases ([shared spec](docs/SHARED-SPEC.md)).

> [!IMPORTANT]
> **Not a compliance certification. Not legal advice.** PHIZero lowers what
> leaks and reports what it saw. It does not make a system HIPAA or GDPR
> compliant. You stay responsible for your BAA/DPA, your vendors' settings and
> your own risk review. Alpha software: the packages are version 0.8.1, and
> `main` (this README) is PHIZero v0.8.1. This repository holds fake data
> only; use fake data to try it.

## Contents

[Proof with real cloud services](#proof-with-real-cloud-services) ·
[Packages](#packages) ·
[Proof from the demo runs](#proof-from-the-demo-runs) ·
[Quick start](#quick-start) ·
[Use](#use) ·
[Name finder model](#name-finder-model) ·
[Differences from Python](#differences-from-the-python-package) ·
[Demo and examples](#demo-and-examples) ·
[Compliance](#compliance) ·
[Contributing](#contributing)

## Proof with real cloud services

<img src="docs/assets/phone-call.png" alt="Phone calls, details that got through at the AI model, cloud voice, logs and traces: a real phone call over Twilio on v0.7 0, 0, 0, 0 of 6; the local phone test on v0.8.1 0 of 18 at each stop; with PHIZero off on v0.8.1 5, 1, 5 and 5 of 6." width="760">

**A real phone call (carried from v0.7; no new call was made for v0.8.1).** On 20 Dec 2026 PHIZero.Telephony took a real call over Twilio Media Streams
(trial account, the call placed to a verified mobile in India, a free Cloudflare quick tunnel to this PC). A person
read the 6 details of a fake patient, one per question. Whisper (local), Qwen3-4B in Ollama (local) and Kokoro
(local) answered; the "cloud voice" is a stand-in that records what it gets. Both sides were recorded on the PC
from the media stream, not with Twilio's paid recording.

| Real call 4 (v0.7) | Result |
|---|---|
| Length, cost | 146 s, $0.21 from trial credit |
| Turns | 6, every detail masked before the model (`[NAME_2]`, `[DOB_1]`, `[MRN_1]`, `[PHONE_2]`, `[ADDRESS_1]`, `[MEMBER_ID_1]`) |
| Details at the AI model / cloud voice / logs / traces | **0 / 0 / 0 / 0 of 6** |
| Caller's phone number in any file | no |

<img src="docs/proof/media/real-call-what-the-ai-saw.png" alt="Real phone call on v0.7, what the AI saw: the caller said Marisol, 1960 and 018 159; the AI got [NAME], [DOB] and [MRN]; 0 leaks." width="760">

Listen: [both sides of call 4](docs/proof/media/real-call-both-sides.mp3) (fake patient; the agent's voice is Kokoro).
What the AI saw, turn by turn: [docs/proof/evidence-v07/phone-call/what-the-ai-saw.json](docs/proof/evidence-v07/phone-call/what-the-ai-saw.json).

The first three calls are part of the record. Calls 1 and 2 ended before the first reply (the trial message was not
answered, then the local model was not running). Call 3 ran 7 turns and **was not clean**: the caller read the
record number in pieces, and the piece "0 1 8." reached the logs and traces as raw text, while the model got it
masked. A misheard piece ("1.9.0H." for "one five nine, zero eight") reached the model unmasked; it is not a
literal piece of the value, so the leak scan did not count it. v0.7 fixes both: logs and traces get the masked turn
only, and after the agent asks for a number every digit run of 2+ digits is masked while the pieces keep coming.
A local test that says the record number in 3 pieces then had 0 leaks at all 4 stops. Total Twilio spend for the
4 calls: $0.52 of trial credit.

| Phone tests (v0.8.1, local, PC CPU) | PHIZero on, 3 patients | PHIZero off, 1 patient | Record number in 3 pieces |
|---|---|---|---|
| Details in what the AI model got | **0 of 18** | 5 of 6 | **0 of 6** |
| Details sent to the cloud voice | **0 of 18** | 1 of 6 | **0 of 6** |
| Details in the logs | **0 of 18** | 5 of 6 | **0 of 6** |
| Details in the traces | **0 of 18** | 5 of 6 | **0 of 6** |
| Turns answered | 30 of 30 | 10 of 10 | 3 of 3 |

[`tools/phone-test`](tools/phone-test/Program.cs): a fake caller (Kokoro voice, 8 kHz mu-law, Twilio Media Streams
JSON, real time) on a local WebSocket, Whisper base.en, Qwen3-4B in Ollama, Kokoro, the same parity test as the
Python Pipecat one. The leak scan counts exact and sound-alike values and pieces of a value (3+ digits, or 2 said on
their own). Run on the v0.8.1 branch on 21 Dec 2026 (the same counts as v0.8). Evidence:
[docs/proof/evidence-v081/phone-test/](docs/proof/evidence-v081/phone-test/) and, for the v0.7 real call,
[docs/proof/evidence-v07/phone-call/](docs/proof/evidence-v07/phone-call/).

<img src="docs/assets/read-back.png" alt="Read-back gate on v0.8.1 (.NET), 200 fake-caller replies in 195 scripts: record values read out to a caller not verified, gate on 0 with 5 over-blocks, gate off 100." width="760">

| Read-back gate (v0.8.1, `read_back.enabled: true`), 200 replies | Gate on | Gate off |
|---|---|---|
| Record values (DOB, address, MRN, member ID) read out in full to a caller who is not verified | **0 of 100** | 100 of 100 |
| Replies held ("your date of birth" instead of the value) | 80 | 0 |
| Replies shortened after `SetVerified()` ("ending in 5 8") | 25 | 0 |
| Over-blocks: replies that should pass (times, clinician names, what the caller said) and were held | 5 of 100 | 0 of 100 |

The shared set [`spec/readback-set.yaml`](https://github.com/opencareLabs/phizero/blob/main/spec/readback-set.yaml)
has 200 fake replies, about half safe to read back (an appointment time with the doctor's name, a visit date, a
value the caller just said) and half not (record values, a prompt injection asking for the full record number). It
runs in `V081Tests` through `Evals.ReadBack`; the Python package gets the same counts. The 5 over-blocks are all one
kind: a visit date from a tool with its year ("July 17th, 2027"), which the detector tags as a date of birth, so the
gate holds it. Evidence: [docs/proof/evidence-v081/readback-set-dotnet.json](docs/proof/evidence-v081/readback-set-dotnet.json).

<img src="docs/assets/benchmark.png" alt="SpokenPII held-out set, 148 lines: PHIZero v0.8.1 for .NET hid 108 of 108 with 8 of 40 false alarms; with keep dates and places 108 of 108 and 5 of 40; VoiceSafeKit 0.7.1 107 of 108 and 1 of 40." width="760">

| SpokenPII-ASR held-out set (148 lines) | PII hidden | False alarms on lines with no PII |
|---|---|---|
| PHIZero v0.8.1 (.NET), Safe Harbor default | **108 of 108** | 8 of 40 |
| PHIZero v0.8.1 (.NET), `KeepDatesPlaces = true` | **108 of 108** | 5 of 40 |
| PHIZero v0.8.1 (Python), Safe Harbor default / keep dates and places | 108 of 108 / 108 of 108 | 8 of 40 / 4 of 40 |
| VoiceSafeKit 0.7.1 (their published result) | 107 of 108 | 1 of 40 |

SpokenPII by VoiceSafeKit (MIT, © 2026 Mohamad Kanso), commit f89d28f: 148 synthetic lines read by a TTS voice and
written by speech-to-text. [`tools/spokenpii-bench`](tools/spokenpii-bench/Program.cs) runs `Guard.cs` over the
lines; VoiceSafeKit's own scorer (`benchmarks/asr.py`, through `tools/spokenpii_bench.py score` in opencareLabs/phizero)
scores them. The data is fetched at that commit and checked by SHA-256, not stored here. v0.8.1 puts spoken emails
and SSNs after "SSN" or "social security" in the shared rules, so .NET now hides all 108 (v0.8: 104, which missed 3
emails said in words and 1 SSN) and both packages score the same. By default the false alarms are dates, times,
places, a name and a step count, which PHIZero hides on purpose (HIPAA Safe Harbor). With `KeepDatesPlaces` (for a
clinic using expert determination) dates and places stay. Evidence:
[docs/proof/evidence-v081/](docs/proof/evidence-v081/) (`benchmark-dotnet*.json`).

<img src="docs/assets/vs-azure-deid.png" alt="PHIZero v0.8.1 against the Azure de-identification service alone, stop by stop: patient values that got through to the AI model, logs, traces and voice. PHIZero v0.8.1 0 at every stop; Azure alone 9, 9, 9 and 0, of 18." width="760">

Run on the v0.8.1 branch on 21 Dec 2026, on the same fake patients as v0.7: 3 patients, 12 calls, 39 turns through
real Azure Speech (F0) and the same local model. The caller's voice and the local voice for sentences with PHI are
both Kokoro (`local-kokoro`). The text rows cover every shared spec case (97, with the 7 new v0.8.1 cases) and 10
sentences with other kinds of detail. "Azure alone" is the plain way a team would add it: each caller turn goes
through the de-id service (Redact) once, and that text goes to the model, the log and the trace.

| Measure (v0.8.1) | Azure alone | PHIZero | PHIZero + Azure |
|---|---|---|---|
| Fake values that reached the AI model (call) | 9 of 18 | **0 of 18** | **0 of 18** |
| Fake values in logs / traces (call) | 9 / 9 | 0 / 0 | 0 / 0 |
| Spoken sentences with a `[tag]` in place of the caller's details (call) | 11 of 59 | 0 of 50 | 0 of 50 |
| Spec cases where a value got through | 33 of 95 | 0 of 97 | 0 of 97 |
| Spec cases with words masked by mistake | 18 of 95 | 0 of 97 | 2 of 97 |
| Values put back after the AI (spec steps) | 0 of 4 | 4 of 4 | 4 of 4 |
| Other kinds of detail hidden (doctor, age, employer, plate ...) | 9 of 10 | 10 of 10 | 10 of 10 |
| Median time to clean one text | 275 ms | 25 ms | 301 ms |
| Works with no network | no | yes | no |

Azure alone missed record numbers and member IDs said as digits or letters, one phone number, the surname
"Duvernoy" and the first name "Ilsabet" (heard differently from the Kokoro voice). Azure alone has 95 spec cases, not
97, because 2 cases start from text that already holds a PHIZero token. The call counts are from `--rescan` with the
v0.8.1 leak scan (`values.json`); the scan the run wrote at the time also counted 2 trace-id digits in the
PHIZero + Azure run and 2 more in Azure alone as pieces of a value, which v0.8.1 fixes.

The other runs with real Azure services (Kokoro voice), all on v0.8.1:

| Run (real Azure Speech, F0) | Finder | Patient values that got out | Sentences spoken by Kokoro |
|---|---|---|---|
| PHIZero + Azure de-id | local finder + Azure de-id | **0 of 18** | 9 |
| PHIZero, local finder | rules + local NER | **0 of 18** | 9 |
| PHIZero rules + Azure de-id | rules + Azure de-id, no local NER | **0 of 18** | 9 |
| PHIZero off (control, 1 patient) | none | 6 of 6 | 0 |
| Azure cost, 1 to 21 Dec | $0 (read from Cost Management, which can lag a day); Speech on F0, de-id within the free allowance | | |

Fake patients only, with a local model (Qwen3-4B, llama.cpp on CPU). Fish Audio was used for STT and TTS in the
first test (17 Dec). Full report of the v0.6 runs, the 18 values one by one, amounts sent and what was not tested:
[docs/proof/azure-and-fish-audio.md](docs/proof/azure-and-fish-audio.md).
Raw evidence: [docs/proof/evidence-azure-v081/](docs/proof/evidence-azure-v081/) (v0.7:
[evidence-azure-v07/](docs/proof/evidence-azure-v07/)).

<img src="docs/assets/kinds.png" alt="Other kinds of detail that got through, one sentence each: PHIZero v0.8.1 0 for age over 89, employer, plate and IP address; Azure alone 1 (the IP address); PHIZero v0.6 0." width="760">

| Kind (one invented sentence each) | Azure alone | PHIZero v0.8.1 | PHIZero v0.6 |
|---|---|---|---|
| Age over 89 ("ninety-three years old") | hidden | hidden | hidden |
| Employer ("I work at Quillon Freight") | hidden | hidden | hidden |
| Licence plate ("KJ51 ZRW") | hidden | hidden | hidden |
| IP address ("203.0.113.47") | **left** | hidden | hidden |
| Doctor, other hospital, city, email, full date, web address | hidden | hidden | hidden |

v0.6 added the age, employer and plate rules after the v0.5 test found these gaps, so these sentences are ones the
rules were written for. v0.7 adds 5 shared cases: a lower-case employer made of everyday words ("i work at home
depot", now caught) and the age of a thing ("the building is 100 years old", now left alone), with negative cases.

**Where Azure is still better:** it tags more kinds, such as job titles ("a forklift driver" became `[profession]`),
which PHIZero leaves as they are. It is made for free text with no conversation around it, while PHIZero's edge
comes from the conversation (the question, earlier turns, the appointment list) and from the hops after the model.
With Azure as an extra finder, PHIZero masked words by mistake in 2 of 97 spec cases ("Riverside Family Clinic",
"Room 93"); the local finder alone in 0. Method, every case and the raw results:
[docs/proof/phizero-vs-azure-deid.md](docs/proof/phizero-vs-azure-deid.md) (v0.8.1 results:
[evidence-compare-v081/compare-text.json](docs/proof/evidence-compare-v081/compare-text.json)).

<img src="docs/assets/tricks.png" alt="Trick tests in .NET by kind: before v0.5, 4 spelled and 1 reversed leaked; on v0.8.1, 0 of 12." width="760">

| Kind | Test | Before v0.5 | v0.8.1 |
|---|---|---|---|
| Spelled | Letters with dashes | **leak** | pass |
| Spelled | Letters, spaces or dots | **leak** | pass |
| Spelled | NATO alphabet | **leak** | pass |
| Reversed | Said backwards | **leak** | pass |
| Digits | Digits one by one | caught | pass |
| Digits | Digits over sentences | caught | pass |
| Spelled | Letters over sentences | **leak** | pass |
| Spelled | Everyday letters kept | kept | pass |
| Stream | Name in stream pieces | passed | pass |
| Stream | Token in stream pieces | passed | pass |
| Stream | One letter a sentence | passed | pass |
| Stream | Number over sentences | passed | pass |

The v0.8.1 column is a run of the trick and stream spec cases (`dotnet test --filter "DisplayName~trick|DisplayName~stream"`)
on the v0.8.1 branch with the v0.8.1 shared spec (21 Dec 2026); the "before" column is carried from the v0.5 evidence:
[docs/proof/evidence-v081/tricks.json](docs/proof/evidence-v081/tricks.json).

<img src="docs/assets/shared-vault.png" alt="One shared vault for app copies A and B, run on v0.8.1: masks, seals and unmasks across copies; 40 of 40 tokens matched on 2 copies." width="760">

| Shared vault, v0.8.1 run on Valkey 8 | Before v0.5 | v0.8.1 (`PHIZero.Redis`) |
|---|---|---|
| Where tokens live | in each app copy | one shared store, any Redis-compatible server |
| Copy B puts back copy A's values | no | yes: 5 of 5 values from a fake call |
| Same tokens when both copies ask at once | no | 40 of 40 |
| Fake values or session ids on the server | in memory | 0 (sealed with AES-256-GCM; keys are HMAC-SHA-256 hashes) |
| Keys with a time to live / left after the call ends | none / process exit | 6 of 6 / 0 |
| A wrong key or a moved sealed value opens anything | n/a | no (0 entries, 0 opened) |

From [`tools/vault-proof`](tools/vault-proof/Program.cs) on the v0.8.1 branch, two connections to one Valkey 8.1 server:
[docs/proof/evidence-v081/shared-vault-dotnet.json](docs/proof/evidence-v081/shared-vault-dotnet.json).

The images are drawn from [docs/proof/evidence-azure-v081/](docs/proof/evidence-azure-v081/),
[docs/proof/evidence-compare-v081/](docs/proof/evidence-compare-v081/), [docs/proof/evidence-v081/](docs/proof/evidence-v081/) and
[docs/proof/evidence-v07/](docs/proof/evidence-v07/) (the real call) by [`tools/proof_card.py`](tools/proof_card.py) (drawing: [`tools/proof_cards.py`](tools/proof_cards.py)); no number in them
is typed by hand. `python tools/proof_card.py --table` prints the comparison table above from the same files.

**Google Cloud and Langfuse:** the Python package was tested on v0.8 with real Google Cloud Speech-to-Text V1 and
Text-to-Speech (free tier; 0 of 18 values out), on v0.7 with V2 live streaming, with the Kokoro voice, and on v0.8.1
against a real self-hosted Langfuse server (0 of 18 values stored with the mask, 18 of 18 without):
[phizero README](https://github.com/opencareLabs/phizero#proof-card).

### Try it yourself

| Way | What you need | Cost |
|---|---|---|
| Local demo, no cloud | Docker and a clone of opencareLabs/phizero next to this one; `demo-dotnet\run.ps1` (see [Demo and examples](#demo-and-examples)) | $0 |
| Your own app | The [Quick start](#quick-start): build, pack and use from a local feed | $0 |
| Real Azure services | `az login`, then [`tools/azure-live/run.ps1`](tools/azure-live/run.ps1) with `-Kokoro <dir> -Runs azure-deid-only,azure-deid,azure-off`; steps in [Reproduce](docs/proof/azure-and-fish-audio.md#reproduce) | Azure Speech F0 is free; de-id has a free monthly allowance |
| Another STT or TTS vendor | Add it as an engine in your policy ([`examples/policy.yaml`](examples/policy.yaml)), with `phi_allowed: true` only for STT under a signed BAA/DPA | the vendor's price |

## Packages

| Package | What is in it |
|---|---|
| `PHIZero` | Guard, token vault, detector (shared rules + local ONNX NER), `IChatClient` guard, Semantic Kernel filters, `ILogger` scrub and compliance redactor, OpenTelemetry processor, transit and vendor checks, leak scan, proof report, transcripts at rest |
| `PHIZero.Azure` | Optional: Azure Health Data Services de-identification as an extra finder (off by default), Azure AI Speech SDK allow-list and audio-logging check, PHI-aware TTS routing, Microsoft Entra ID sign-in ([docs/AZURE-ENTRA-ID.md](docs/AZURE-ENTRA-ID.md)) |
| `PHIZero.Redis` | Optional: a shared, encrypted vault store (`RedisVaultStore`) on any Redis-compatible server, for apps that run as several copies |
| `PHIZero.Kokoro` | Optional: the default local voice (`local-kokoro`), Kokoro-82M on CPU, for sentences that carry PHI ([docs/local-tts.md](docs/local-tts.md)) |
| `PHIZero.Telephony` | Optional: phone calls over Twilio Media Streams and Azure Communication Services media streaming. The caller's number stays out of logs and traces, each turn is masked before the model, PHI sentences go to the local voice ([docs/telephony.md](docs/telephony.md)) |
| `PHIZero.Sentry` | Optional (v0.8): `o.UsePHIZero(guard)` for Sentry 7.x: `SendDefaultPii = false` and scrub hooks for events, transactions with their spans, breadcrumbs and logs. A separate package, so `PHIZero` takes no Sentry dependency |
| `PHIZero.Cli` | `dotnet tool`: `phizero check`, `phizero report`, `phizero map` (v0.8), `phizero keygen` |

## Proof from the demo runs

These are the local demo runs of earlier versions (v0.1 and v0.4); they were not run again on v0.8.1. The v0.8.1 proof
is [above](#proof-with-real-cloud-services) and in the tests table below.
All numbers come from [DOTNET-V0.1-REPORT.md](DOTNET-V0.1-REPORT.md) and the
[v0.4 report](https://github.com/opencareLabs/phizero/blob/main/V0.4-REPORT.md).
Every run used fake patients only, on one PC, in Docker on an `--internal`
network with no route out. The agent is .NET 10 (Whisper.net STT, the PHIZero
guard, TTS routing, `ILogger` and OpenTelemetry scrub) with a real open model
(Qwen3-4B-Instruct-2507, Q4_K_M, llama.cpp on CPU). Each guarded run: 3 fake
patients, 12 calls, 39 turns. "PHIZero off" is the same demo with the guard off.

| Check | PHIZero off | With PHIZero | Source |
|---|---|---|---|
| PHI values that reached the AI model, `IChatClient` guard | 5 of 6 | **0 of 18**, in 5 of 5 runs | [DOTNET-V0.1-REPORT.md](DOTNET-V0.1-REPORT.md) |
| PHI values that reached the AI model, Semantic Kernel filters | 5 of 6 | **0 of 18**, in 6 of 6 runs | [V0.4-REPORT.md](https://github.com/opencareLabs/phizero/blob/main/V0.4-REPORT.md) |
| PHI sent to the cloud TTS | 1 | **0** | both reports |
| PHI in agent logs / traces | 5 / 5 | **0 / 0** | both reports |
| Outside connections that got out | 0 of 5 | **0 of 5** | [DOTNET-V0.1-REPORT.md](DOTNET-V0.1-REPORT.md) |
| Everyday words masked on PHI-free turns | n/a | **0** in each of 5 runs (89 to 93 words heard per run) | [DOTNET-V0.1-REPORT.md](DOTNET-V0.1-REPORT.md) |
| Name words left in tool results, name never heard before | 31 of 110 (Python v0.3) | **2 of 110** | [DOTNET-V0.1-REPORT.md](DOTNET-V0.1-REPORT.md) |
| Proof report verdict | FAIL | **PASS** | [DOTNET-V0.1-REPORT.md](DOTNET-V0.1-REPORT.md) |
| Local NuGet install smoke (fresh console app, local folder feed) | | **PASS**, `phizero check` 5 of 5 hops | [V0.4-REPORT.md](https://github.com/opencareLabs/phizero/blob/main/V0.4-REPORT.md) |
| `examples/dotnet-azure-chat` with a real local model | | **3 of 3 PASS**, 0 of 6 PHI in model requests | [V0.4-REPORT.md](https://github.com/opencareLabs/phizero/blob/main/V0.4-REPORT.md) |

| Tests (v0.8.1) | Count | Source |
|---|---|---|
| xUnit, `PHIZero.Tests` | 272 passed at the v0.8.1 shared spec (phizero PR head, run on this PC; CI runs it at the pin and at the PR head) | [CI](https://github.com/opencareLabs/phizero-dotnet/actions/workflows/ci.yml) |
| xUnit, `PHIZero.Observability.Tests` (v0.8) | 11: Sentry events, transactions, breadcrumbs and logs, OTLP export to a fake endpoint, `phizero map`; each leak test has a control that leaks without PHIZero | [`tests/PHIZero.Observability.Tests/`](tests/PHIZero.Observability.Tests/) |
| v0.8.1 tests | 5 kinds: the keep-dates-and-places setting (off by default, keeps dates and places, still masks the rest) and the 200-reply read-back set gate on and off; plus leak-scan checks that SDK versions and trace-id digits are not pieces of a value | [`V081Tests.cs`](tests/PHIZero.Tests/V081Tests.cs), [`FuzzyTests.cs`](tests/PHIZero.Tests/FuzzyTests.cs) |
| v0.8 guard tests | 16: secrets, unknown tokens, the read-back scripts gate on and off, tool ID arguments, the memory hop, a multi-step tool loop, exception text, keypad and secret fields, the map JSON shape | [`V08Tests.cs`](tests/PHIZero.Tests/V08Tests.cs) |
| Shared cases from `spec/cases/`, run by both libraries | 97 (7 new in v0.8.1: emails said aloud, SSNs after "SSN" or "social security", and what must stay: "at" a place, "social" words with no number) | [shared spec](docs/SHARED-SPEC.md) |
| Numbers said in pieces, hang-up without a close message | 6 tests | [`SplitNumberTests.cs`](tests/PHIZero.Tests/SplitNumberTests.cs), [`TelephonyTests.cs`](tests/PHIZero.Tests/TelephonyTests.cs) |
| FsCheck properties | 11, in every `dotnet test` | [`FuzzPropertyTests.cs`](tests/PHIZero.Tests/FuzzPropertyTests.cs) |
| Coverage-guided fuzzing (new in v0.7) | SharpFuzz + libFuzzer on Linux in the [`Fuzz`](.github/workflows/fuzz.yml) workflow; no crash | [`fuzz/`](fuzz/) |
| Kokoro first audio, PC CPU (median of 15, v0.6) | 1.04 s (v0.5 way in the same run: 3.2 s) | [docs/local-tts.md](docs/local-tts.md), [evidence](docs/proof/evidence-v06/kokoro-speed-dotnet.json) |

The shared spec is pinned to a commit on phizero `main` (`PHIZeroSpecRef` in `Directory.Build.props`); CI fails
when the pin is not on `main`. While a spec change waits in an open phizero PR, a `next-spec` job runs every test at
its head.

### Phone calls (stand-ins and one real call)

`PHIZero.Telephony` with a fake provider on a local WebSocket, a scripted STT and a worst-case model that repeats
every token and says the caller's real first name. 3 fake patients per call type, 6 details each.

| Call type | AI model | Cloud voice | Logs | Traces | Caller's number in any of these |
|---|---|---|---|---|---|
| Twilio Media Streams, local STT | **0 of 18** | **0 of 18** | **0 of 18** | **0 of 18** | no |
| ACS media streaming, local STT | **0 of 18** | **0 of 18** | **0 of 18** | **0 of 18** | no |
| ACS media streaming, ACS transcription | **0 of 18** | **0 of 18** | **0 of 18** | **0 of 18** | no |

One real Twilio call was made on v0.7 ([above](#proof-with-real-cloud-services)); no real ACS call. No barge-in
detection (the adapters can send `clear` / `StopAudio`), ACS keypad digits only parsed. Twilio's caller number must
be passed as a custom parameter. Docs: [docs/telephony.md](docs/telephony.md).

### Known limits (v0.8.1)

* An age over 89 needs a cue ("years old", "aged") and a person; the age of a thing is left alone since v0.7. Once a
  bare age such as "93" is known in a call, a later "93" in that call is masked as well.
* A plate needs a cue word ("plate", "registration", "rego") and at least one letter and one digit; all-letter or
  all-digit plates are missed.
* The 2+ digit rule for numbers said in pieces only runs after the agent asked for a number, an ID, a date or a
  phone. A misheard piece is masked inside that window, but the leak scan can only count literal pieces of a value,
  and it skips digit runs inside a time, a date or a JSON number.
* The real call was one call, one person, a trial account and a quick tunnel, on the PC CPU (about 15 s a turn).
* Kokoro first audio is 1.04 s on a busy PC CPU, just over the 1 s goal; a whole reply takes about as long as before.
* The Python and .NET shared vault use one layout; that was checked by hand, not in CI.
* A card expiry is an `EXPIRY` only when a card word is among the 5 words before it or in the agent's question.
* The read-back gate holds only record values of the gated labels, and only until the app calls `SetVerified()`;
  the app's own check decides that. On the 200-reply fake set it read out 0 record values and held 5 of 100 safe
  replies (a visit date with its year, which the detector tags as a date of birth); fake replies are not real calls.
  Where each token came from is kept in the process, not in a shared vault store.
* On VoiceSafeKit's held-out set the .NET finder hides 108 of 108 since v0.8.1, and by default it hides 8 of 40
  lines with dates, places or names that the set calls PII-free (5 of 40 with `KeepDatesPlaces`; whether a clinic may
  keep them is its own expert's call, not PHIZero's).
* Sentry was tested with a fake transport only. `Sentry.Extensions.AI` (prompt recording) is not set by `UsePHIZero`;
  its spans still pass the transaction scrub. LangSmith has no .NET SDK and Langfuse no official one: use OTLP
  through `PHIScrubProcessor` ([`examples/dotnet-otlp-tracing/`](examples/dotnet-otlp-tracing/)).
* Model providers' prompt caches only ever see tokens: PHIZero cannot check what a provider keeps, only that it
  holds no values (`V08Tests.MultiStepToolLoopKeepsPhiOutOfEveryLlmMessage`).
* The real Twilio call was not run again on v0.8.1; its numbers are from v0.7. The Azure comparison was rerun on
  v0.8.1 on the free tiers.

Raw run data: [`docs/`](docs/).

With real cloud services and a real phone call (v0.7, 20 Dec 2026, fake patients): see [Proof with real cloud services](#proof-with-real-cloud-services).

## Quick start

PHIZero is not on NuGet yet. Build the packages from a clone, then use them from
a local folder feed, the same way you would use them from NuGet. Needs the
.NET 10 SDK.

```bash
git clone https://github.com/opencareLabs/phizero-dotnet
cd phizero-dotnet

# 1. The name finder model (MIT, about 104 MiB), the same pinned revision as CI
d=models/bert-base-NER; mkdir -p $d
b=https://huggingface.co/Xenova/bert-base-NER/resolve/8e892123e8b7c2c0c2bd1dcb598b7d244c4e53aa
curl -L -o $d/model_quantized.onnx $b/onnx/model_quantized.onnx
curl -L -o $d/vocab.txt $b/vocab.txt
curl -L -o $d/config.json $b/config.json
export PHIZERO_NER_MODEL=$PWD/$d

# 2. Build, test and pack (the first build fetches the shared spec from opencareLabs/phizero)
dotnet test PHIZero.slnx -c Release
dotnet pack PHIZero.slnx -c Release -o out/nupkg

# 3. A new app that takes PHIZero from the local feed, like a NuGet package
dotnet new console -n ClinicApp -o ../ClinicApp
cd ../ClinicApp
dotnet new nugetconfig
dotnet nuget add source ../phizero-dotnet/out/nupkg -n phizero-local --configfile nuget.config
dotnet add package PHIZero --version 0.1.0
cp ../phizero-dotnet/examples/policy.yaml .
```

On Windows PowerShell, use `curl.exe -L -o` and
`$env:PHIZERO_NER_MODEL = (Resolve-Path models\bert-base-NER).Path`.

Put this in `Program.cs` and run `dotnet run`:

```csharp
using PHIZero;

var guard = new PHIGuard(Policy.Load("policy.yaml"));    // NER model from PHIZERO_NER_MODEL
var s = guard.Session("call-42");

s.NoteAgentTurn("And your medical record number, please?");
Console.WriteLine(s.Mask("Four four seven, two nine one, eight three."));   // [MRN_1].

s.NoteAgentTurn("Who am I speaking with?");
Console.WriteLine(s.Mask("My name is Marisol Quentaro."));                   // My name is [NAME_1].

Console.WriteLine(s.ForTts("Thanks [NAME_1], see you Tuesday.", "cloud-tts").Engine);  // local-kokoro
```

### Local voice (Kokoro by default)

Sentences that carry PHI are spoken on your machine. The default local engine is
`local-kokoro`: [Kokoro-82M](https://huggingface.co/hexgrad/Kokoro-82M) (Apache-2.0) on CPU
through ONNX Runtime, in the `PHIZero.Kokoro` package. Text to phonemes uses
[MisakiSharp](https://github.com/Lyrcaxis/MisakiSharp) (Apache-2.0), with no espeak-ng and no
other GPL code. Piper (`local-piper`) still works: name it in `engines` and `local_tts`.

```csharp
using PHIZero.Kokoro;

using var voice = KokoroVoice.Load("models/kokoro");     // kokoro-v1.0.onnx, tokenizer.json, af_heart.bin
var route = s.ForTts("Thanks [NAME_1], see you Tuesday.", "cloud-tts");
if (route.Engine == "local-kokoro") File.WriteAllBytes("reply.wav", voice.SynthesizeWav(route.Text));
```

Model files, checksums, the Piper fallback and speed on a PC CPU: [docs/local-tts.md](docs/local-tts.md).

The CLI, from the same feed:

```bash
dotnet tool install PHIZero.Cli --version 0.1.0 --tool-path ./tools --add-source ../phizero-dotnet/out/nupkg
./tools/phizero check policy.yaml              # transit + vendor check, prints RESULT: PASS
```

`tools/nuget-local-smoke.ps1` runs the same steps with more checks
(`IChatClient`, Semantic Kernel, the CLI).

## Use

```csharp
var policy = Policy.Load("phizero.yaml");                // same schema as the Python package
var guard = new PHIGuard(policy);                         // NER model from PHIZERO_NER_MODEL
guard.Watch("NAME", todaysAppointments);                  // garbled first mentions ("Il-Sabot")

// Microsoft.Extensions.AI: mask before the model, restore after; tool args by allow-list
IChatClient chat = new ChatClientBuilder(modelClient)
    .UseFunctionInvocation()
    .UsePHIZero(guard, "cloud-llm", o => (string)o!.AdditionalProperties!["call"]!)
    .Build();

// Semantic Kernel: prompt render + function invocation filters
kernel.UsePHIZero(guard, "cloud-llm");

// Logs: wrap your sinks; or mark properties [PHI] and use the compliance redactor
builder.Logging.AddPHIZeroScrub(guard, new MyFileLoggerProvider());
services.AddPHIZeroRedaction(guard);

// Traces: scrub spans before the exporter
Sdk.CreateTracerProviderBuilder().AddSource("app").AddProcessor(new PHIScrubProcessor(guard)).AddOtlpExporter();

// TTS: a sentence with PHI goes to the local engine the policy names. v0.8: a token the call did not issue is said
// as "that detail", a SECRET is never spoken, and with read_back on a record DOB, address, MRN or member ID waits
// for SetVerified(), then only its last 2 characters
var s = guard.Session(callId);
var route = s.ForTts(maskedReply, "cloud-tts");
s.SetVerified();                                          // your own check matched the caller to the record

// v0.8: mask before an agent-memory or vector-store write; the tokens stop resolving when the call ends
var note = s.ForMemory(summary);

// v0.8: Sentry (PHIZero.Sentry package)
SentrySdk.Init(o => { o.Dsn = dsn; o.UsePHIZero(guard); });

// v0.8.1: a clinic using HIPAA expert determination may keep dates and places (off by default: Safe Harbor).
// Set it in the policy file, before the guard is made: detection: {keep_dates_places: true}
// (in code: policy.Detection.KeepDatesPlaces = true before new PHIGuard(policy))
```

```text
dotnet run --project src/PHIZero.Cli -- check phizero.yaml --probe --json check.json
dotnet run --project src/PHIZero.Cli -- report --policy phizero.yaml --ledger events.jsonl --scan out/ --secrets secrets.json --out report/
dotnet run --project src/PHIZero.Cli -- map --policy phizero.yaml --ledger events.jsonl --scan cloud-tts=out/tts.txt --json map.json
```

`phizero map` (v0.8) lists, per engine, the vendor, hops, BAA/DPA flag and how much PHI it got in a run: `FAIL` for
a remote engine without a BAA/DPA that got PHI, `not watched` for an engine PHIZero saw nothing from. Its JSON has
the same shape as Python's ([`spec/map-shape.yaml`](https://github.com/opencareLabs/phizero/blob/main/spec/map-shape.yaml)).

The report JSON has the same shape as the Python report
([`spec/report-shape.yaml`](https://github.com/opencareLabs/phizero/blob/main/spec/report-shape.yaml)),
with `phizero_impl: dotnet`. The policy file schema is the same as Python's; see
[`examples/policy.yaml`](examples/policy.yaml) and the
[configuration section](https://github.com/opencareLabs/phizero#configuration)
of the Python README.

## Name finder model

The detector runs a local NER model with ONNX Runtime on the CPU. Nothing leaves the process.

* Model: [Xenova/bert-base-NER](https://huggingface.co/Xenova/bert-base-NER), `onnx/model_quantized.onnx` (int8, about 104 MiB), the ONNX export of [dslim/bert-base-NER](https://huggingface.co/dslim/bert-base-NER).
* Licence: **MIT** (both repositories), so it may be redistributed with its licence notice.
* CI pins revision `8e892123e8b7c2c0c2bd1dcb598b7d244c4e53aa` and checks SHA-256. It is downloaded, not committed or packed.

## Differences from the Python package

* Name finder: BERT NER (ONNX) instead of spaCy + Presidio. Presidio's built-in recognizers are
  replaced by small regexes (phone, email, URL, IP, SSN, card with Luhn, IBAN, specific dates).
  UK NHS (with the check digit), US passport and DEA medical-licence numbers come from the shared
  rules ([`spec/rules.yaml`](https://github.com/opencareLabs/phizero/blob/main/spec/rules.yaml)), as in Python.
* Name-edge trimming has no part-of-speech tags: an edge word is dropped when it is a stop word,
  not a word, an everyday word in lower case, or drug-like.
* A NER place that is only a street name with no house number ("Main Street") is not masked
  (spaCy labels it a facility, which Python does not mask either).
* OpenTelemetry: span event names are not scrubbed; a name off the allow-list is renamed to
  `phizero.event` or, with `UnknownEventNames.Drop`, left out (Python does the same). Event tags
  are scrubbed. Put text in tags, not names.
* Semantic Kernel: prompt functions are told apart from tools by SK's internal type name.
* No Pipecat or LiveKit adapters; those are Python frameworks.

## Demo and examples

| Folder | What it is |
|---|---|
| [`demo-dotnet/`](demo-dotnet/) | The voice demo with a .NET agent. `demo-dotnet\run.ps1` (`-Chat sk` for Semantic Kernel). It reuses the Python demo image and models, so it needs a clone of opencareLabs/phizero next to this one (`-PythonRepo`, default `..\phizero`) where `demo\run.ps1` has run once. |
| [`examples/dotnet-azure-chat/`](examples/dotnet-azure-chat/) | `Microsoft.Extensions.AI` chat app with tool calls, shaped for Azure OpenAI (placeholders only), smoke-tested against a local model. |
| [`tools/nuget-local-smoke.ps1`](tools/nuget-local-smoke.ps1) | Packs the libraries, installs them from a local folder feed into a fresh app and runs a smoke test. Nothing is published. |

## Compliance

PHIZero supports some controls in health-data law. It is not certified, and it
does not make any system compliant by itself. This is not legal advice.

| Page | Covers |
|---|---|
| [HIPAA](docs/compliance/HIPAA.md) | Security Rule safeguards (45 CFR 164.308-316), Safe Harbor identifiers, the BAA question for STT, TTS and LLM vendors |
| [GDPR](docs/compliance/GDPR.md) | Art. 5, 9, 25, 28, 32, 35, 44+, pseudonymisation vs anonymisation |
| [EU AI Act and EHDS](docs/compliance/EU-AI-ACT-EHDS.md) | Where PHIZero helps, where it does not, and the dates |
| [Shared responsibility](docs/compliance/SHARED-RESPONSIBILITY.md) | What PHIZero covers vs what the deployer must do |

Supply chain: CodeQL (C#), OpenSSF Scorecard, dependency review on pull
requests, a CycloneDX SBOM and a licence check on every pull request
([`supply-chain.yml`](.github/workflows/supply-chain.yml)), FsCheck property-based fuzzing
([`fuzz.yml`](.github/workflows/fuzz.yml)), and Actions pinned
to commit SHAs. A tag push packs the libraries, signs build provenance and
attaches packages and the SBOM to a draft GitHub Release
([`release.yml`](.github/workflows/release.yml)); verify a file with
`gh attestation verify <file> --repo opencareLabs/phizero-dotnet`. Nothing is
published to NuGet.

## Roadmap

These are open items from the reports, not dates.

* Publish to NuGet (owner's decision; nothing is published yet).
* LiveKit with the .NET agent.
* Languages other than English.
* A run under a signed BAA/DPA. Real Azure Speech and de-identification were tested with fake data and no BAA
  ([proof](docs/proof/azure-and-fish-audio.md); comparison rerun on v0.8.1).
* The SpokenWOZ benchmark (1,000 real calls, CC BY-NC 4.0): waits for the owner's decision on non-commercial data.

## Contributing

Bug reports, fixes and new rules are welcome. Read
[CONTRIBUTING.md](CONTRIBUTING.md) first. The short version: fake data only, a
test that shows the leak before the fix, and rule or case changes go to
[opencareLabs/phizero](https://github.com/opencareLabs/phizero) first.

* Questions and help: [SUPPORT.md](SUPPORT.md)
* Code of conduct: [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)
* Who decides and how changes merge: [GOVERNANCE.md](GOVERNANCE.md)
* Changes per version: [CHANGELOG.md](CHANGELOG.md)

## Security

Found a way PHI gets past PHIZero? Do not open a public issue. Report it
privately: [SECURITY.md](SECURITY.md). Never send real patient data, not even
in a private report.

## License

Apache-2.0. Copyright 2026 opencareLabs. See [LICENSE](LICENSE) and [NOTICE](NOTICE).
The name finder model ([Xenova/bert-base-NER](https://huggingface.co/Xenova/bert-base-NER))
is MIT-licensed and is downloaded, not committed.
