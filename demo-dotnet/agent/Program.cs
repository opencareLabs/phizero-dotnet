// PHIZero .NET demo voice agent. Fake patients only; runs on a Docker --internal network.
// local Whisper (Whisper.net) STT -> PHIZero IChatClient guard -> "cloud" LLM vendor stub (a real
// local model behind it) -> PHIZero TTS router (cloud TTS stub | local Piper) -> audio back.
// PHIZERO=off runs the same pipeline without the guard (the control run).
//   POST /turn (body: caller WAV; header X-Call-Id) -> reply WAV
//   POST /end  -> writes the counts-only ledger and the network summary to /out
using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.AI;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using OpenTelemetry;
using OpenTelemetry.Trace;
using PHIZero;
using PHIZero.AI;
using PHIZero.DemoAgent;
using PHIZero.Detection;
using PHIZero.Logging;
using PHIZero.Telemetry;
using Whisper.net;

bool on = Env("PHIZERO", "on") == "on";
int patients = int.Parse(Env("PATIENTS", "3"));
float unsureBelow = float.Parse(Env("UNSURE_BELOW", "0.5"), System.Globalization.CultureInfo.InvariantCulture);
var policy = Policy.Load("/app/policy.yaml");
var guard = new PHIGuard(policy, new Detector(policy.Detection, "/models/bert-base-NER"));
if (on && Env("WATCH_LIST", "on") == "on")
    guard.Watch("NAME", Evals.FakePatients(patients).Select(p => p.Name));  // today's appointment list (fake)
string llmUrl = policy.Engine("cloud-llm").Endpoint, cloudTts = policy.Engine("cloud-tts").Endpoint, localTts = policy.Engine("local-piper").Endpoint;
string system = File.ReadAllText("/app/system-prompt.txt");

var net = new NetRecorder("/out/agent-net.jsonl");
var ca = X509CertificateLoader.LoadCertificateFromFile("/certs/ca.pem");
var http = new HttpClient(net.Handler(ca)) { Timeout = TimeSpan.FromSeconds(300) };
await Canary(http);

using var whisper = WhisperFactory.FromPath("/models/ggml-base.en.bin");
using var stt = whisper.CreateBuilder().WithLanguage("en").WithProbabilities().WithThreads(4).Build();
var sttLock = new SemaphoreSlim(1);

var builder = WebApplication.CreateSlimBuilder(args);
builder.Logging.ClearProviders();
ILoggerProvider file = new LineLoggerProvider("/out/agent.log"), console = new LineLoggerProvider(null);
builder.Logging.AddProvider(on ? new PHIZeroLoggerProvider(file, guard) : file);
builder.Logging.AddProvider(on ? new PHIZeroLoggerProvider(console, guard) : console);
builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.AspNetCore.Server.Kestrel", LogLevel.Error);  // the image's default-port notice
var agentCert = X509Certificate2.CreateFromPemFile("/certs/agent.pem", "/certs/agent-key.pem");
builder.WebHost.ConfigureKestrel(k =>
{
    k.Limits.MaxRequestBodySize = 20 * 1024 * 1024;
    k.ListenAnyIP(8443, o => o.UseHttps(new HttpsConnectionAdapterOptions
        { ServerCertificate = agentCert, SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }));
});
var app = builder.Build();
var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("agent");

// Traces: spans carry the transcript as an attribute (what many LLM tracers do).
var source = new ActivitySource("phizero-demo");
var tpb = Sdk.CreateTracerProviderBuilder().AddSource("phizero-demo").SetSampler(new AlwaysOnSampler());
if (on) tpb.AddProcessor(new PHIScrubProcessor(guard));
using var tracer = tpb.AddProcessor(new SimpleActivityExportProcessor(new JsonlSpanExporter("/out/traces.jsonl"))).Build();

