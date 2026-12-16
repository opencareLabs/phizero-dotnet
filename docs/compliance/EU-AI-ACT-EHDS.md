# PHIZero for .NET, the EU AI Act and the European Health Data Space

> **Not legal advice. Not a certification.** This page says where PHIZero can
> help with duties under these two EU regulations and where it cannot. Whether
> a system is high-risk, and who is its provider or deployer, is for the people
> who build and run it to decide. Sources were read on 2026-12-15.

The .NET copy of [EU-AI-ACT-EHDS.md in opencareLabs/phizero](https://github.com/opencareLabs/phizero/blob/main/docs/compliance/EU-AI-ACT-EHDS.md).
Evidence points at `src/PHIZero/` and the xUnit tests in `tests/PHIZero.Tests/`.

## 1. EU AI Act, Regulation (EU) 2024/1689

Text: [Regulation (EU) 2024/1689 on EUR-Lex](https://eur-lex.europa.eu/eli/reg/2024/1689/oj/eng),
as amended by the Digital Omnibus on AI,
[Regulation (EU) 2026/1744 on EUR-Lex](https://eur-lex.europa.eu/eli/reg/2026/1744/oj/eng)
(in force 27 July 2026,
[Commission news](https://digital-strategy.ec.europa.eu/en/news/ai-omnibus-enters-force)).

### Dates

| Date | What applies | Source |
|---|---|---|
| 1 Aug 2024 | Regulation in force | Art. 113 |
| 2 Feb 2025 | Prohibited practices (Art. 5); AI literacy (Art. 4, simplified by the Omnibus) | Art. 113(a); Reg. 2026/1744 |
| 2 Aug 2025 | General-purpose AI model rules, governance, penalties | Art. 113(b) |
| 2 Aug 2026 | Most other rules, including transparency duties in Art. 50 (for example, telling people they are talking to an AI system, Art. 50(1)) | Art. 113 |
| 2 Dec 2026 | Art. 50(2) marking of AI-made audio, image, video and text, for systems already on the market before 2 Aug 2026 | Reg. 2026/1744 (transition rule for Art. 50(2)) |
| 2 Dec 2027 | High-risk rules (Chapter III, Sections 1-3) for Annex III systems (moved from 2 Aug 2026) | Reg. 2026/1744; [Commission news](https://digital-strategy.ec.europa.eu/en/news/ai-omnibus-enters-force) |
| 2 Aug 2028 | High-risk rules for AI in products under Annex I law, such as medical devices (moved from 2 Aug 2027) | Reg. 2026/1744 |

### Does it apply to PHIZero itself?

PHIZero is an Apache-2.0 library. It uses a machine-learning name finder (BERT NER
in ONNX Runtime) inside a larger system. Art. 2(12) says the Act does not apply to AI
systems released under free and open-source licences, unless they are placed
on the market or put into service as high-risk systems, fall under Art. 5, or
fall under Art. 50. A clinic voice agent built with PHIZero is a different
system: its provider and deployer have their own duties.

### Where PHIZero helps and where it does not

| AI Act duty | PHIZero | Evidence | Who does the rest |
|---|---|---|---|
| Art. 50(1) tell people they are talking to an AI system (from 2 Aug 2026) | **Not covered.** PHIZero does not speak to the caller on its own. | - | The agent's greeting; provider and deployer. |
| Art. 10 data and data governance (high-risk) | **Partly.** Tests and demos use generated fake patients from the shared spec. (The scores-only export gate is in the Python package only.) | `Evals.cs`; `SpecCaseTests.SpecPatientsLoad` | Training, validation and test data of the actual AI system. |
| Art. 12 record-keeping, automatic logs (high-risk) | **Partly.** A counts-only event ledger (hop, action, engine, labels, session, time) and a per-run proof report. They hold no PHI values. | `Ledger.cs`, `Report.cs`; `GuardTests.LedgerJsonlMatchesPythonFields`, `ReportTests` | Logs of the whole system over its lifetime; Art. 19 and Art. 26(6) keep them at least 6 months. |
| Art. 13 transparency and instructions for deployers (high-risk) | **Partly, for this component.** The README states how .NET differs from Python, and the reports give measured counts and limits. | `README.md` ("Differences from the Python package"), `DOTNET-V0.1-REPORT.md` | Instructions for the full system. |
| Art. 14 human oversight (high-risk) | Not covered. | - | Provider design and deployer staff. |
| Art. 15 accuracy, robustness, cybersecurity (high-risk) | **Partly.** PHI reaching the model, logs or cloud TTS is a cybersecurity risk; PHIZero lowers it and tests it (78 xUnit tests, including every shared case, on 2026-12-15). It does not measure the model's own accuracy. | `tests/PHIZero.Tests/`, `spec/cases/` | The model's accuracy and robustness. |
| Art. 26 deployer duties; Art. 27 fundamental rights impact assessment | Not covered. | - | The deployer. |
| Using special-category data to find and fix bias (added by Reg. 2026/1744) | Not covered. | - | Provider. |

## 2. European Health Data Space, Regulation (EU) 2025/327

Text: [Regulation (EU) 2025/327 on EUR-Lex](https://eur-lex.europa.eu/eli/reg/2025/327/oj/eng).
Overview and timeline: [European Commission, EHDS Regulation](https://health.ec.europa.eu/ehealth-digital-health-and-care/european-health-data-space-regulation-ehds_en).

### Dates (Commission timeline; application rules are in Art. 105)

| Date | What happens |
|---|---|
| 26 Mar 2025 | In force; transition starts |
| Mar 2027 | Deadline for key Commission implementing acts |
| Mar 2029 | First priority data (patient summaries, ePrescriptions/eDispensations) exchanged in all Member States; secondary-use rules apply for most data categories |
| Mar 2031 | Second group (medical images, lab results, discharge reports); secondary use for remaining categories, such as genomic data |
| Mar 2035 | Third countries and international organisations may apply to join HealthData@EU |

### Where PHIZero fits

| EHDS area | PHIZero | Who does it |
|---|---|---|
| EHR system requirements, conformity and labelling (Chapter III) | **Not covered.** PHIZero is not an EHR system and does not store health records. | EHR system manufacturers. |
| People's access to and control over their health data (Chapter II) | **Not covered.** | Health care providers and Member States. |
| Secondary use: permits, health data access bodies, secure processing environments (Chapter IV) | **Not covered.** PHIZero is not a secure processing environment. | Data holders, health data access bodies, data users. |
| Data minimisation in AI tools that touch health data | **Partly.** Masking before the model, per-tool allow-lists and scores-only exports keep less health data in AI tooling. EHDS builds on the GDPR, so the [GDPR mapping](GDPR.md) applies. | Clinic, with PHIZero as one measure. |
