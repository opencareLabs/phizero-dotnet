# Changelog

All notable changes to PHIZero for .NET are listed here.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).
Version numbers follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html); before 1.0, a minor version may break things.
Nothing has been published to NuGet yet.

## [Unreleased]

### Added (v0.8.1)
- Spoken emails and SSNs from the shared spec (opencareLabs/phizero v0.8.1): on VoiceSafeKit's SpokenPII held-out
  set .NET now hides 108 of 108 (v0.8: 104), the same as Python.
- `DetectionSettings.KeepDatesPlaces` (`detection.keep_dates_places`, off by default) for clinics using HIPAA expert
  determination; `tools/spokenpii-bench --keep-dates-places`.
- `V081Tests`: the setting, and the shared 200-reply read-back set (`spec/readback-set.yaml`) gate on and off.
- `PHIZeroSpecRef` moved to phizero `main` 3fb0721 (the v0.8.1 spec, opencareLabs/phizero#29); the `next-spec` job
  is removed.

### Fixed (v0.8.1)
- Leak scan: a software version after a version key and digits at the edge of a long trace or span id are no
  longer counted as pieces of a value (false hits, the same fix as Python).
- `tools/azure-live --compare-text`: a `for_tts` step whose `expect` names the exact voice text (an unknown token
  said as "that detail") is scored against that text, not as "changed a clean sentence".

### Proof (v0.8.1)
- Azure comparison rerun on v0.8.1 (Speech F0, de-id): Azure alone 9 of 18 at the model, PHIZero 0 of 18; spec
  cases with a value through, Azure alone 33 of 95, PHIZero 0 of 97. Phone test, split number, shared vault,
  tricks, SpokenPII and the read-back set rerun too. The real Twilio call is carried from v0.7.

### Added (v0.8)
- Cards and secrets from the shared spec (opencareLabs/phizero v0.8): `CARD`, `EXPIRY` (only in the card window) and
  `SECRET` (PINs, also in money form after "PIN", passwords and codes up to the end of the sentence, API keys). A
  `SECRET` is never put back by `Unmask`/`Rehydrate` and never spoken; only a tool whose `allow_phi` lists it gets it.
- Keypad entries: the phone keypad now sends `<dtmf_inputs>1 2 3 4</dtmf_inputs>`, which the shared `keypad` rule
  masks in every turn. `PHIGuard.ScrubField`: log and trace fields named `Digits`, `dtmf*`, `password`, `pin`,
  `otp`, `api_key` become `[SECRET]` in `PHIZeroLoggerProvider` and `PHIScrubProcessor`.
- `ForTts` says "that detail" for token-shaped text the call did not issue (`tts/unknown_token`, labels only).
- Read-back gate (`read_back`, off by default), `PHISession.SetVerified()`, tool `id_args`, `Evals.ReadBack` over the
  shared `spec/readback-evals.yaml`.
- Memory hop: `PHIGuard.ForMemory()` / `PHISession.ForMemory()` and `memory.allow_labels`.
- The `PHIZero.Sentry` package: `UsePHIZero(guard)` for Sentry 7.x (events, transactions, breadcrumbs, logs).
- OTLP example through `PHIScrubProcessor` for Langfuse and LangSmith (`examples/dotnet-otlp-tracing/`; neither tool
  has an official .NET SDK).
- `phizero map`: vendor, hop, BAA/DPA flag and PHI count per engine from a run; flags vendors that got PHI with no
  BAA/DPA; "not watched" for engines PHIZero cannot see. Same JSON as Python (`spec/map-shape.yaml`).
- SpokenPII-ASR benchmark harness (`tools/spokenpii-bench`, VoiceSafeKit held-out set, MIT, pinned at f89d28f).
- Ledger: `masked` events carry the `engine` (the chat client and kernel filter pass theirs); policy kinds
  `observability` and `memory`.

### Changed (v0.8)
- Version 0.8.0 (the packages said 0.1.0 while the README said v0.7).
- `PHIZeroSpecRef` moved to phizero `main` 8d7b22a (the v0.8 spec, opencareLabs/phizero#28); the `next-spec` job is
  removed until the next spec change.
- An address may not run over "am", "pm", "with", "at" (shared rule): "at 3 pm with Dr. Lee" is no longer an address.

### Added (v0.7)
- Numbers said in pieces (port of opencareLabs/phizero#27): after the agent asks for a number, an ID, a date of birth
  or a phone, every run of 2+ digits (written or spoken) in the caller's answer and the turn after it is masked, and
  the window stays open while digit pieces keep coming. `PHIGuard.Scrub` applies the same window; `Vault.FindKnown`
  finds a short piece it learned. `LeakScan` counts a piece of a value as `fragment`.
- `tools/phone-test`: the phone-style test with Whisper, Ollama and Kokoro (parity with the Python Pipecat test), and
  a server for a real Twilio call (`live`), with both sides recorded on the PC from the media stream.
- Coverage-guided fuzzing with SharpFuzz and libFuzzer (`fuzz/`, `Fuzz` workflow).
- `not_if_before` / `not_if_after` from the shared rules; the shared spec is pinned to a commit on phizero `main`.

### Fixed (v0.7)
- `PhoneCall` logged nothing of the turn and the test harness logged the raw speech-to-text text; logs and traces now
  get the masked turn only (`stt.text` on `phone.turn`).
- A hang-up where Twilio drops the socket with no close message threw; the call now ends cleanly.
- A lower-case employer of everyday words was missed, and the age of a thing was masked (shared rules).

### Added (v0.6)
- `PHIZero.Telephony`: phone calls over Twilio Media Streams (`TwilioMediaStream`) and Azure Communication Services
  media streaming (`AcsMediaStream`, with or without ACS transcription). `PhoneCall` keeps the caller's number in
  the vault and out of logs and traces, masks each turn before the model, and speaks PHI sentences with the local
  voice. Tested with local stand-ins only. Docs: `docs/telephony.md`.
- Ages over 89, employers and vehicle plates (shared spec from opencareLabs/phizero v0.6: labels `AGE`, `EMPLOYER`,
  `PLATE`, `spec/cases/details.yaml`). `RulesFinder` reads a pattern's `group` and the `not_everyday` and
  `plate_like` checks. `RecognizerRule.Patterns` items gain a `Group` field.
- `PHIScrubProcessor(guard, eventNames, UnknownEventNames.Drop)` leaves span events with names off the allow-list
  out of the span; `Rename` (to `phizero.event`) stays the default.
- Fuzzing: FsCheck property tests (`FuzzPropertyTests`) and a `Fuzz` workflow that reruns them with new inputs.

### Docs (v0.6)
- README brought up to v0.6. The comparison with the Azure de-identification service alone was re-run on v0.6 `main`
  (call runs and every shared spec case; evidence in `docs/proof/evidence-compare-v06/`), and the README table and
  `vs-azure-deid.png` now come from it. The old "other kinds of detail" row (Azure 9 of 10, PHIZero 7 of 10) was the
  v0.5 result; a new image `docs/assets/kinds.png` shows v0.6, Azure alone and v0.5 side by side. New README parts:
  phone adapter results (local stand-ins), the v0.6 test counts (198 xUnit, 69 shared cases, FsCheck), Kokoro first
  audio and the v0.6 limits. `tools/proof_card.py --table` prints the comparison table from the evidence files.

### Changed (v0.6)
- `KokoroVoice.Load` warms the model up (`warm: true`), and `Stream` starts with a short first piece and renders the
  next ones on a background task, with ONNX Runtime threads that do not spin. First audio on the PC CPU: median
  1.04 s (v0.5 way in the same run: 3.2 s). `Synthesize` keeps whole sentences.
- `PHIZeroSpecRef` moves to the opencareLabs/phizero v0.6 commit.

### Added
- `PHIZero.Kokoro`: `local-kokoro`, the default local voice for sentences with PHI. `KokoroVoice` runs Kokoro-82M
  (Apache-2.0) as ONNX on CPU with MisakiSharp (Apache-2.0) for text to phonemes. No espeak-ng or other GPL code.
  `Policy.DefaultLocalTts`; an unset `local_tts` uses `local-kokoro` when the policy lists it. The example policy
  and README use it. `local-piper` still works when named. Setup, checksums and PC CPU speed:
  [docs/local-tts.md](docs/local-tts.md).

### Docs
- README proof images redrawn as white cards, stop by stop (`tools/proof_cards.py`: HTML/CSS with Inter and Lucide
  icons, rendered to PNG at 2x). Detail moved to Markdown tables under each image. No text under 13 px on a phone.
- PHIZero measured against the Azure de-identification service alone on the same fake calls and spec cases:
  `docs/proof/phizero-vs-azure-deid.md`, a new README image and table. `tools/azure-live` gains the `azure-plain`
  run (Azure de-id Redact, no PHIZero) and `--compare-text` (every spec case through each engine, same scoring).

### Project
- GOVERNANCE.md (maintainers, decisions, merges, design issues first). Commits need a DCO sign-off,
  checked by the `DCO` workflow on every pull request. CONTRIBUTING.md has the contribution rules.

### Added (v0.5)
- Spelled-out values: a known value said letter by letter ("Q-U-E-N", "M. A. R."), in the NATO alphabet,
  reversed, or split over sentences ("555. Then 301.") is masked and routed like the value (`Spelled`,
  `Vault.FindKnown`). The leak scan reads the same forms.
- `PHISession.TtsStream(engine)` and `TtsStream.SentenceCut`: streamed LLM text is held while a sentence may
  be one piece of a spelled or split value; `PHIZeroChatClient` streaming uses the same cut.
- `IVaultStore` with `InMemoryVaultStore` (default) and the new **PHIZero.Redis** package
  (`RedisVaultStore`): one vault for every copy of an app, values sealed with AES-256-GCM under your key,
  value forms and session ids stored only as keyed hashes, per-session time to live, purge on `EndSession`.
- Microsoft Entra ID sign-in in PHIZero.Azure: `AzureAuth.Speech(endpoint, TokenCredential)`,
  `AzureAuth.Deid(...)`, `new AzureDeidFinder(endpoint, credential)`; keys stay an option
  (`AzureAuth.SpeechWithKey`). See [docs/AZURE-ENTRA-ID.md](docs/AZURE-ENTRA-ID.md).
- Shared rules: Presidio's UK NHS (with the check digit), US passport and DEA medical licence (with the check)
  recognizers, via `validate` in `spec/rules.yaml`.
- `BertNerFinder` reads uncased models (`tokenizer_config.json` `do_lower_case`) and clinical de-identification
  labels (PATIENT, HCW, HOSPITAL, ID, PHONE, DATE, VENDOR), so a model such as
  StanfordAIMI/stanford-deidentifier-base can be tried with `PHIZERO_NER_MODEL`. The default stays
  Xenova/bert-base-NER: on the shared spec and the log and trace tests, the Stanford model missed names in
  log and trace text and masked the clinic name and call ids (see the pull request).

### Changed (v0.5)
- `PHIScrubProcessor`: a span event name that is not on the allow-list (`exception`, `phizero.event`, plus the
  names you pass) becomes `phizero.event`. Before, event names were not scrubbed at all.
- `PHIZeroSpecRef` moves to the v0.5 spec in opencareLabs/phizero.

### Changed
- README: proof images (light and dark) drawn by `tools/proof_card.py` from the evidence files: the live Azure
  test, the trick cases before and after v0.5 (`docs/proof/evidence-v05/tricks.json`) and the shared vault; a
  table of ways to try it.
- Moved from `dotnet/` in [opencareLabs/phizero](https://github.com/opencareLabs/phizero) to this repository,
  with its git history (15 commits). The solution is at the root: `PHIZero.slnx`.
- The shared spec is no longer next to the code. The build fetches `spec/` and the common-word list from
  opencareLabs/phizero at the commit in `PHIZeroSpecRef` (`Directory.Build.props`); see
  [docs/SHARED-SPEC.md](docs/SHARED-SPEC.md). CI checks the fetched commit and runs every shared case.
- The NER model folder is `models/bert-base-NER` (was `dotnet/models/bert-base-NER`).
- `demo-dotnet/run.ps1` and `examples/dotnet-azure-chat/smoke.ps1` take `-PythonRepo` (default `..\phizero`)
  for the Python demo image and models.
- CI, CodeQL (C#), OpenSSF Scorecard, dependency review, SBOM and licence gate, and the tag-only release
  workflow now run here for .NET only.

### Added
- `tools/azure-live`: a live test against real cloud services with fake patients. Azure Speech or Fish Audio for
  STT and TTS (through the policy allow-list and the TTS router), the Azure de-identification service as an
  extra finder or in place of the local NER, a local model, and a leak scan of the model requests, cloud TTS
  text, logs and traces. See [tools/azure-live/README.md](tools/azure-live/README.md).
- The shared spec cases can run with the Azure de-identification service as a finder: set
  `PHIZERO_AZURE_DEID_ENDPOINT` (and `PHIZERO_AZURE_DEID_MODE=replace` to drop the local NER). Unset, nothing
  is sent.

### Fixed
- Demo WAV reader: a streamed WAV (size field `0xFFFFFFFF`, as Fish Audio sends) no longer throws.
- Demo agent: the `X-Call-Id` header must be a plain id before it names a `/vault` file (else 400), and logged
  values cannot add log lines (CR/LF removed). Closes 5 CodeQL alerts (#2).

## [0.1.0] - unreleased work done in opencareLabs/phizero

### Added
- `PHIZero`, `PHIZero.Azure`, `PHIZero.Cli` (.NET 10): guard, `IChatClient` guard, Semantic Kernel
  filters, `ILogger` scrub and compliance redactor, OpenTelemetry processor, transit and vendor checks, leak scan,
  proof report, transcripts at rest, local BERT NER name finder in ONNX Runtime.
  See [DOTNET-V0.1-REPORT.md](DOTNET-V0.1-REPORT.md).
- Medicine slot rule ("a refill of my X" is a medicine, not a name), drug-like words are never names, and
  contractions are never unsure-word names (same rules as the Python package).
- `settings: {self_hosted: true}` marks a PHI service you run yourself.
- .NET demo: `demo-dotnet\run.ps1`, and `-Chat sk` sends the agent's model calls through Semantic Kernel.
- `tools/nuget-local-smoke.ps1`: packs the libraries, installs them from a local folder feed into a fresh
  console app and runs a smoke test (nothing is published).
- `examples/dotnet-azure-chat`: Microsoft.Extensions.AI chat app with tool calls, shaped for Azure OpenAI
  (placeholders only), run against a local model.

### Fixed
- Semantic Kernel filter: a chat prompt (`<message role="...">`) is masked one message at a time, with the
  assistant's question as context for the user's answer. HTML-encoded values (`O&#39;Callaghan`) are decoded
  before masking.
- A question that asks for several items at once no longer labels the whole answer as the first item.
- `PHIZero.Cli` tool package drops ONNX Runtime's iOS and Android files and `.lib` files: 183 MB to 54 MB.

[Unreleased]: https://github.com/opencareLabs/phizero-dotnet/commits/main
