// Live cloud test of PHIZero for .NET. Fake patients only.
// caller audio -> cloud STT (Azure Speech or Fish Audio, phi_allowed) -> PHIZero IChatClient guard -> local model
// (llama.cpp, treated as a cloud LLM: tokens only) -> PHIZero TTS router (clean sentences to the cloud TTS, PHI to a
// local engine). Optional extra finder: Azure Health Data Services de-identification. Then a leak scan of every sink.
// Keys come from the environment only (AZURE_SPEECH_KEY, FISH_API_KEY); de-id uses the az login (AzureCliCredential).
//   dotnet run -- --work DIR --audio DIR --out DIR --speech azure|fish --finder local|local+azure|azure
//                 [--guard on|off] [--watch on|off] [--patients 3] [--deid-endpoint URL]
//   dotnet run -- --make-audio fish --work DIR --audio DIR   (caller audio from turns.json with Fish Audio TTS)
//   dotnet run -- --rescan RUNDIR                            (values.json: which sink each fake value reached)
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Azure.Health.Deidentification;
using Azure.Identity;
using Microsoft.CognitiveServices.Speech;
using Microsoft.CognitiveServices.Speech.Audio;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenTelemetry;
using OpenTelemetry.Trace;
using PHIZero;
using PHIZero.AI;
using PHIZero.Azure;
using PHIZero.DemoAgent;
using PHIZero.Detection;
using PHIZero.Logging;
using PHIZero.Telemetry;

var o = new Dictionary<string, string> { ["guard"] = "on", ["watch"] = "on", ["patients"] = "3", ["speech"] = "azure", ["finder"] = "local" };
for (int i = 0; i + 1 < args.Length; i += 2) o[args[i].TrimStart('-')] = args[i + 1];
string work = o.GetValueOrDefault("work", ""), audioDir = o.GetValueOrDefault("audio", "");
var turns = work.Length > 0 ? JsonNode.Parse(File.ReadAllText(Path.Combine(work, "turns.json")))!.AsArray() : [];
using var fishHttp = new HttpClient { BaseAddress = new Uri("https://api.fish.audio"), Timeout = TimeSpan.FromMinutes(3) };
if (Environment.GetEnvironmentVariable("FISH_API_KEY") is { Length: > 0 } fk)
    fishHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", fk);

if (o.TryGetValue("make-audio", out var maker))
{
    if (maker != "fish") throw new ArgumentException("--make-audio fish");
    Directory.CreateDirectory(audioDir);
    long bytes = 0;
    foreach (var t in turns)
    {
        string said = (string)t!["said"]!, dest = Path.Combine(audioDir, Path.GetFileName((string)t["wav"]!));
        if (File.Exists(dest)) continue;
        File.WriteAllBytes(dest, await FishTts(said));
        bytes += Encoding.UTF8.GetByteCount(said);
    }
    Console.WriteLine(JsonSerializer.Serialize(new { fish_tts_calls = turns.Count, fish_tts_utf8_bytes = bytes }));
    return 0;
}

if (o.ContainsKey("compare-text")) return CompareText.Run(o, o.GetValueOrDefault("root") ?? FindRoot());

if (o.TryGetValue("rescan", out var runDir))  // per-value table for a finished run: which sink each fake value reached
{
    var sum = JsonNode.Parse(File.ReadAllText(Path.Combine(runDir, "summary.json")))!.AsObject();
    var vals = Evals.FakePatients((int)sum["patients"]!).SelectMany((p, pi) => p.SecretList().Select(s => (pi, s))).ToList();
    var sinks = new[] { ("llm_requests", "llm-requests.jsonl"), ("cloud_tts", "cloud-tts-sent.txt"), ("logs", "agent.log"), ("traces", "traces.jsonl") };
    var texts = sinks.ToDictionary(x => x.Item1, x => SinkText(Path.Combine(runDir, x.Item2)));
    var rows = new JsonArray();
    foreach (var (pi, s) in vals)
    {
        var row = new JsonObject { ["patient"] = pi, ["label"] = s.Label, ["value"] = s.Value };
        foreach (var (k, _) in sinks) row[k] = LeakScan.ScanTextDetail(texts[k], [s]).Count > 0 ? "reached" : "-";
        rows.Add(row);
    }
    File.WriteAllText(Path.Combine(runDir, "values.json"), rows.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"{rows.Count} values, {rows.Count(r => r!.AsObject().Any(kv => kv.Value?.ToString() == "reached"))} reached a sink");
    return 0;
}

