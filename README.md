# PHIZero for .NET (v0.1)

Keep patient data (PHI/ePHI) out of every hop of a healthcare AI pipeline, with proof.
The .NET port of [PHIZero](https://github.com/opencareLabs/phizero). It reads the same rules
(`spec/rules.yaml`) and passes the same shared test cases (`spec/cases/`) as the Python package.

**Not a compliance guarantee. Not legal advice.** Fake patient data only in this repository.
Not on NuGet yet: build from source.

| Package | What is in it |
|---|---|
| `PHIZero` | Guard, token vault, detector (rules + local ONNX NER), `IChatClient` guard, Semantic Kernel filters, `ILogger` scrub and compliance redactor, OpenTelemetry processor, transit and vendor checks, leak scan, proof report, transcripts at rest |
| `PHIZero.Azure` | Optional: Azure Health Data Services de-identification as an extra finder (off by default), Azure AI Speech SDK allow-list and audio-logging check, PHI-aware TTS routing |
| `PHIZero.Cli` | `dotnet tool`: `phizero check`, `phizero report`, `phizero keygen` |

## Name finder model

The detector runs a local NER model with ONNX Runtime on the CPU. Nothing leaves the process.

* Model: [Xenova/bert-base-NER](https://huggingface.co/Xenova/bert-base-NER), `onnx/model_quantized.onnx` (int8, about 104 MiB), the ONNX export of [dslim/bert-base-NER](https://huggingface.co/dslim/bert-base-NER).
* Licence: **MIT** (both repositories), so it may be redistributed with its licence notice.
* Download once (CI pins revision `8e892123e8b7c2c0c2bd1dcb598b7d244c4e53aa` and checks SHA-256):

```powershell
$d = "dotnet\models\bert-base-NER"; mkdir $d -Force
$b = "https://huggingface.co/Xenova/bert-base-NER/resolve/main"
curl.exe -L -o "$d\model_quantized.onnx" "$b/onnx/model_quantized.onnx"
curl.exe -L -o "$d\vocab.txt" "$b/vocab.txt"
curl.exe -L -o "$d\config.json" "$b/config.json"
$env:PHIZERO_NER_MODEL = (Resolve-Path $d)
```

## Use

```csharp
var policy = Policy.Load("phizero.yaml");                // same schema as Python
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
dotnet run --project dotnet/src/PHIZero.Cli -- check phizero.yaml --probe --json check.json
dotnet run --project dotnet/src/PHIZero.Cli -- report --policy phizero.yaml --ledger events.jsonl --scan out/ --secrets secrets.json --out report/
```

The report JSON has the same shape as the Python report (`spec/report-shape.yaml`), with
`phizero_impl: dotnet`.

## Differences from the Python package

* Name finder: BERT NER (ONNX) instead of spaCy + Presidio. Presidio's built-in recognizers are
  replaced by small regexes (phone, email, URL, IP, SSN, card with Luhn, IBAN, specific dates).
  UK NHS, US passport and medical-licence numbers are not ported.
* Name-edge trimming has no part-of-speech tags: an edge word is dropped when it is a stop word,
  not a word, an everyday word in lower case, or drug-like.
* A NER place that is only a street name with no house number ("Main Street") is not masked
  (spaCy labels it a facility, which Python does not mask either).
* OpenTelemetry: span event names cannot be changed in .NET, so they are not scrubbed (event
  tags are). Put text in tags, not names.
* Semantic Kernel: prompt functions are told apart from tools by SK's internal type name.

## Tests

`dotnet test dotnet/PHIZero.slnx`: every case in `spec/cases/`, the phonetic keys and scores
against the Python reference (`spec/fuzzy-golden.json`), the report shape, the adapters, and an
over-mask count (port of `tools/overmask_count.py`).
