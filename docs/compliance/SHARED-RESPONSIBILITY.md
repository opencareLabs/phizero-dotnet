# Shared responsibility: PHIZero for .NET vs the deployer

> PHIZero supports these controls. It is not certified and does not make any
> system HIPAA or GDPR compliant by itself. Not legal advice.

The .NET copy of [SHARED-RESPONSIBILITY.md in opencareLabs/phizero](https://github.com/opencareLabs/phizero/blob/main/docs/compliance/SHARED-RESPONSIBILITY.md).
Evidence points at `src/PHIZero/` and the xUnit tests in `tests/PHIZero.Tests/`.

"Deployer" means whoever builds and runs the voice or AI system (a clinic, a
health-tech company or its vendor). "Partly" means PHIZero provides a tool, and
the deployer must still configure, run and check it.

| Area | PHIZero covers | Deployer must | Evidence in this repo |
|---|---|---|---|
| PHI to the AI model | Masks found values with tokens; puts them back after | Pick the model vendor; sign a BAA/DPA (masked text is still PHI) | `Guard.cs`, `AI/`; `GuardTests.NoPhiReachesTheLlmInAnyScript`, `AdapterTests.ChatClientMasksBeforeAndRestoresAfter`, `SemanticKernelChatTests` |
| PHI to STT | Refuses a remote STT engine with no PHI rights or no recorded BAA/DPA | Use a local STT or a vendor under a signed BAA/DPA; set vendor options | `Policy.cs`, `Vendors.cs` (`SpeechEngines`); `GuardTests.PolicyRefusesUnknownKeysAndChecksConsistency`, `GuardTests.VendorTrapsAreFound` |
| PHI to cloud TTS | Routes PHI sentences to a local engine or speaks neutral words | Run the local TTS; set the cloud vendor's logging off | `Guard.cs` (`ForTts`); `GuardTests.TtsBlockModeSpeaksNeutralWords`, `SpecCaseTests` |
| Tools | Per-tool label allow-list; masks tool results | Decide each tool's rights; secure the tool's own back end | `GuardTests.ToolsGetOnlyAllowedLabels`, `AdapterTests.ChatClientRestoresToolArgsByAllowListAndMasksResults` |
| Logs and traces | Scrubs `ILogger` output, `[PHI]` data through the `Microsoft.Extensions.Compliance` redactor, and OpenTelemetry spans | Install the scrubbers on every logger; secure the log store | `Logging/`, `Telemetry/`; `AdapterTests.LoggerProviderScrubsMessagesValuesAndExceptions`, `AdapterTests.ComplianceRedactorMasksOnlyThePhi`, `AdapterTests.OtelProcessorScrubsSpansBeforeExport` |
| Transcripts at rest | Masked, AES-256-GCM, deleted after N days | Make, store, rotate and back up the key; other data stores | `Transcripts.cs`, `Vault.cs`; `GuardTests.VaultIsEncryptedAtRest` (no .NET transcript test yet) |
| Data in transit | Refuses plain hops; checks TLS 1.2+ and certificates; optional mTLS | Network security, certificates, firewall, vendor internals | `Transit.cs`; `GuardTests.TransitRefusesPlainHops`, `GuardTests.TransitProbeReadsTheRealTlsVersion` |
| Vendor settings | Flags known retention and logging traps from the policy file | Confirm each setting in the vendor console; PHIZero does not log in | `Vendors.cs`, `src/PHIZero.Azure/AzureSpeech.cs`; `GuardTests.VendorTrapsAreFound`, `AdapterTests.AzureSpeechRoutingAndAudioLoggingCheck` |
| Evals | Fake patients (`Evals.FakePatients`); the scores-only export gate is in the Python package only | Keep real data out of eval tools | `Evals.cs`; `SpecCaseTests.SpecPatientsLoad` |
| Proof and records | Counts-only ledger and per-run report | Keep, review and act on reports; system-wide audit logs | `Report.cs`, `Ledger.cs`; `ReportTests.ReportHasTheSharedShape` |
| Audio, voice prints, images | **Not covered** | Treat audio as PHI end to end | [Python README, "What it does not do"](https://github.com/opencareLabs/phizero#what-it-does-not-do) |
| Names never heard before | **Partly** (NER plus watch lists; misses are measured) | Load today's names into a watch list; review misses | `DOTNET-V0.1-REPORT.md` (2 of 110 name words left), `OvermaskTests`, `FuzzyTests` |
| Users, log-in, access control, MFA | **Not covered** | Identity, roles, MFA, session control | - |
| Risk analysis, DPIA, policies, training | **Partly** (check output and reports are inputs) | Do and document them | [HIPAA.md](HIPAA.md), [GDPR.md](GDPR.md) |
| Contracts (BAA, DPA, transfers) | **Partly** (records that one exists) | Sign and manage them | `Vendors.cs` |
| Breach response and notice | **Partly** (blocked events are recorded) | Detect, assess, notify | `Ledger.cs` |
| AI Act transparency (Art. 50) | **Not covered** | Tell callers they are talking to an AI | [EU-AI-ACT-EHDS.md](EU-AI-ACT-EHDS.md) |
| PHIZero's own code | Tests, CodeQL, Scorecard, SBOM, licence gate, signed release provenance | Pin a version; verify release files with `gh attestation verify`; report bugs privately | `.github/workflows/`, [SECURITY.md](../../SECURITY.md) |