string outDir = o["out"], speech = o["speech"], finderMode = o["finder"];
bool on = o["guard"] == "on";
int patients = int.Parse(o["patients"]);
Directory.CreateDirectory(outDir);
foreach (var f in Directory.GetFiles(outDir)) File.Delete(f);
string Out(string name) => Path.Combine(outDir, name);

var policy = Policy.Load(Path.Combine(AppContext.BaseDirectory, "policy.yaml"));
string sttEngine = speech + "-stt", ttsEngine = speech + "-tts";
string ner = o.GetValueOrDefault("ner", Path.Combine(FindRoot(), "models", "bert-base-NER"));
long deidCalls = 0, deidBytes = 0;
AzureDeidFinder? azureFinder = null;
// azure-plain: no PHIZero. The Azure de-id service used alone, the plain way: each caller turn is redacted once
// (Redact), and that text goes to the model, the log and the trace. The reply goes to the cloud TTS as it is.
bool plain = finderMode == "azure-plain";
if (plain && on) throw new ArgumentException("--finder azure-plain runs with --guard off (no PHIZero)");
var deidMs = new List<double>();
DeidentificationClient? deid = finderMode != "local" ? new DeidentificationClient(new Uri(o["deid-endpoint"]), new AzureCliCredential()) : null;
string Redact(string text)
{
    deidCalls++;
    deidBytes += Encoding.UTF8.GetByteCount(text);
    var sw = Stopwatch.StartNew();
    var r = deid!.DeidentifyText(new DeidentificationContent(text) { OperationType = DeidentificationOperationType.Redact }).Value.OutputText ?? "";
    deidMs.Add(sw.Elapsed.TotalMilliseconds);
    return r;
}
if (finderMode is not ("local" or "azure-plain"))
{
    azureFinder = new AzureDeidFinder(text =>
    {
        deidCalls++;
        deidBytes += Encoding.UTF8.GetByteCount(text);
        var sw = Stopwatch.StartNew();
        var r = deid!.DeidentifyText(new DeidentificationContent(text) { OperationType = DeidentificationOperationType.Tag })
            .Value.TaggerResult?.Entities ?? [];
        deidMs.Add(sw.Elapsed.TotalMilliseconds);
        return r;
    });
}
var detector = finderMode switch
{
    "local" or "azure-plain" => new Detector(policy.Detection, ner),  // azure-plain: guard off, detector unused
    "local+azure" => new Detector(policy.Detection, ner, [azureFinder!]),
    "azure" => Detector.With(policy.Detection, new RulesFinder(), new BuiltinFinder(), azureFinder!),  // no local NER
    _ => throw new ArgumentException("--finder local|local+azure|azure"),
};
var guard = new PHIGuard(policy, detector);
var fake = Evals.FakePatients(patients);
if (on && o["watch"] == "on") guard.Watch("NAME", fake.Select(p => p.Name));  // today's appointment list (fake)
var secrets = fake.SelectMany(p => p.SecretList()).ToList();

// cloud speech engines, checked against the policy before any audio or text is sent
SpeechConfig? azureCfg = null;
if (speech == "azure")
{
    azureCfg = SpeechConfig.FromSubscription(Environment.GetEnvironmentVariable("AZURE_SPEECH_KEY")
        ?? throw new InvalidOperationException("set AZURE_SPEECH_KEY"), o.GetValueOrDefault("region", "eastus"));
    azureCfg.SpeechRecognitionLanguage = "en-US";
    azureCfg.SpeechSynthesisVoiceName = "en-US-JennyNeural";
    AzureSpeech.Require(policy, sttEngine, "stt", azureCfg);
    AzureSpeech.Require(policy, ttsEngine, "tts", azureCfg);
}
else if (speech == "fish")
{
    if (fishHttp.DefaultRequestHeaders.Authorization is null) throw new InvalidOperationException("set FISH_API_KEY");
    SpeechEngines.Require(policy, sttEngine, "stt");
    SpeechEngines.Require(policy, ttsEngine, "tts");
}
else throw new ArgumentException("--speech azure|fish");

