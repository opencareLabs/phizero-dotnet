# .NET clinic chat, shaped for Azure

A console chat app on [Microsoft.Extensions.AI](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai)
with tool calls and PHIZero in front of the model. `appsettings.json` picks the model:

| `Chat:Provider` | Model | Used by the tests |
|---|---|---|
| `local` (default) | any OpenAI-compatible server: llama.cpp, Ollama | yes |
| `azure` | Azure OpenAI v1 endpoint (`https://YOUR-RESOURCE.openai.azure.com/openai/v1/`), deployment name, key from `AZURE_OPENAI_API_KEY` | no: placeholders only, never called |

```csharp
IChatClient chat = new ChatClientBuilder(model)
    .UseFunctionInvocation()                  // runs the tools the model asks for
    .UsePHIZero(guard, "chat-llm", "chat-1")  // masks before the model; tool args by allow-list; tool results masked
    .Build();
```

The policy ([`phizero.yaml`](phizero.yaml)) treats the model as one that may not get PHI, whichever
provider is set. `book_appointment` (your own booking system) gets the real name and date of birth;
`send_sms` (a third-party API) gets no PHI, only tokens. Semantic Kernel apps add
`kernel.UsePHIZero(guard, "chat-llm")` instead (see [`dotnet/README.md`](../../dotnet/README.md)).

Fake data only. Not a compliance guarantee.

## Run

Needs the .NET 10 SDK and the NER model (see the main README, .NET quick start).

```powershell
# a local model on http://localhost:8080/v1 (llama.cpp: llama-server -m model.gguf --jinja)
$env:PHIZERO_NER_MODEL = "dotnet\models\bert-base-NER"
dotnet run --project examples\dotnet-azure-chat
```

For Azure, set `Chat__Provider=azure`, `Chat__Azure__Endpoint`, `Chat__Azure__Deployment` and
`AZURE_OPENAI_API_KEY`. The app refuses to start while the endpoint is still the placeholder.

## Smoke test ($0, no route out)

```powershell
powershell -File examples\dotnet-azure-chat\smoke.ps1 [-Runs 3]
```

llama.cpp (Qwen3-4B-Instruct-2507, CPU, tool calls on) and the app share a Docker `--internal`
network. The app types the lines in [`script.txt`](script.txt) as a fake patient, then checks
every request body it sent to the model and every connection it opened. A pass needs 0 PHI values
in the model requests, no connection to any host but the model, and a `book_appointment` call.
Results: `runs\run-N\summary.json`.

## Limits

* Azure OpenAI was not called. The `azure` branch is the documented v1 shape and was only compiled.
* The scripted patient does not adapt to the model's replies; a small model may skip a tool call.
* On CPU a reply can take minutes. The local client waits up to 5 minutes and does not retry.