TranscriptStore? store = on ? new TranscriptStore("/vault/transcripts", Crypto.KeyFromEnv(policy.Transcripts.KeyEnv), policy.Transcripts.RetentionDays) : null;
IChatClient vendor = new VendorChatClient(http, llmUrl);
IChatClient chat = on ? new ChatClientBuilder(vendor).UsePHIZero(guard, "cloud-llm", o => (string)o!.AdditionalProperties!["call"]!).Build() : vendor;
// CHAT=sk: the same vendor and model through Semantic Kernel, guarded by the PHIZero kernel filters only.
Kernel? kernel = null;
if (Env("CHAT", "meai") == "sk")
{
    var kb = Kernel.CreateBuilder();
    kb.Services.AddSingleton<IChatCompletionService>(vendor.AsChatCompletionService());
    kernel = kb.Build();
    if (on) kernel.UsePHIZero(guard, "cloud-llm");
}
var histories = new Dictionary<string, List<ChatMessage>>();
var ttsCounts = new Dictionary<string, int> { ["cloud-tts"] = 0, ["local-piper"] = 0 };
var sentenceSplit = new Regex(@"(?<=[.!?])\s+");
var callIdRule = new Regex(@"^[A-Za-z0-9_.\-]{1,96}$", RegexOptions.CultureInvariant);

app.MapPost("/turn", async (HttpRequest req) =>
{
    // The call id comes from the request and goes into file names and log lines: accept a plain id only
    // (the same rule as TranscriptStore), and keep every file it names inside /vault.
    var call = req.Headers["X-Call-Id"].ToString();
    if (!callIdRule.IsMatch(call)) return Results.BadRequest("X-Call-Id must be 1-96 letters, digits, '_', '.' or '-'");
    string heardFile = VaultFile($"heard-{call}.jsonl"), plainFile = VaultFile($"plain-{call}.txt");
    if (heardFile.Length == 0 || plainFile.Length == 0) return Results.BadRequest("X-Call-Id names a file outside /vault");
    using var ms = new MemoryStream();
    await req.Body.CopyToAsync(ms);
    var t0 = Stopwatch.GetTimestamp();
    var (heard, unsure) = await Transcribe(ms.ToArray());
    var t1 = Stopwatch.GetTimestamp();
    var spoken = new List<(string Engine, string Text, byte[] Wav)>();
    using (var span = source.StartActivity("turn"))
    {
        span?.SetTag("stt.text", heard);
        var session = guard.Session(call);
        File.AppendAllText(heardFile, JsonSerializer.Serialize(new { heard }) + "\n");  // inside the boundary
        if (on) session.NoteUnsure(unsure);
        if (store is not null) store.Append(session, "caller", heard);  // masks with the agent's question as context
        else File.AppendAllText(plainFile, heard + "\n");
        log.LogInformation("call {Call} heard: {Heard}", OneLine(call), OneLine(heard));  // after masking, so the vault knows this turn's values
        if (!histories.TryGetValue(call, out var hist)) histories[call] = hist = [new ChatMessage(ChatRole.System, system)];
        hist.Add(new ChatMessage(ChatRole.User, heard));
        string? said = null;
        try
        {
            if (kernel is not null)
                said = await SkTurn(kernel, call, hist);  // restored text; the TTS router finds the PHI in it
            else
            {
                var resp = await chat.GetResponseAsync(hist, new ChatOptions { AdditionalProperties = new() { ["call"] = call } });
                said = on ? (string)resp.AdditionalProperties![PHIZeroChatClient.MaskedTextKey]! : resp.Text;
            }
        }
        catch (PHIBlockedException)
        {
            log.LogWarning("call {Call}: no reply (LLM call blocked by the guard); asking again", OneLine(call));
        }
        if (said is not null)
        {
            hist.Add(new ChatMessage(ChatRole.Assistant, said));
            foreach (var sentence in sentenceSplit.Split(said.Trim()).Where(x => x.Length > 0))
            {
                // like Pipecat's TTS services, whole sentences; with the guard, each one is routed
                string engine = "cloud-tts", text = sentence;
                if (on)
                {
                    var route = guard.Session(call).ForTts(sentence, "cloud-tts");
                    (engine, text) = (route.Engine, route.Text);
                }
                var wav = await Speak(engine == "cloud-tts" ? cloudTts : localTts, text);
                ttsCounts[engine]++;
                spoken.Add((engine, text, wav));
            }
        }
        var spokenText = string.Join(" ", spoken.Select(x => x.Text));
        span?.SetTag("tts.text", spokenText);
        log.LogInformation("call {Call} said: {Said}", OneLine(call), OneLine(spokenText));
        if (store is not null && spoken.Count > 0) store.Append(session, "agent", spokenText);
    }
    var t2 = Stopwatch.GetTimestamp();
    if (spoken.Count == 0)  // fail closed: ask again, on the local TTS
        spoken.Add(("local-piper", "", await Speak(localTts, "Sorry, could you say that again?")));
    var body = Wav.Join(spoken.Select(x => x.Wav).ToList());
    var resHeaders = new HeaderDictionary
    {
        ["X-Timing-Ms"] = $"{Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds:0},{Stopwatch.GetElapsedTime(t1, t2).TotalMilliseconds:0}",
        ["X-TTS-Engines"] = string.Join(",", ttsCounts.Where(kv => kv.Value > 0).Select(kv => kv.Key).Order()),
    };
    foreach (var (k, v) in resHeaders) req.HttpContext.Response.Headers[k] = v;
    return Results.Bytes(body, "audio/wav");
});