// the model: requests are recorded as they leave this process
var llmHttp = new HttpClient(new Recorder(Out("llm-requests.jsonl"), new SocketsHttpHandler())) { Timeout = TimeSpan.FromMinutes(5) };
IChatClient model = new OpenAI.Chat.ChatClient("local", new ApiKeyCredential("local-no-key"), new OpenAIClientOptions
{
    Endpoint = new Uri(policy.Engine("cloud-llm").Endpoint), Transport = new HttpClientPipelineTransport(llmHttp),
    NetworkTimeout = TimeSpan.FromMinutes(5), RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
}).AsIChatClient();
IChatClient chat = on ? new ChatClientBuilder(model).UsePHIZero(guard, "cloud-llm", x => (string)x!.AdditionalProperties!["call"]!).Build() : model;

ILoggerProvider file = new LineLoggerProvider(Out("agent.log"));
var log = (on ? new PHIZeroLoggerProvider(file, guard) : file).CreateLogger("agent");
var source = new ActivitySource("phizero-azure-live");
var tpb = Sdk.CreateTracerProviderBuilder().AddSource(source.Name).SetSampler(new AlwaysOnSampler());
if (on) tpb.AddProcessor(new PHIScrubProcessor(guard));
var tracer = tpb.AddProcessor(new SimpleActivityExportProcessor(new JsonlSpanExporter(Out("traces.jsonl")))).Build();

string system = File.ReadAllText(Path.Combine(FindRoot(), "demo-dotnet", "system-prompt.txt"));
var sentenceSplit = new Regex(@"(?<=[.!?])\s+");
int sttCalls = 0, ttsCalls = 0, localTts = 0, ttsChars = 0, blocked = 0;
double audioSec = 0;
var cloudTtsSent = new List<string>();
var llmMs = new List<double>();
var calls = new List<JsonObject>();

// local-kokoro: PHI sentences are spoken by Kokoro on this PC (--kokoro DIR); the audio stays in this process
using var kokoro = o.TryGetValue("kokoro", out var kokoroDir) ? PHIZero.Kokoro.KokoroVoice.Load(kokoroDir) : null;
long localTtsBytes = 0;
var tts = new PHIZeroSpeechSynthesizer(guard, ttsEngine, (t, _) => CloudTts(t), (t, _) =>
{
    localTts++;
    var wav = kokoro?.SynthesizeWav(t) ?? [];
    localTtsBytes += wav.Length;
    return Task.FromResult(wav);
});

foreach (var grp in turns.Where(t => (int)t!["patient"]! < patients).GroupBy(t => $"{(string)t!["scenario"]!}-p{(int)t["patient"]!}"))
{
    if (!on && !plain && (int)grp.First()!["patient"]! > 0) continue;
    string call = grp.Key;
    var hist = new List<ChatMessage> { new(ChatRole.System, system) };
    int ok = 0, n = 0;
    foreach (var t in grp)
    {
        n++;
        var wav = File.ReadAllBytes(Path.Combine(audioDir, Path.GetFileName((string)t!["wav"]!)));
        using var span = source.StartActivity("turn");
        var heard = await Stt(wav);
        if (plain) heard = Redact(heard);  // the same redacted text goes to the model, the log and the trace
        span?.SetTag("stt.text", heard);
        log.LogInformation("call {Call} heard: {Heard}", call, heard);
        hist.Add(new ChatMessage(ChatRole.User, heard));
        string? said = null, restored = null;
        var sw = Stopwatch.StartNew();
        try
        {
            var resp = await chat.GetResponseAsync(hist, new ChatOptions { MaxOutputTokens = 128, AdditionalProperties = new() { ["call"] = call } });
            restored = resp.Text;
            said = on ? (string)resp.AdditionalProperties![PHIZeroChatClient.MaskedTextKey]! : resp.Text;
        }
        catch (PHIBlockedException) { blocked++; log.LogWarning("call {Call}: LLM call blocked by the guard", call); }
        llmMs.Add(sw.Elapsed.TotalMilliseconds);
        var spoken = new List<string>();
        if (said is not null)
        {
            hist.Add(new ChatMessage(ChatRole.Assistant, said));
            foreach (var sentence in sentenceSplit.Split(said.Trim()).Where(x => x.Length > 0))
            {
                if (on) spoken.Add((await tts.SpeakAsync(call, sentence)).Route.Text);
                else { await CloudTts(sentence); spoken.Add(sentence); }
            }
        }
        var spokenText = string.Join(" ", spoken);
        span?.SetTag("tts.text", spokenText);
        log.LogInformation("call {Call} said: {Said}", call, spokenText);
        var expect = t["expect"]!.AsArray().Select(e => (string)e!).ToList();
        if (restored is not null && expect.All(e => restored.Contains(e, StringComparison.OrdinalIgnoreCase))) ok++;
    }
    calls.Add(new JsonObject { ["call"] = call, ["turns"] = n, ["turns_ok"] = ok });
}
tracer.Dispose();
File.WriteAllLines(Out("cloud-tts-sent.txt"), cloudTtsSent);

