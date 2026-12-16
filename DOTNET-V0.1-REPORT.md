# PHIZero .NET v0.1 report

> Written in opencareLabs/phizero before the .NET code moved here. Paths under `dotnet/` are now at
> the root of this repository. Links to Python files and PRs refer to
> [opencareLabs/phizero](https://github.com/opencareLabs/phizero).

Date: 15 Dec 2026, 01:14 to about 05:10 IST. Fake data only, $0, no GPU, no cloud.
Python + .NET only. Nothing published to PyPI or NuGet.

## Pull requests and heads

| What | Link | Head |
|---|---|---|
| Python v0.3.0 onto `main` (Sham merges) | [#1](https://github.com/opencareLabs/phizero/pull/1) `v0.1-build` -> `main` | `a7d5357` (tag `v0.3.0`) |
| Shared spec + .NET v0.1 | [#2](https://github.com/opencareLabs/phizero/pull/2) `dotnet-v0.1` -> `v0.1-build` | this report's commit (see the done report) |

`main` did not exist. It was made through the GitHub API at the first commit (`b5ad793`, project
skeleton), so #1 carries the whole history. No push to `main`, no force push, no rebase.
#2 targets `v0.1-build` because #1 is not merged; after #1 merges, retarget #2 to `main`.

## Before and after

| Problem | Before (v0.3.0, Python only) | After (this branch) |
|---|---|---|
| .NET teams | No package. | `PHIZero` (.NET 10): guard, IChatClient guard, Semantic Kernel filters, ILogger and OpenTelemetry scrub, transit and vendor checks, proof report. `PHIZero.Azure`, `PHIZero.Cli` (`phizero check`, `phizero report`). |
| Rules in two languages drift | Rules were Python code. | One file, `spec/rules.yaml`, read by both. 41 shared cases in `spec/cases/` run in pytest and xUnit. |
| Same proof | Python report JSON only. | Same report shape for both (`spec/report-shape.yaml`), checked in both test suites. |
| Name finder in .NET | n/a | Local BERT NER in ONNX Runtime (MIT model), plus the shared rules. |
| Garbled medicine taken as a name | Not seen (Python's Whisper wrote "lisinopril"). | Whisper.net wrote "Listenapril", "Listen-Up role", "Listener Pro" and they were masked as names. Fixed in both packages: a word after "a refill of my" is a medicine; drug-like words are never names. |
| "I'm" taken as a name | Same rule in Python. | Contractions are never "unsure-word" names, in both packages. |
| Own PHI service on the network | Report said "no BAA/DPA" (fail). | `settings: {self_hosted: true}` marks a service you run yourself. |
| CI | ruff + pytest. | Plus a `dotnet` job: build, xUnit, pack. |

## Demo: 5 guarded runs + 1 unguarded run

The same voice demo as Python v0.3, with the agent in .NET. All containers on a Docker
`--internal` network (`172.31.0.0/24`, no gateway):

* agent: .NET 10, Whisper.net 1.9.1 with `ggml-base.en` (STT), PHIZero `IChatClient` guard, PHIZero TTS routing, ILogger scrub, OpenTelemetry processor, encrypted transcripts, the appointment list (`guard.Watch`) and unsure STT words;
* model: Qwen3-4B-Instruct-2507 Q4_K_M in llama.cpp (CPU, 6 threads), behind the "cloud LLM" logging proxy;
* TTS: the "cloud TTS" stub (logs all text it gets) and a self-hosted Piper server (allowed PHI);
* caller: the Python fake caller (Piper voice, scores replies with faster-whisper), 3 fake patients, 12 calls, 39 turns.

Raw numbers: [docs/dotnet-v01-demo-runs.json](docs/dotnet-v01-demo-runs.json). Reports:
[docs/dotnet-demo-report.md](docs/dotnet-demo-report.md) (run 5),
[docs/dotnet-demo-report-unguarded.md](docs/dotnet-demo-report-unguarded.md). Code at commit `48791b6`.

| Check | Run 1 | Run 2 | Run 3 | Run 4 | Run 5 | PHIZero off |
|---|---|---|---|---|---|---|
| PHI to the model (of 18; off run: of 6) | 0 | 0 | 0 | 0 | 0 | 5 (1 sound-alike) |
| PHI in model replies | 0 | 0 | 0 | 0 | 0 | 1 |
| PHI to cloud TTS | 0 | 0 | 0 | 0 | 0 | 1 |
| PHI in agent log / traces | 0 / 0 | 0 / 0 | 0 / 0 | 0 / 0 | 0 / 0 | 5 / 5 |
| PHI in stdout / export | 0 / 0 | 0 / 0 | 0 / 0 | 0 / 0 | 0 / 0 | 0 / 0 |
| .NET proof report: leak scan, verdict | 0 of 18, PASS | 0 of 18, PASS | 0 of 18, PASS | 0 of 18, PASS | 0 of 18, PASS | 5 of 6, FAIL |
| Outside connections that got out | 0 of 5 | 0 of 5 | 0 of 5 | 0 of 5 | 0 of 5 | 0 of 5 |
| Normal words masked, caller's words (of heard) | 0 of 100 | 0 of 100 | 0 of 96 | 0 of 100 | 0 of 96 | n/a |
| Normal words masked, PHI-free turns (of heard) | 0 of 92 | 0 of 93 | 0 of 91 | 0 of 92 | 0 of 89 | n/a |
| Pass rate booking, refill, intake, lab | 1, 1, 1, 1 | 0.67, 1, 1, 1 | 1, 1, 1, 1 | 1, 1, 1, 1 | 1, 1, 1, 1 | 1, 1, 1, 1 |
| TTS sentences cloud / local | 52 / 15 | 52 / 15 | 52 / 15 | 53 / 15 | 51 / 15 | 19 / 0 |
| LLM calls dropped / masked by the last check | 0 / 0 | 0 / 0 | 0 / 0 | 0 / 2 | 0 / 0 | n/a |
| Model reply median / max (s) | 3.1 / 15.8 | 3.1 / 17.6 | 3.2 / 15.7 | 3.3 / 16.7 | 3.2 / 15.5 | 2.9 / 15.6 |
| Wall time (s) | 342 | 348 | 341 | 362 | 344 | 97 |
| Memory peak: model / .NET agent (MiB) | 5,362 / 1,117 | 5,351 / 1,034 | 5,357 / 1,107 | 5,419 / 1,160 | 5,358 / 1,000 | 5,358 / 853 |

How each row is counted:

* PHI values: the 6 fake values per patient (first name, last name, MRN, phone, street, member ID), found exact or by sound-alike, by the Python `summarize.py` (the same scan as v0.3) and again by the .NET `phizero report` over 11 files (both agree).
* Outside connections: 4 egress probes from the caller plus the agent's own canary call to `api.openai.com`; on a normal network the same probes connect (control run). The agent's route table has one subnet route and no gateway.
* Normal words: `demo-dotnet/app/overmask_demo.py`. Row 1: the caller's scripted words that are not PHI and that Whisper heard, missing from what the model got. Row 2: on the 12 turns per run whose script has no PHI, every word Whisper wrote, garbled or not.
* Run 2's failed booking call: the caller's Whisper heard the agent say "your books for Tuesday", not "booked". No PHI leaked.
* The off run uses 1 patient (6 values), as in Python. Its PHI went to the cloud TTS once because the model said the name back.

Earlier runs on older code were thrown away after each fix (they found the medicine, "I'm" and
"Listener Pro" over-masks above); the 6 runs in the table all ran on `48791b6`.

### Transit check (from inside the network, .NET CLI, real handshakes)

| Hop | Lock |
|---|---|
| local-whisper | in-process |
| cloud-llm `https://llm:8443/v1/chat` | TLS TLSv1.3 |
| cloud-tts `https://cloudtts:8443/tts` | TLS TLSv1.3 |
| local-piper `https://localtts:8443/tts` | TLS TLSv1.3 |

## Over-mask count (port of `tools/overmask_count.py`)

[docs/overmask-dotnet.json](docs/overmask-dotnet.json), from the xUnit test `OvermaskTests`:

| Count | Python v0.3 | .NET v0.1 |
|---|---|---|
| Log lines whose call id got masked | 0 of 24 | 0 of 24 |
| Non-PHI words lost in tool results, name known | 0 of 310 | 0 of 310 |
| Same, name never heard before | 0 of 310 | 0 of 310 |
| Name words left, name known | 0 of 110 | 0 of 110 |
| Name words left, name never heard | 31 of 110 | **2 of 110** |

## The .NET parts

| Part | Where | Tested by |
|---|---|---|
| (a) `IChatClient` guard (`UsePHIZero`), masks before the model, restores after, tool args by allow-list, tool results masked, streaming holds whole tokens | `dotnet/src/PHIZero/AI/PHIZeroChatClient.cs` | `AdapterTests` (4 tests) |
| (a) Semantic Kernel prompt-render and function-invocation filters | `AI/PHIZeroKernelFilter.cs` | `SemanticKernelFiltersMaskPromptsAndTools` |
| (b) finder: shared rules + BERT NER in ONNX Runtime | `Detection/` | all spec cases |
| (b) Azure Health Data Services de-identification finder, off by default | `dotnet/src/PHIZero.Azure/AzureDeidFinder.cs` | `AzureDeidFinderIsAnExtraFinder` (fake service) |
| (c) STT/TTS engine allow-list, Azure Speech SDK audio-logging check, PHI-aware Azure TTS routing | `Vendors.cs` (`SpeechEngines`), `PHIZero.Azure/AzureSpeech.cs` | `VendorTrapsAreFound`, `AzureSpeechRoutingAndAudioLoggingCheck` |
| (d) transit: TLS 1.2+ with a real handshake, mTLS client cert, `srtp://` passes and `rtp://` fails | `Transit.cs` | `TransitRefusesPlainHops`, `TransitProbeReadsTheRealTlsVersion`, demo |
| (e) logs: ILogger provider wrapper, `Microsoft.Extensions.Compliance` redactor for `[PHI]` data; traces: OpenTelemetry processor | `Logging/`, `Telemetry/` | 3 tests + demo |
| (f) sound-alike names, appointment list, per-call watch, unsure STT words | `Fuzzy.cs`, `Guard.cs` | spec cases, `FuzzyTests` (2,106 phonetic keys and 5,675 scores equal to Python) |
| (g) proof report, same JSON shape as Python | `Report.cs`, `spec/report-shape.yaml` | `ReportTests` + Python `test_report_shape.py` |
| (h) CLI `phizero check` / `report` / `keygen` (dotnet tool `PHIZero.Cli`) | `dotnet/src/PHIZero.Cli` | used in every demo run |

NER model: [Xenova/bert-base-NER](https://huggingface.co/Xenova/bert-base-NER) `onnx/model_quantized.onnx`
(int8, 104 MiB), the ONNX export of dslim/bert-base-NER. **Licence MIT** (both repos), so it may be
redistributed with its notice. It is not committed; setup and CI download it (CI pins revision
`8e892123` and checks SHA-256).

## Tests

| Suite | Count | Where it ran |
|---|---|---|
| pytest | **120 passed** (77 before) | local with `en_core_web_lg` and `en_core_web_md`; CI with `en_core_web_md` |
| xUnit | **71 passed** | local (Windows) and CI (ubuntu) |
| Shared cases in `spec/cases/` | 41 (32 core + 9 golden call scripts) | both suites |

CI on `d02df2a` (push run [49420266875](https://github.com/opencareLabs/phizero/actions/runs/49420266875)
and PR run [49420336059](https://github.com/opencareLabs/phizero/actions/runs/49420336059)): both
success; logs show "All checks passed!", "120 passed", ".NET Passed: 71".

Secrets: gitleaks v8.30.0 in Docker (`--network none`) over a mirror of all history before the
push: 26 commits, "no leaks found".

## What was NOT tested

* Azure: no real Azure Health Data Services or Azure Speech call ($0 rule). The de-identification finder was tested with a fake service; the Speech SDK object was created offline only.
* Semantic Kernel with a real model; MEAI `FunctionInvokingChatClient` end to end (tool calls were tested on the PHIZero client alone).
* NuGet packing was run in CI, not published. The dotnet tool was run with `dotnet PHIZero.Cli.dll`, not installed with `dotnet tool install`.
* The Python demo was not re-run on the new Python rule changes (medicine slot, contractions, drug-like words, `self_hosted`); pytest covers them.
* LiveKit with the .NET agent; accents other than the one Piper voice; more than 3 patients.
* The local TTS here is a Piper server on the closed network, not inside the agent process.

## Limits

* Presidio's UK NHS, US passport and medical-licence recognizers are not ported to .NET.
* .NET has no part-of-speech tags, so name-edge trimming uses word lists instead.
* OpenTelemetry span event names cannot be changed in .NET and are not scrubbed (their tags are). Event tags are changed through an internal method found by reflection; a runtime update could break it, and the unit test will show it.
* The Semantic Kernel filter tells prompt functions from tools by SK's internal type name.
* The medicine rule reads only a few phrases ("a refill of my X", "dose of", "prescription for my"); other garbled drug names can still be masked as names (safe, but the model loses the word).
* The leak scan counts only the known fake values.
* Shortcut: Docker Desktop hung when mounting the git mirror for gitleaks; the scan used `docker cp` into the container instead.
