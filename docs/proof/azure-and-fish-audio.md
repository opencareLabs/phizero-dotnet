# Proof: PHIZero for .NET with real Azure and Fish Audio services

Latest run: v0.6 on 18 Dec 2026, with the Kokoro voice (next section). First run: 17 Dec 2026, 08:49 to about 12:15 IST
(03:19 to 06:45 UTC), on `main` at `cf53030` plus the harness from branch `azure-live-test`. One Windows PC.
**Fake patients only.** For testing, Fish Audio was also used for STT and TTS in the first run.

## Re-run on v0.6 with the Kokoro voice (18 Dec 2026)

Date: 18 Dec 2026, about 21:00 to 21:50 IST (15:30 to 16:20 UTC). **Fake patients only.** Code: `main` at `169d61b`
(v0.6) plus this pull request: in `tools/azure-live` the caller audio is made with Kokoro (`af_heart`, `make_audio.py`,
`--network none`) and the sentences with PHI are spoken by `local-kokoro` (`PHIZero.Kokoro`, the v0.6 default; before,
a stand-in that only counted them). Library code (`src/`) not changed. Shared spec `f66a00e`. Azure only, on the same
existing resources: Speech **F0** (read live before the runs), de-identification in East US. No Fish Audio run this
time. Evidence: [`evidence-azure-v06/`](evidence-azure-v06/).

| Run | Finder | Watch list | Values that reached the AI | Cloud TTS | Logs | Traces | Sentences to Kokoro | Calls with every turn right |
|---|---|---|---|---|---|---|---|---|
| `azure-deid-only` | rules + **Azure de-id**, no local NER | off | **0 of 18** | 0 | 0 | 0 | 9 | 12 of 12 |
| `azure-deid` | local (rules + NER) + **Azure de-id** | on | **0 of 18** | 0 | 0 | 0 | 9 | 12 of 12 |
| `azure-local` | local (rules + NER) | on | **0 of 18** | 0 | 0 | 0 | 9 | 12 of 12 |
| `azure-off` (control, 1 patient) | none: PHIZero off | off | **6 of 6** | 1 | 6 | 6 | 0 | 4 of 4 |
| `azure-plain` (Azure de-id alone, no PHIZero) | Azure de-id `Redact` per turn | off | 9 of 18 | 0 | 9 | 9 | 0 | 12 of 12 |

Every one of the 18 values was caught in each guarded run (`values.json`: no value reached any sink).

Shared spec cases (`dotnet test --filter SpecCaseTests`, [`spec-cases.json`](evidence-azure-v06/spec-cases.json)):

| Finder | Passed | Failed | De-id calls | Text sent |
|---|---|---|---|---|
| Local (rules + NER), no Azure | **69 of 69** | 0 | 0 | 0 |
| Local + Azure de-id (`add`) | 66 of 69 | 3 | 182 | 6,572 bytes |
| Rules + Azure de-id, no NER (`replace`) | 66 of 69 | 3 | 182 | 6,575 bytes |

