# Live cloud test (Azure Speech, Fish Audio, Azure de-identification)

A test of PHIZero for .NET against real cloud services, with **fake patients only**. The demo
(`demo-dotnet/`) runs on a closed Docker network with stubs; this one calls the real services.

```
caller audio -> cloud STT (Azure Speech or Fish Audio)          hears raw audio: phi_allowed
             -> PHIZero IChatClient guard (finder: local NER, Azure de-id, or both)
             -> local model (llama.cpp, CPU, 127.0.0.1)          guarded as a cloud LLM: tokens only
             -> PHIZero TTS router: clean sentence -> cloud TTS, sentence with PHI -> local TTS
logs (PHIZeroLoggerProvider) and traces (PHIScrubProcessor) are written to files
```

At the end the leak scan reads the model requests, the text sent to the cloud TTS, the log and the
traces, and counts how many of the fake patients' values (6 per patient) are in each.

## Run

Needs: an Azure Speech resource (the script refuses anything but the free F0 tier), a de-identification
service with the *DeID Data Owner* role for your `az login`, a Fish Audio key for the `fish-*` runs, Docker, and
the Python demo models (`demo/run.ps1` in [opencareLabs/phizero](https://github.com/opencareLabs/phizero)).

```powershell
# 1) caller audio, made locally with Kokoro (no network); phizero-gcp:0.6 is built from opencareLabs/phizero
#    (tools/gcp-live/Dockerfile) and has phizero with the Kokoro parts
docker run --rm --network none -e PYTHONPATH=/demoapp -v "${work}:/work" -v "${PWD}\tools\azure-live:/tool:ro" `
  -v "..\phizero\demo\app:/demoapp:ro" -v "${kokoro}:/kokoro:ro" phizero-gcp:0.6 python /tool/make_audio.py
# 2) the runs; -Kokoro: the sentences with PHI are spoken by local-kokoro (PHIZero.Kokoro)
powershell -ExecutionPolicy Bypass -File tools\azure-live\run.ps1 -Work $work -Kokoro $kokoro -Runs azure-deid,azure-off
```

Runs: `azure-local`, `azure-deid` (local finders + Azure de-id), `azure-deid-only` (rules + Azure de-id, no
local NER, no appointment watch list), `azure-off` (no guard, 1 patient: shows the scan is not blind),
`fish-local`, `fish-off`, and `azure-plain` (no PHIZero: each caller turn goes through Azure de-id `Redact` once, and
that text goes to the model, the log and the trace). The `fish-*` runs use caller audio made with Fish Audio TTS (`--make-audio fish`).
Each run writes `runs/<name>/summary.json`: leaks per sink, calls, audio seconds, characters and de-id bytes sent.

The keys stay in the script's process: the Speech key from `az cognitiveservices account keys list`, the
Fish Audio key from `FISH_API_KEY` or the fishvoice DPAPI file. They are never printed.

The shared spec cases with the Azure de-identification service as a finder:

```powershell
$env:PHIZERO_AZURE_DEID_ENDPOINT = "https://<your-service>.api.eus001.deid.azure.com"
$env:PHIZERO_AZURE_DEID_MODE = "replace"   # or "add" (default): next to the local NER
dotnet test tests/PHIZero.Tests --filter "FullyQualifiedName~SpecCaseTests"
```

Every shared spec case through Azure de-id alone (Redact, Surrogate, and with the question sent too), PHIZero and
PHIZero + Azure, scored the same way, plus the other kinds of detail in `extra-types.json`
([docs/proof/phizero-vs-azure-deid.md](../../docs/proof/phizero-vs-azure-deid.md)):

```powershell
bin\Release\net10.0\PHIZero.AzureLive.exe --compare-text compare-text.json --deid-endpoint $url
```

`baa_or_dpa: true` in `policy.yaml` is there for fake data only. For real data, set it only after you sign a
BAA or DPA that covers the service.
