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
> your own risk review. Alpha software: the packages are version 0.1.0, and
> `main` (this README) is PHIZero v0.6. This repository holds fake data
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

<img src="docs/assets/vs-azure-deid.png" alt="PHIZero v0.6 against the Azure de-identification service alone, stop by stop: patient values that got through to the AI model, logs, traces and voice. PHIZero v0.6 0 at every stop; Azure alone 9, 9, 9 and 0, of 18." width="760">

Run on v0.6 `main` on 18 Dec 2026, on the same fake patients: 3 patients, 12 calls, 39 turns through real Azure
Speech (F0) and the same local model. The caller's voice and the local voice for sentences with PHI are both Kokoro
(`local-kokoro`). The text rows cover every shared spec case (69, with the 12 new v0.6 cases) and 10 sentences with
other kinds of detail, also on v0.6. "Azure alone" is the plain way a team would add it: each caller turn goes
through the de-id service (Redact) once, and that text goes to the model, the log and the trace.

| Measure (v0.6) | Azure alone | PHIZero | PHIZero + Azure |
|---|---|---|---|
| Fake values that reached the AI model (call) | 9 of 18 | **0 of 18** | **0 of 18** |
| Fake values in logs / traces (call) | 9 / 9 | 0 / 0 | 0 / 0 |
| Spoken sentences with a `[tag]` in place of the caller's details (call) | 11 of 59 | 0 of 51 | 0 of 50 |
| Spec cases where a value got through | 23 of 68 | 0 of 69 | 0 of 69 |
| Spec cases with words masked by mistake | 11 of 68 | 0 of 69 | 2 of 69 |
| Values put back after the AI (spec steps) | 0 of 3 | 3 of 3 | 3 of 3 |
| Other kinds of detail hidden (doctor, age, employer, plate ...) | 9 of 10 | 10 of 10 | 10 of 10 |
| Median time to clean one text | 255 ms | 28 ms | 280 ms |
| Works with no network | no | yes | no |

Azure alone missed record numbers and member IDs said as digits or letters, one phone number, the surname
"Duvernoy" and the first name "Ilsabet" (heard differently from the Kokoro voice). The other kinds row was Azure 9,
PHIZero 7 of 10 in v0.5; v0.6 closed that gap (see the image below).

The other runs with real Azure services (v0.6, 18 Dec 2026, Kokoro voice):

| Run (real Azure Speech, F0) | Finder | Patient values that got out | Sentences spoken by Kokoro |
|---|---|---|---|
| PHIZero rules + Azure de-id | rules + Azure de-id, no local NER | **0 of 18** | 9 |
| PHIZero + Azure de-id | local finder + Azure de-id | **0 of 18** | 9 |
| PHIZero, local finder | rules + local NER | **0 of 18** | 9 |
| PHIZero off (control, 1 patient) | none | 6 of 6 | 0 |
| Shared spec cases | local finder 69 of 69; with Azure de-id 66 of 69 (Azure tags "Riverside Family Clinic", "Room 93" and relabels a plate) | | |
| Azure cost, 1 to 18 Dec | $0; Speech STT 8.0 min on F0, de-id 0.26 MB | | |

Fake patients only, with a local model (Qwen3-4B, llama.cpp on CPU). Fish Audio was used for STT and TTS in the
first test (17 Dec). Full report, the 18 values one by one, amounts sent, Azure cost and what was not tested:
[docs/proof/azure-and-fish-audio.md](docs/proof/azure-and-fish-audio.md).
Raw evidence: [docs/proof/evidence-azure-v06/](docs/proof/evidence-azure-v06/).

<img src="docs/assets/kinds.png" alt="Other kinds of detail that got through, one sentence each: PHIZero v0.6 0 for age over 89, employer, plate and IP address; Azure alone 1 (the IP address); PHIZero v0.5 1 each for age, employer and plate." width="760">

| Kind (one invented sentence each) | Azure alone | PHIZero v0.6 | PHIZero v0.5 |
|---|---|---|---|
| Age over 89 ("ninety-three years old") | hidden | hidden | **left** |
| Employer ("I work at Quillon Freight") | hidden | hidden | **left** |
| Licence plate ("KJ51 ZRW") | hidden | hidden | **left** |
| IP address ("203.0.113.47") | **left** | hidden | hidden |
| Doctor, other hospital, city, email, full date, web address | hidden | hidden | hidden |

v0.6 added the age, employer and plate rules after the v0.5 test found these gaps, and these 3 sentences are now
shared spec cases, so the v0.6 result here is on sentences the rules were written for. The 12 new spec cases test
other forms (spoken, misheard, lower case, said again later) and the everyday text that must stay. On those 12
cases, Azure alone let a value through in 3 (it missed "in her late nineties", "8-XYZ-42", "plate is kj51 zrw" and
a spoken plate) and changed everyday text in 5 (it tags job titles, "45 years old", "Mondays", "Room 93"); PHIZero
v0.6 in 0 and 0.

**Where Azure is still better:** it tags more kinds, such as job titles ("a forklift driver" became `[profession]`),
which PHIZero leaves as they are. It is made for free text with no conversation around it, while PHIZero's edge
comes from the conversation (the question, earlier turns, the appointment list) and from the hops after the model.
With Azure as an extra finder, PHIZero masked words by mistake in 2 of 69 spec cases ("Riverside Family Clinic",
"Room 93"); the local finder alone in 0. Method, every case and the raw results:
[docs/proof/phizero-vs-azure-deid.md](docs/proof/phizero-vs-azure-deid.md).

<img src="docs/assets/tricks.png" alt="Trick tests in .NET by kind: before v0.5, 4 spelled and 1 reversed leaked; on v0.6, 0 of 12." width="760">

