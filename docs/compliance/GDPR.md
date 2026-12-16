# PHIZero for .NET and the GDPR

> **Not legal advice. Not a certification.** PHIZero supports some GDPR
> measures in a voice or AI pipeline. It does not make any processing GDPR
> compliant by itself. The controller (here: "the clinic") and its processors
> stay responsible. Sources were read on 2026-12-15.

This page is the .NET copy of
[GDPR.md in opencareLabs/phizero](https://github.com/opencareLabs/phizero/blob/main/docs/compliance/GDPR.md).
The analysis is the same; the evidence points at `src/PHIZero/` and the xUnit tests in `tests/PHIZero.Tests/`.

Rule text: [Regulation (EU) 2016/679 (GDPR) on EUR-Lex](https://eur-lex.europa.eu/eli/reg/2016/679/oj/eng).
The UK GDPR uses the same article numbers for the articles below.

Health data is a special category under Art. 9(1). A clinic needs an Art. 6
lawful basis and an Art. 9(2) condition (for example 9(2)(h), provision of
health care). PHIZero has no part in that choice.

## Pseudonymisation is not anonymisation (Art. 4(5), Recital 26)

* Art. 4(5) defines pseudonymisation: data can no longer be tied to a person
  without extra information that is kept apart and protected.
* Recital 26: pseudonymised data is still personal data. Only data that is
  anonymous, taking into account all means reasonably likely to be used, falls
  outside the GDPR.
* The EDPB's [Guidelines 01/2025 on pseudonymisation](https://www.edpb.europa.eu/public-consultations/guidelines-012025-on-pseudonymisation_en)
  explain the same point and how pseudonymisation supports Art. 25 and 32.

**PHIZero masking is pseudonymisation at best, never anonymisation.** The vault
holds the real values so they can be put back; the conversation around the
tokens can still identify a person; the detector can miss values. Masked text
sent to an AI model is still personal health data, and the model vendor is a
processor (or a controller, depending on its terms).

## Mapping

| Article | What PHIZero does | Evidence | What stays the clinic's job |
|---|---|---|---|
| Art. 5(1)(c) data minimisation | **Partly.** The AI model gets tokens instead of found values; each tool gets only the labels it is allowed. (The scores-only eval export gate is in the Python package only.) | `Guard.cs`, `AI/PHIZeroChatClient.cs`; `GuardTests.NoPhiReachesTheLlmInAnyScript`, `GuardTests.ToolsGetOnlyAllowedLabels` | Decide what data the service needs at all. |
| Art. 5(1)(e) storage limitation | **Partly.** Transcripts are deleted after `retention_days`. | `Transcripts.cs` (`Purge`); no .NET unit test yet | Retention for every other store, vendor and backup. |
| Art. 5(1)(f) integrity and confidentiality | **Partly.** TLS 1.2+ on each hop, AES-256-GCM transcripts, scrubbed logs and traces. | `Transit.cs`, `Vault.cs` (`Crypto`), `Logging/`, `Telemetry/`; `GuardTests.TransitRefusesPlainHops`, `GuardTests.VaultIsEncryptedAtRest`, `AdapterTests.LoggerProviderScrubsMessagesValuesAndExceptions`, `AdapterTests.OtelProcessorScrubsSpansBeforeExport` | Security of the whole system. |
| Art. 5(2) accountability | **Partly.** The proof report shows, per run, which hops got PHI and that 0 of N known fake values leaked; the policy file records each choice. | `Report.cs`, `examples/policy.yaml`; `ReportTests.ReportHasTheSharedShape` | Records of processing (Art. 30), DPO, documentation. |
| Art. 9 special categories | Not covered. PHIZero does not choose a legal basis. | - | Lawful basis and Art. 9(2) condition. |
| Art. 25 data protection by design and by default | **Partly.** Defaults lean safe: unknown policy keys are refused, a remote STT engine needs PHI rights, a PHI sentence never goes to a cloud TTS not allowed PHI, the Azure de-identification finder is off unless turned on. | `Policy.cs`, `Vendors.cs` (`SpeechEngines`); `GuardTests.PolicyRefusesUnknownKeysAndChecksConsistency`, `GuardTests.TtsBlockModeSpeaksNeutralWords`, `AdapterTests.AzureSpeechRoutingAndAudioLoggingCheck` | Design the service; PHIZero is one measure inside it. |
| Art. 28 processors | **Partly.** A remote engine allowed personal health data fails `phizero check` unless `baa_or_dpa: true` is recorded; vendor traps (retention, logging, model training) are flagged. | `Vendors.cs`; `GuardTests.VendorTrapsAreFound` | Sign the Art. 28(3) DPA with every processor; check sub-processors. PHIZero cannot see contracts. |
| Art. 32 security of processing | **Partly.** Art. 32(1)(a) names pseudonymisation and encryption; PHIZero does both for the guarded pipeline. Art. 32(1)(d) testing: the leak scan and the shared test cases can be rerun. | `Guard.cs`, `Vault.cs`, `LeakScan.cs`, `spec/cases/`; `SpecCaseTests` | Risk-based choice of measures, access control, resilience, backups. |
| Art. 33-34 breach notice | **Partly.** A blocked hop is recorded. Art. 34(3)(a): notice to people may not be needed if data was encrypted and the key was safe; sealed transcripts help there. | `Ledger.cs`, `Transcripts.cs` | Detect, assess and report breaches within 72 hours (Art. 33). |
| Art. 35 DPIA | **Partly.** `phizero check` output and the proof report are evidence for a DPIA (what data goes where, which measures). | `src/PHIZero.Cli`, `Report.cs`; `ReportTests` | Run the DPIA: large-scale health data processing usually needs one (Art. 35(3)(b)). |
| Art. 44-49 transfers outside the EU/EEA | **Partly.** The policy records each engine's endpoint, and local engines keep data in place. PHIZero does not know a vendor's region or transfer terms. | `examples/policy.yaml` (`endpoint`), `Policy.cs` | Choose EU regions, adequacy decisions or SCCs, and transfer risk checks. |
| Art. 15-22 data subject rights | Not covered. Sealed transcripts can be read with the key for an access request. | `Transcripts.cs` (`Read`) | Answer access, erasure and other requests. |

## Sources

* [GDPR, Regulation (EU) 2016/679, EUR-Lex](https://eur-lex.europa.eu/eli/reg/2016/679/oj/eng): Art. 4(5), 5, 9, 25, 28, 30, 32-35, 44-49, Recital 26.
* [EDPB Guidelines 01/2025 on pseudonymisation](https://www.edpb.europa.eu/public-consultations/guidelines-012025-on-pseudonymisation_en).
* [EDPB Guidelines 4/2019 on Article 25 data protection by design and by default](https://www.edpb.europa.eu/documents/guideline/guidelines-42019-on-article-25-data-protection-by-design-and-by-default_en).