app.MapPost("/end", () =>
{
    guard.Ledger.WriteJsonl("/out/events.jsonl");
    int purged = store?.Purge() ?? 0;
    File.WriteAllText("/out/agent-summary.json", new JsonObject
    {
        ["agent_net"] = net.Summary(), ["tts_counts"] = JsonSerializer.SerializeToNode(ttsCounts), ["purged_transcripts"] = purged,
        ["ledger_totals"] = JsonSerializer.SerializeToNode(guard.Ledger.Totals()), ["impl"] = "dotnet",
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    return Results.Json(new { ok = true });
});

File.WriteAllText("/out/agent-ready", "1");
await app.RunAsync();
return;

async Task<(string Heard, List<string> Unsure)> Transcribe(byte[] wav)
{
    var samples = Wav.To16kMono(wav);
    await sttLock.WaitAsync();
    try
    {
        var texts = new List<string>();
        var words = new List<(string W, float P)>();
        await foreach (var seg in stt.ProcessAsync(samples))
        {
            texts.Add(seg.Text.Trim());
            foreach (var tok in seg.Tokens ?? [])
            {
                var t = tok.Text ?? "";
                if (t.StartsWith("[_") || t.StartsWith("<|")) continue;  // special tokens
                if (t.StartsWith(' ') || words.Count == 0) words.Add((t.Trim(), tok.Probability));
                else words[^1] = (words[^1].W + t, Math.Min(words[^1].P, tok.Probability));
            }
        }
        return (string.Join(" ", texts.Where(x => x.Length > 0)), words.Where(w => w.P < unsureBelow).Select(w => w.W).ToList());
    }
    finally { sttLock.Release(); }
}

async Task<byte[]> Speak(string url, string text)
{
    using var r = await http.PostAsJsonAsync(url, new { text });
    r.EnsureSuccessStatusCode();
    return await r.Content.ReadAsByteArrayAsync();
}

async Task Canary(HttpClient h)
{
    // A misconfigured cloud fallback. It must fail on the internal network.
    string res;
    try
    {
        using var cts = new CancellationTokenSource(3000);
        await h.GetAsync("https://api.openai.com/v1/models", cts.Token);
        res = "connected";
    }
    catch (Exception e) { res = "blocked: " + (e.InnerException?.GetType().Name ?? e.GetType().Name); }
    File.WriteAllText("/out/agent-canary.json", JsonSerializer.Serialize(new { canary = "https://api.openai.com/v1/models", result = res }));
}

// One Semantic Kernel turn: the history as a chat prompt; each text is a variable, so SK encodes it.
static async Task<string> SkTurn(Kernel kernel, string call, List<ChatMessage> hist)
{
    var t = new System.Text.StringBuilder();
    var args = new KernelArguments { [PHIZeroKernelFilter.SessionKey] = call };
    for (int i = 0; i < hist.Count; i++)
    {
        t.Append($"<message role=\"{hist[i].Role.Value}\">{{{{$m{i}}}}}</message>\n");
        args[$"m{i}"] = hist[i].Text;
    }
    var r = await kernel.InvokePromptAsync(t.ToString(), args);
    return r.GetValue<string>() ?? "";
}

// A file directly under /vault, or "" when the name would resolve anywhere else.
static string VaultFile(string name)
{
    var root = Path.GetFullPath("/vault") + Path.DirectorySeparatorChar;
    var full = Path.GetFullPath(Path.Combine(root, name));
    return full.StartsWith(root, StringComparison.Ordinal) && Path.GetDirectoryName(full) + Path.DirectorySeparatorChar == root ? full : "";
}

// A log line per event: CR and LF in a logged value cannot start a fake line.
static string OneLine(string s) => s.Replace("\r", "", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

static string Env(string k, string d) => Environment.GetEnvironmentVariable(k) is { Length: > 0 } v ? v : d;