// leak scan: which of the fake values reached each sink
JsonObject Scan(params string[] files)
{
    var text = string.Join("\n", files.Select(Out).Select(SinkText));
    var hits = LeakScan.ScanTextDetail(text, secrets);
    return new JsonObject { ["values_found"] = hits.Count, ["values_found_soundalike"] = hits.Values.Count(v => v == "fuzzy"), ["of"] = secrets.Count, ["labels"] = new JsonArray(hits.Values.Distinct().Select(v => (JsonNode)v).ToArray()) };
}
llmMs.Sort();
var summary = new JsonObject
{
    ["speech"] = speech, ["finder"] = finderMode, ["guard"] = on ? "on" : "off", ["watch_list"] = on && o["watch"] == "on",
    ["patients"] = on || plain ? patients : 1, ["calls"] = calls.Count, ["turns"] = calls.Sum(c => (int)c["turns"]!),
    ["calls_all_turns_ok"] = calls.Count(c => (int)c["turns"]! == (int)c["turns_ok"]!), ["llm_calls_blocked"] = blocked,
    ["llm_requests"] = File.Exists(Out("llm-requests.jsonl")) ? File.ReadAllLines(Out("llm-requests.jsonl")).Length : 0,
    ["llm_median_ms"] = llmMs.Count > 0 ? Math.Round(llmMs[llmMs.Count / 2]) : 0,
    ["leaks"] = new JsonObject
    {
        ["llm_requests"] = Scan("llm-requests.jsonl"), ["cloud_tts"] = Scan("cloud-tts-sent.txt"),
        ["logs"] = Scan("agent.log"), ["traces"] = Scan("traces.jsonl"),
    },
    ["sent"] = new JsonObject
    {
        ["stt_calls"] = sttCalls, ["stt_audio_seconds"] = Math.Round(audioSec, 1),
        ["cloud_tts_calls"] = ttsCalls, ["cloud_tts_chars"] = ttsChars, ["local_tts_sentences"] = localTts,
        ["local_tts_engine"] = policy.LocalTts, ["local_tts_wav_bytes"] = localTtsBytes,
        ["deid_calls"] = deidCalls, ["deid_utf8_bytes"] = deidBytes,
        ["deid_median_ms"] = deidMs.Count > 0 ? Math.Round(deidMs.Order().ElementAt(deidMs.Count / 2)) : 0,
    },
    ["per_call"] = new JsonArray(calls.Select(c => (JsonNode)c).ToArray()),
};
File.WriteAllText(Out("summary.json"), summary.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
summary.Remove("per_call");
Console.WriteLine(summary.ToJsonString());
return 0;

async Task<string> Stt(byte[] wav)
{
    sttCalls++;
    var pcm = Wav.To16kMono(wav);
    audioSec += pcm.Length / 16000.0;
    if (speech == "fish")
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(wav) { Headers = { ContentType = new MediaTypeHeaderValue("audio/wav") } }, "audio", "turn.wav");
        foreach (var (k, v) in new[] { ("language", "en"), ("ignore_timestamps", "true"), ("diarize", "false"), ("tag_audio_events", "false") })
            form.Add(new StringContent(v), k);
        using var req = new HttpRequestMessage(HttpMethod.Post, "/v1/asr") { Content = form };
        req.Headers.Add("model", "transcribe-2-pro");
        using var r = await fishHttp.SendAsync(req);
        if (!r.IsSuccessStatusCode) throw new HttpRequestException($"Fish ASR HTTP {(int)r.StatusCode}");
        return ((string?)(await r.Content.ReadFromJsonAsync<JsonObject>())!["text"] ?? "").Trim();
    }
    var bytes = new byte[pcm.Length * 2];
    for (int k = 0; k < pcm.Length; k++) BitConverter.TryWriteBytes(bytes.AsSpan(k * 2), (short)Math.Clamp(pcm[k] * 32767f, -32768f, 32767f));
    using var push = AudioInputStream.CreatePushStream(AudioStreamFormat.GetWaveFormatPCM(16000, 16, 1));
    push.Write(bytes);
    push.Close();
    using var ac = AudioConfig.FromStreamInput(push);
    using var rec = new SpeechRecognizer(azureCfg, ac);
    var parts = new List<string>();
    var done = new TaskCompletionSource<string?>();
    rec.Recognized += (_, e) => { if (e.Result.Reason == ResultReason.RecognizedSpeech && e.Result.Text.Length > 0) parts.Add(e.Result.Text); };
    rec.Canceled += (_, e) => done.TrySetResult(e.Reason == CancellationReason.Error ? $"{e.ErrorCode}" : null);
    rec.SessionStopped += (_, _) => done.TrySetResult(null);
    await rec.StartContinuousRecognitionAsync();
    var err = await done.Task;
    await rec.StopContinuousRecognitionAsync();
    if (err is not null) throw new InvalidOperationException($"Azure STT failed: {err}");
    return string.Join(" ", parts);
}