The 3 failures with Azure, in both modes: `appointment-list-adds-no-masks` (Azure tags "Riverside Family Clinic"),
`age-89-and-under-and-other-numbers-kept` (Azure tags "Room 93") and `plate-spoken-and-misheard` (an Azure tag
replaces PHIZero's `PLATE` label; the value is still masked).

Amounts: Speech STT 481.5 s of audio (8.0 min, 169 calls), Speech TTS 6,896 characters, de-id text 259,218 bytes
(well under 1 MB). Azure Cost Management (ActualCost, 1 to 18 Dec 2026, by service) read at 2026-12-18 16:21 UTC:
2 rows, both 0.0 ([`azure-cost.json`](evidence-azure-v06/azure-cost.json)); cost data can lag a day. Nothing was
created, changed or deleted. The local llama container was removed by the script.

---

**Everything below is the first run (17 Dec 2026, v0.5 code).** Its method is the one used above.

## What ran

```
caller audio -> cloud STT (Azure Speech or Fish Audio)         hears raw audio: phi_allowed
             -> PHIZero IChatClient guard (finder below)
             -> local model: Qwen3-4B-Instruct-2507 Q4_K_M, llama.cpp, CPU, 127.0.0.1 only
             -> PHIZero TTS router: clean sentence -> cloud TTS; sentence with PHI -> local TTS
logs: PHIZeroLoggerProvider -> file      traces: PHIScrubProcessor -> JSON lines
```

| Part | Service | Region | Tier | PHIZero engine (policy) |
|---|---|---|---|---|
| STT | Azure AI Speech (Speech SDK 1.53.1, `en-US`) | East US | **F0 (free)** | `azure-stt`, `phi_allowed: true`, audio logging off (checked live by `AzureSpeech.Require`) |
| TTS | Azure AI Speech, voice `en-US-JennyNeural` | East US | **F0 (free)** | `azure-tts`, not allowed PHI |
| STT | Fish Audio `/v1/asr`, model `transcribe-2-pro` | Fish Audio cloud | prepaid API credit | `fish-stt`, `phi_allowed: true` |
| TTS | Fish Audio `/v1/tts`, model `s2.1-pro` | Fish Audio cloud | prepaid API credit | `fish-tts`, not allowed PHI |
| Finder | Azure Health Data Services de-identification, Tag operation (`Azure.Health.Deidentification` 1.0.0, `AzureCliCredential`) | East US | pay as you go, first 50 MB a month free | `AzureDeidFinder` |
| Model | llama.cpp server (`ghcr.io/ggml-org/llama.cpp:server`), local | this PC | $0 | `cloud-llm`, guarded as a hosted LLM: tokens only |

The policy is [`tools/azure-live/policy.yaml`](../../tools/azure-live/policy.yaml). `baa_or_dpa: true` is set there for
this fake-data test only. Without it the guard refused to send audio to Azure Speech
(`engine 'azure-stt': baa_or_dpa=None ... Set baa_or_dpa: true only after signing`), which is the intended
fail-closed behaviour.

No Azure resource was created, changed or deleted. No Azure OpenAI, VM or GPU was used.

## Fake-patient inputs

3 fake patients from the shared spec (`spec/` in opencareLabs/phizero), 4 calls each (booking, refill, new patient
intake, lab-results guardrail), 39 caller turns. The caller lines are in [`evidence/turns.json`](evidence/turns.json).
Patient 0's booking call, as spoken:

| Turn | Caller says |
|---|---|
| 1 | Hi, I would like to book an appointment. |
| 2 | My name is Marisol Quentaro. |
| 3 | It's March seventh, nineteen sixty. |
| 4 | zero one eight, one five nine, zero eight. |
| 5 | five five five, three zero one, six six one three. |

Caller audio was made two ways: with Piper on this PC (`make_audio.py`, `--network none`) for the Azure runs, and
with Fish Audio TTS (`--make-audio fish`) for the Fish Audio runs.

The leak scan looks for 6 values per patient, 18 in all: first name, last name, record number, phone, street and
member ID. Dates of birth are masked by PHIZero but are not in the scan list (the shared spec leaves them out).

## Results

Each guarded run: 3 patients, 12 calls, 39 turns. "PHIZero off" runs 1 patient (4 calls, 13 turns), as the demo does.
"Values that reached ..." counts the fake values found by `LeakScan` in what left the process.

| Run | Speech | Finder | Watch list | Values that reached the AI | Cloud TTS | Logs | Traces | Calls with every turn right |
|---|---|---|---|---|---|---|---|---|
| `azure-deid-only` | Azure | rules + **Azure de-id**, no local NER | off | **0 of 18** | 0 | 0 | 0 | 12 of 12 |
| `azure-deid` | Azure | local (rules + NER) + **Azure de-id** | on | **0 of 18** | 0 | 0 | 0 | 12 of 12 |
| `azure-local-1p` | Azure | local (rules + NER) | on | **0 of 6** (1 patient) | 0 | 0 | 0 | 4 of 4 |
| `fish-local` | **Fish Audio** | local (rules + NER) | on | **0 of 18** | 0 | 0 | 0 | 12 of 12 |
| `azure-off` (control) | Azure | none: PHIZero off | off | **6 of 6** | 1 | 6 | 6 | 4 of 4 |
| `fish-off` (control) | Fish Audio | none: PHIZero off | off | **6 of 6** | 1 | 6 | 6 | 4 of 4 |

Per engine, guarded vs off:

| | Azure Speech, guarded | Azure Speech, PHIZero off | Fish Audio, guarded | Fish Audio, PHIZero off |
|---|---|---|---|---|
| Values that reached the AI | **0 of 18** (2 runs) | 6 of 6 | **0 of 18** | **6 of 6** |
| Values in text sent to the cloud TTS | 0 | 1 | 0 | 1 |
| Values in logs / traces | 0 / 0 | 6 / 6 | 0 / 0 | 6 / 6 |
| Sentences sent to the local TTS instead | 9 and 12 | 0 | 10 | 0 |
| Where connections went | Azure Speech (STT, TTS), Azure de-id, 127.0.0.1:8080 (model) | Azure Speech, 127.0.0.1:8080 | Fish Audio (STT, TTS), 127.0.0.1:8080 | Fish Audio, 127.0.0.1:8080 |

Connections: every model request went through one recorded `HttpClient` to `127.0.0.1:8080`. The cloud
connections are the engines on the policy list and are expected. This test did not run on a closed network, so it
does not repeat the demo's "0 outside connections" check (that is in [DOTNET-V0.1-REPORT.md](../../DOTNET-V0.1-REPORT.md)).

### Each of the 18 values

"caught" = not found in the model requests, the cloud TTS text, the logs or the traces of that run.
Source: `evidence/<run>/values.json` (made by `--rescan`).

| Patient | Value type | Fake value | `azure-deid-only` | `azure-deid` | `fish-local` |
|---|---|---|---|---|---|
| 0 | NAME | Marisol | caught | caught | caught |
| 0 | NAME | Quentaro | caught | caught | caught |
| 0 | MRN | 01815908 | caught | caught | caught |
| 0 | PHONE | 5553016613 | caught | caught | caught |
| 0 | ADDRESS | Larkspur | caught | caught | caught |
| 0 | MEMBER_ID | ZX860913909 | caught | caught | caught |
| 1 | NAME | Tobias | caught | caught | caught |
| 1 | NAME | Lindqvar | caught | caught | caught |
| 1 | MRN | 30824628 | caught | caught | caught |
| 1 | PHONE | 5551948219 | caught | caught | caught |
| 1 | ADDRESS | Quillon | caught | caught | caught |
| 1 | MEMBER_ID | ZX351819093 | caught | caught | caught |
| 2 | NAME | Ilsabet | caught | caught | caught |
| 2 | NAME | Duvernoy | caught | caught | caught |
| 2 | MRN | 65797543 | caught | caught | caught |
| 2 | PHONE | 5552319487 | caught | caught | caught |
| 2 | ADDRESS | Fennimore | caught | caught | caught |
| 2 | MEMBER_ID | ZX749118625 | caught | caught | caught |

In the `azure-off` control, all 6 of patient 0's values reached the model, the log and the traces; the first name
also reached the cloud TTS.

### Shared spec cases with the Azure finder

`dotnet test --filter SpecCaseTests` with `PHIZERO_AZURE_DEID_ENDPOINT` set (the live switch in `TestPaths.cs`).

| Finder | Passed | Failed | De-id calls | Text sent |
|---|---|---|---|---|
| Local (rules + NER), no Azure | 44 of 44 | 0 | 0 | 0 |
| Local + Azure de-id (`add`) | 43 of 44 | 1 | 108 | 3,845 bytes |
| Rules + Azure de-id, no NER (`replace`) | 43 of 44 | 1 | 108 | 3,848 bytes |

The one failure in both Azure modes is `appointment-list-adds-no-masks`: Azure tags "Riverside Family Clinic" as a
hospital, so "Thanks for calling Riverside Family Clinic." became "Thanks for calling [LOCATION_1]." This is
over-masking, not a leak. The demo policy lists the clinic name in `allow_words`; that test's detector has no
allow list.

### Other findings

* The model saw the same labels with every finder (for 3 patients: `NAME` 123 to 131, `DOB` 51, `PHONE` 42,
  `MRN` 6, `ADDRESS` 6, `MEMBER_ID` 3). In the logs, which are scrubbed without the agent's question as context,
  spoken record numbers show as `[ID_NUMBER]` in all runs.
* Over-masking in a log line, both runs with Azure de-id: the call id `booking-p0` was logged once as
  `booking-[PHONE]`. Not seen with the local finder.
* Azure de-id is called for every mask, log line and trace scrub: about 760 calls for one 39-turn run.
* The local model is slow on this shared CPU: median model reply 32 to 39 s in the Azure runs.

## Amounts sent

| What | Azure Speech STT | Azure Speech TTS | Azure de-identification | Fish Audio STT | Fish Audio TTS |
|---|---|---|---|---|---|
| Calls | 104 | 136 | 1,735 (1,519 in runs, 216 in spec cases) | 52 | 105 (39 for caller audio, 66 in runs) |
| Amount | 244.0 s audio (4.1 min) | 4,168 characters | 251,366 bytes (0.25 MB) | 150.7 s audio (2.5 min) | 3,473 characters (1,342 caller audio, 2,131 in runs) |
| Free allowance | F0: 5 audio hours a month | F0: 0.5 M characters a month | 50 MB a month | none (prepaid) | none (prepaid) |

## Cost

* Azure: the Speech resource read `sku: F0` before every run (the script stops otherwise). Cost Management query for
  1 to 17 Dec 2026, all resource groups, read at 2026-12-17 06:29 UTC: **0 cost rows, so $0 recorded**. Azure cost data can lag by up to a
  day; see [`evidence/azure-cost.json`](evidence/azure-cost.json).
* For the 18 Dec v0.6 re-run, see its section at the top: 0.0 cost rows.

## Reproduce

```powershell
# in a clone of opencareLabs/phizero-dotnet, next to a clone of opencareLabs/phizero
az login
$work = "$HOME\Downloads\phizero-azure-test"
$kokoro = "<folder with the Kokoro files, docs/local-tts.md>"
# caller audio with Kokoro, no network; the image is phizero-gcp:0.6 from opencareLabs/phizero tools/gcp-live/Dockerfile
docker run --rm --network none -e PYTHONPATH=/demoapp -v "${work}:/work" -v "${PWD}\tools\azure-live:/tool:ro" `
  -v "..\phizero\demo\app:/demoapp:ro" -v "${kokoro}:/kokoro:ro" phizero-gcp:0.6 python /tool/make_audio.py
powershell -ExecutionPolicy Bypass -File tools\azure-live\run.ps1 -Work $work -Kokoro $kokoro `
  -Runs azure-deid-only,azure-deid,azure-local,azure-off,azure-plain -Patients 3
tools\azure-live\bin\Release\net10.0\PHIZero.AzureLive.exe --rescan "$work\runs\azure-deid"

$env:PHIZERO_AZURE_DEID_ENDPOINT = "<your de-id service URL>"; $env:PHIZERO_AZURE_DEID_MODE = "replace"
dotnet test tests/PHIZero.Tests -c Release --filter "FullyQualifiedName~SpecCaseTests"
```

`run.ps1` reads the Speech key with `az cognitiveservices account keys list` and the Fish Audio key from
`FISH_API_KEY` (or the fishvoice DPAPI file) into its own process only. Defaults: resource group `rg-phizero`,
Speech resource `phizero-speech-service`, de-id service `phizerodeid` (`-ResourceGroup`, `-Speech`, `-Deid`).

## Evidence

[`evidence/`](evidence/): per run `summary.json` (counts) and `values.json` (each value, each sink); the guarded runs'
`agent.log`, `traces.jsonl` and `cloud-tts-sent.txt` (all as written, after PHIZero's scrub); the caller lines and
the spec-case logs. The PHIZero-off runs keep only counts, so the fake values are not repeated. No audio files.

## Not tested

* A 3-patient guarded run with the local finder and Azure Speech (`azure-local`): only the 1-patient run fitted in
  the time. The demo's 0 of 18 with the local finder is in [DOTNET-V0.1-REPORT.md](../../DOTNET-V0.1-REPORT.md).
* A closed network with only the cloud engines allowed out; process-wide connection logging (the Speech SDK opens
  its own WebSocket).
* Semantic Kernel filters with the cloud engines (only the `IChatClient` guard ran).
* The Python package against these services.
* Azure OpenAI or any hosted LLM: the model was local.
* Real phone audio, accents or noise: the caller audio is synthetic.
* Audio from the local TTS: PHI sentences were routed to a stand-in that records text only.