| Kind | Test | Before v0.5 | v0.6 |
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

The v0.6 column is a run of `dotnet test --filter SpecCaseTests` on v0.6 `main` (18 Dec 2026):
[docs/proof/evidence-v06/tricks.json](docs/proof/evidence-v06/tricks.json).

<img src="docs/assets/shared-vault.png" alt="One shared vault for app copies A and B, run on v0.6: masks, seals and unmasks across copies; 40 of 40 tokens matched on 2 copies." width="760">

| Shared vault, v0.6 run on Valkey 8 | Before v0.5 | v0.6 (`PHIZero.Redis`) |
|---|---|---|
| Where tokens live | in each app copy | one shared store, any Redis-compatible server |
| Copy B puts back copy A's values | no | yes: 5 of 5 values from a fake call |
| Same tokens when both copies ask at once | no | 40 of 40 |
| Fake values or session ids on the server | in memory | 0 (sealed with AES-256-GCM; keys are HMAC-SHA-256 hashes) |
| Keys with a time to live / left after the call ends | none / process exit | 6 of 6 / 0 |
| A wrong key or a moved sealed value opens anything | n/a | no (0 entries, 0 opened) |

From [`tools/vault-proof`](tools/vault-proof/Program.cs) on v0.6 `main`, two connections to one Valkey 8.1 server:
[docs/proof/evidence-v06/shared-vault-dotnet.json](docs/proof/evidence-v06/shared-vault-dotnet.json).

The images are drawn from [docs/proof/evidence-azure-v06/](docs/proof/evidence-azure-v06/),
[docs/proof/evidence-compare-v06/](docs/proof/evidence-compare-v06/) and [docs/proof/evidence-v06/](docs/proof/evidence-v06/)
by [`tools/proof_card.py`](tools/proof_card.py) (drawing: [`tools/proof_cards.py`](tools/proof_cards.py)); no number in them
is typed by hand. `python tools/proof_card.py --table` prints the comparison table above from the same files.

**Google Cloud:** the Python package was tested on v0.6 with real Google Cloud Speech-to-Text and Text-to-Speech
and the Kokoro voice: [phizero proof](https://github.com/opencareLabs/phizero/blob/main/docs/proof/google-cloud.md).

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
| `PHIZero.Cli` | `dotnet tool`: `phizero check`, `phizero report`, `phizero keygen` |

## Proof from the demo runs

These are the local demo runs of earlier versions (v0.1 and v0.4); they were not run again on v0.6. The v0.6 proof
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

| Tests (v0.6) | Count | Source |
|---|---|---|
| xUnit, CI | 198 passed | [CI](https://github.com/opencareLabs/phizero-dotnet/actions/workflows/ci.yml) |
| Shared cases from `spec/cases/`, run by both libraries | 69 (12 new in v0.6: ages, employers, plates) | [shared spec](docs/SHARED-SPEC.md) |
| FsCheck properties | 11, in every `dotnet test` and the [`Fuzz`](.github/workflows/fuzz.yml) workflow; no crash | [`FuzzPropertyTests.cs`](tests/PHIZero.Tests/FuzzPropertyTests.cs) |
| Kokoro first audio, PC CPU (median of 15) | 1.04 s (v0.5 way in the same run: 3.2 s) | [docs/local-tts.md](docs/local-tts.md), [evidence](docs/proof/evidence-v06/kokoro-speed-dotnet.json) |

### Phone calls (v0.6, local stand-ins)

`PHIZero.Telephony` with a fake provider on a local WebSocket, a scripted STT and a worst-case model that repeats
every token and says the caller's real first name. 3 fake patients per call type, 6 details each.

| Call type | AI model | Cloud voice | Logs | Traces | Caller's number in any of these |
|---|---|---|---|---|---|
| Twilio Media Streams, local STT | **0 of 18** | **0 of 18** | **0 of 18** | **0 of 18** | no |
| ACS media streaming, local STT | **0 of 18** | **0 of 18** | **0 of 18** | **0 of 18** | no |
| ACS media streaming, ACS transcription | **0 of 18** | **0 of 18** | **0 of 18** | **0 of 18** | no |

No real Twilio or ACS call was made: no carrier audio, no barge-in detection (the adapters can send `clear` /
`StopAudio`), ACS keypad digits only parsed. Twilio's caller number must be passed as a custom parameter.
Docs: [docs/telephony.md](docs/telephony.md).

### Known limits (v0.6)

* An age over 89 needs a cue ("years old", "aged"); "the building is 100 years old" is masked too. Once a bare age
  such as "93" is known in a call, a later "93" in that call is masked as well.
* A lower-case employer made only of everyday words ("i work at home depot") is missed.
* A plate needs a cue word ("plate", "registration", "rego") and at least one letter and one digit; all-letter or
  all-digit plates are missed.
* Kokoro first audio is 1.04 s on a busy PC CPU, just over the 1 s goal; a whole reply takes about as long as before.
* Fuzzing here is property-based (FsCheck), not coverage-guided.
* The Python and .NET shared vault use one layout; that was checked by hand, not in CI.

Raw run data: [`docs/`](docs/).

With real cloud services (v0.6, 18 Dec 2026, fake patients): see [Proof with real cloud services](#proof-with-real-cloud-services).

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

// TTS: a sentence with PHI goes to the local engine the policy names
var route = guard.Session(callId).ForTts(maskedReply, "cloud-tts");
```

```text
dotnet run --project src/PHIZero.Cli -- check phizero.yaml --probe --json check.json
dotnet run --project src/PHIZero.Cli -- report --policy phizero.yaml --ledger events.jsonl --scan out/ --secrets secrets.json --out report/
```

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
  ([proof](docs/proof/azure-and-fish-audio.md)).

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