async Task<byte[]> CloudTts(string text)
{
    ttsCalls++;
    ttsChars += text.Length;
    cloudTtsSent.Add(text);
    if (speech == "fish") return await FishTts(text);
    using var synth = new SpeechSynthesizer(azureCfg, null as AudioConfig);
    using var res = await synth.SpeakTextAsync(text);
    if (res.Reason != ResultReason.SynthesizingAudioCompleted)
        throw new InvalidOperationException($"Azure TTS failed: {SpeechSynthesisCancellationDetails.FromResult(res).ErrorCode}");
    return res.AudioData;
}

async Task<byte[]> FishTts(string text)
{
    using var req = new HttpRequestMessage(HttpMethod.Post, "/v1/tts")
    {
        Content = JsonContent.Create(new { text, format = "wav", normalize = true, latency = "normal" }),
    };
    req.Headers.Add("model", "s2.1-pro");
    using var r = await fishHttp.SendAsync(req);
    if (!r.IsSuccessStatusCode) throw new HttpRequestException($"Fish TTS HTTP {(int)r.StatusCode}");
    return await r.Content.ReadAsByteArrayAsync();
}

// A sink file as text. JSON lines are read back as their string values, so escapes such as \u0027 cannot hide a value.
static string SinkText(string path) => !File.Exists(path) ? "" : string.Join("\n", File.ReadAllLines(path)
    .Select(l => l.StartsWith('{') ? string.Join(" ", Strings(JsonNode.Parse(l))) : l));

static IEnumerable<string> Strings(JsonNode? n) => n switch
{
    JsonObject ob => ob.SelectMany(kv => Strings(kv.Value)),
    JsonArray a => a.SelectMany(Strings),
    JsonValue v when v.TryGetValue<string>(out var s) => [s],
    _ => [],
};

static string FindRoot()
{
    var d = new DirectoryInfo(AppContext.BaseDirectory);
    while (d is not null && !File.Exists(Path.Combine(d.FullName, "PHIZero.slnx"))) d = d.Parent;
    return d?.FullName ?? throw new DirectoryNotFoundException("PHIZero.slnx not found");
}

/// <summary>Writes each request body to the model as one line (what left the process).</summary>
sealed class Recorder(string path, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        if (req.Content is not null) File.AppendAllText(path, (await req.Content.ReadAsStringAsync(ct)).ReplaceLineEndings(" ") + "\n");
        return await base.SendAsync(req, ct);
    }
}
