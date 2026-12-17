# Changelog

All notable changes to PHIZero for .NET are listed here.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).
Version numbers follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html); before 1.0, a minor version may break things.
Nothing has been published to NuGet yet.

## [Unreleased]

### Changed
- README: proof card for the live Azure test (light and dark), drawn from `docs/proof/evidence` by
  `tools/proof_card.py`, and a table of ways to try it.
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
