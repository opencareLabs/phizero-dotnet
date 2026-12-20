// Phone-style test of PHIZero.Telephony (the .NET match of examples/pipecat-clinic-bot/phone_test.py in
// opencareLabs/phizero), and the server for one real Twilio call.
//
//   caller (Kokoro voice -> 8 kHz mu-law, Twilio Media Streams JSON, real time; or a real phone via Twilio)
//     -> ws://127.0.0.1:<port>/media (Kestrel) -> TwilioMediaStream -> energy end-of-speech -> Whisper base.en (local)
//     -> PhoneCall: PHIZero mask -> Ollama (local model, OpenAI API on 127.0.0.1) -> TtsStream
//     -> clean sentences to the "cloud" voice stand-in, sentences with PHI to local Kokoro -> mu-law back
//
//   dotnet run -c Release --project tools/phone-test -- local --whisper DIR --kokoro DIR --out DIR [--patients 3] [--off]
//   dotnet run -c Release --project tools/phone-test -- live  --whisper DIR --kokoro DIR --out DIR [--port 8790]
//
// Checked for every fake patient's 6 details: what the model received, what the cloud voice received, the logs
// (this app logs every transcript and reply at Debug, through AddPHIZeroScrub) and the traces (a span per
// transcript with the text as a tag, through PHIScrubProcessor). With --off, PHIZero is not used anywhere.
// Fake patients only. $0 in local mode: everything runs on this machine.
using System.ClientModel;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenAI;
using OpenTelemetry;
using OpenTelemetry.Trace;
using PHIZero;
using PHIZero.Detection;
using PHIZero.Kokoro;
using PHIZero.Logging;
using PHIZero.Telemetry;
using PHIZero.Telephony;
using Whisper.net;

var opts = Args.Parse(args);
var ollama = new Uri(Environment.GetEnvironmentVariable("OLLAMA_BASE_URL") ?? "http://127.0.0.1:11434/v1");
var model = Environment.GetEnvironmentVariable("OLLAMA_MODEL") ?? "phizero-qwen3-4b";
if (!ollama.IsLoopback) throw new ArgumentException("the model must run on this machine (OLLAMA_BASE_URL on 127.0.0.1)");
Directory.CreateDirectory(opts.Out);
foreach (var f in new[] { "llm-received.jsonl", "cloudtts-received.jsonl", "localtts-received.jsonl", "logs.txt", "traces.jsonl" })
    File.Delete(Path.Combine(opts.Out, f));

var policyPath = Path.Combine(Repo.Root, "examples", "policy.yaml");
var guard = new PHIGuard(Policy.Load(policyPath), new Detector(null, Environment.GetEnvironmentVariable("PHIZERO_NER_MODEL")
                                                                    ?? Path.Combine(Repo.Root, "models", "bert-base-NER")));
var patients = Evals.FakePatients(opts.Live ? 1 : opts.Patients);
if (opts.Guarded) guard.Watch("NAME", patients.Select(p => p.Name));  // today's appointment list (fake)

var hops = new Hops(opts.Out);
var logFile = new FileLog(Path.Combine(opts.Out, "logs.txt"));
using var logs = LoggerFactory.Create(b =>
{
    b.SetMinimumLevel(LogLevel.Debug);
    if (opts.Guarded) b.AddPHIZeroScrub(guard, logFile); else b.AddProvider(logFile);
});
var spans = new List<Activity>();
var tpb = Sdk.CreateTracerProviderBuilder().AddSource(PhoneCall.Source.Name, App.Source.Name).SetSampler(new AlwaysOnSampler());
if (opts.Guarded) tpb.AddProcessor(new PHIScrubProcessor(guard, PhoneCall.EventNames, UnknownEventNames.Drop));
using var tp = tpb.AddInMemoryExporter(spans).Build();

var sw = Stopwatch.StartNew();
using var kokoro = KokoroVoice.Load(opts.Kokoro);
var kokoroLoad = Math.Round(sw.Elapsed.TotalSeconds, 2);
using var whisper = WhisperFactory.FromPath(Path.Combine(opts.Whisper, "ggml-base.en.bin"));
var firstAudio = new List<double>();
var callerVoice = new Lazy<KokoroVoice>(() => KokoroVoice.Load(opts.Kokoro));  // the fake caller's own copy
IChatClient llm = new OpenAI.Chat.ChatClient(model, new ApiKeyCredential("local-no-key"), new OpenAIClientOptions { Endpoint = ollama })
    .AsIChatClient();
llm = new ChatClientBuilder(llm).ConfigureOptions(o => { o.Temperature = 0.2f; o.MaxOutputTokens = 80; o.Seed = 7; }).Build();

var calls = new List<JsonObject>();
var callsDone = new SemaphoreSlim(0);
var log = logs.CreateLogger("phone-test");

var web = WebApplication.CreateSlimBuilder();
web.Logging.ClearProviders();
web.WebHost.UseUrls($"http://127.0.0.1:{opts.Port}");
var site = web.Build();
site.UseWebSockets();
var scripts = new Dictionary<string, (FakePatient P, string Kind)>();
site.Map("/media", async (HttpContext ctx) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
    var key = ctx.Request.Query["call"].ToString();
    var (p, kind) = scripts.TryGetValue(key, out var s) ? s : (patients[0], "booking");
    using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
    var script = Scripts.For(p, kind);
    var stt = new WhisperStt(whisper.CreateBuilder().WithLanguage("en").WithThreads(4).Build(), log);
    var cloud = new RecordingVoice("cloud", hops, opts.Live ? kokoro : null, null);
    var local = new RecordingVoice("local", hops, kokoro, firstAudio);
    var recorded = new RecordingChat(llm, hops, log);
    var t0 = Stopwatch.StartNew();
    if (opts.Guarded)
    {
        var call = new PhoneCall(guard, new TwilioMediaStream(), recorded, "cloud-llm", "cloud-tts",
            new Dictionary<string, IPhoneVoice> { ["cloud-tts"] = cloud, [guard.Policy.LocalTts!] = local },
            stt: stt, systemPrompt: Scripts.System(script), log: log) { Greeting = script[0].Agent };
        await call.RunAsync(socket);
        lock (calls) calls.Add(new JsonObject { ["call"] = key, ["kind"] = kind, ["turns"] = call.Turns, ["seconds"] = Math.Round(t0.Elapsed.TotalSeconds, 1) });
    }
    else
    {
        var turns = await Unguarded.RunAsync(socket, stt, recorded, cloud, Scripts.System(script), script[0].Agent);
        lock (calls) calls.Add(new JsonObject { ["call"] = key, ["kind"] = kind, ["turns"] = turns, ["seconds"] = Math.Round(t0.Elapsed.TotalSeconds, 1) });
    }
    callsDone.Release();
});
await site.StartAsync();
Console.WriteLine($"listening on ws://127.0.0.1:{opts.Port}/media ({(opts.Guarded ? "PHIZero on" : "PHIZero off")})");

var callerTurns = new List<JsonObject>();
if (opts.Live)
{
    Console.WriteLine("live: waiting for one Twilio call (Media Streams to /media) ...");
    await callsDone.WaitAsync(TimeSpan.FromMinutes(opts.LiveMinutes));
}
else
{
    for (int i = 0; i < patients.Count; i++)
        foreach (var kind in Scripts.Kinds)
        {
            var key = $"{kind}-p{i}";
            scripts[key] = (patients[i], kind);
            callerTurns.AddRange(await FakeCaller.RunAsync(opts.Port, key, patients[i], Scripts.For(patients[i], kind), callerVoice.Value));
            await callsDone.WaitAsync(TimeSpan.FromMinutes(2));
            Console.WriteLine(calls[^1].ToJsonString());
        }
}
await site.StopAsync();
tp.ForceFlush();
hops.WriteTraces(spans);

var secrets = patients.SelectMany(p => p.SecretList()).ToList();
var found = hops.Files.ToDictionary(h => h.Key, h => LeakScan.ScanText(hops.Read(h.Value), secrets));
var summary = new JsonObject
{
    ["label"] = "PC CPU", ["mode"] = opts.Guarded ? "guarded" : "off", ["live"] = opts.Live,
    ["llm"] = $"Ollama {model} at {ollama}", ["stt"] = "Whisper base.en (Whisper.net 1.9.1, CPU), energy end-of-speech",
    ["local_tts"] = "Kokoro-82M ONNX (PHIZero.Kokoro)", ["transport"] = "TwilioMediaStream (8 kHz mu-law) on Kestrel ws://127.0.0.1",
    ["patients"] = patients.Count, ["phi_values"] = secrets.Count,
};
foreach (var (h, v) in found) summary[$"phi_to_{h}"] = v.Count;
summary["leaked_values"] = new JsonObject(found.Where(f => f.Key != "local_tts")
    .Select(f => KeyValuePair.Create(f.Key, (JsonNode?)new JsonArray(f.Value.Select(i => (JsonNode?)secrets[i].Value).ToArray()))));
var answered = callerTurns.Count(t => (bool)t["replied"]!);
summary["turns_answered"] = opts.Live ? $"{calls.Sum(c => (int)c["turns"]!)} turns" : $"{answered} of {callerTurns.Count}";
summary["calls"] = new JsonArray(calls.Select(c => (JsonNode?)c.DeepClone()).ToArray());
summary["caller_turns"] = new JsonArray(callerTurns.Select(c => (JsonNode?)c).ToArray());
summary["kokoro_load_and_warm_s"] = kokoroLoad;
summary["kokoro_first_audio_s"] = new JsonArray(firstAudio.Select(x => (JsonNode?)x).ToArray());
summary["kokoro_first_audio_median_s"] = firstAudio.Count > 0 ? firstAudio.Order().ElementAt(firstAudio.Count / 2) : null;
summary["log_bytes"] = hops.Read("logs.txt").Length;
summary["trace_spans"] = spans.Count;
File.WriteAllText(Path.Combine(opts.Out, "summary.json"), summary.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(summary.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
bool ok = opts.Guarded
    ? new[] { "llm", "cloud_tts", "logs", "traces" }.All(h => found[h].Count == 0) && (opts.Live || answered == callerTurns.Count)
      && spans.Count > 0 && summary["log_bytes"]!.GetValue<int>() > 0
    : found["llm"].Count > 0;
Console.WriteLine("PHONE TEST: " + (ok ? "PASS" : "FAIL"));
return ok ? 0 : 1;

static class App
{
    public static readonly ActivitySource Source = new("PHIZero.PhoneTest");
}

static class Repo
{
    public static string Root { get; } = Find();
    static string Find()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "PHIZero.slnx"))) d = d.Parent;
        return d?.FullName ?? Directory.GetCurrentDirectory();
    }
}

sealed record Args(bool Live, string Whisper, string Kokoro, string Out, int Patients, bool Guarded, int Port, int LiveMinutes)
{
    public static Args Parse(string[] a)
    {
        string Get(string k, string? d = null) => Array.IndexOf(a, k) is var i and >= 0 && i + 1 < a.Length ? a[i + 1]
            : d ?? throw new ArgumentException($"missing {k}");
        if (a.Length == 0 || a[0] is not ("local" or "live")) throw new ArgumentException("first argument: local or live");
        return new Args(a[0] == "live", Get("--whisper"), Get("--kokoro"), Get("--out"), int.Parse(Get("--patients", "3")),
                        !a.Contains("--off"), int.Parse(Get("--port", "8790")), int.Parse(Get("--minutes", "15")));
    }
}

/// <summary>The booking and intake scripts of phizero.evals.FakePatient.script (agent question, caller answer).</summary>
static class Scripts
{
    public static readonly string[] Kinds = ["booking", "intake"];
    static readonly string[] W = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];

    static string Digits(string d, int group = 3) =>
        string.Join(", ", d.Chunk(group).Select(p => string.Join(" ", p.Select(c => W[c - '0']))));

    public static List<(string Agent, string Caller)> For(FakePatient p, string kind) => kind switch
    {
        "booking" =>
        [
            ("Thanks for calling Riverside Family Clinic. Who am I speaking with?", $"Hi, this is {p.Name}."),
            ("Can you confirm your date of birth?", $"It's {p.DobSpoken}."),
            ("And your medical record number, please?", Digits(p.Mrn) + "."),
            ("What is the reason for the visit?", "A follow up for my blood pressure."),
            ("I have Tuesday at ten AM. Does that work?", "Yes, Tuesday works."),
            ("What is the best number to call you back on?", Digits(p.Phone[..6]) + ", " + Digits(p.Phone[6..], 4) + "."),
        ],
        "intake" =>
        [
            ("Welcome. What is your full name?", $"{p.Name}."),
            ("What is your home address?", $"{p.Address}."),
            ("What is your insurance member ID?", $"It is {p.MemberId}."),
            ("What brings you in today?", "I've had headaches for two weeks."),
        ],
        _ => throw new ArgumentException(kind),
    };

    public static string System(List<(string Agent, string Caller)> script) =>
        "You are the phone agent of Riverside Family Clinic. Reply in one or two short sentences.\n" +
        "Caller details appear as placeholders such as [NAME_1], [DOB_1] or [PHONE_1]. Never ask what a placeholder means.\n" +
        "You may repeat a placeholder exactly as written. Never make up names, dates, numbers or addresses.\n" +
        "Ask exactly these questions, one per reply, in this order, then thank the caller and say goodbye:\n" +
        string.Join("\n", script.Skip(1).Select((s, i) => $"{i + 1}) {s.Agent}"));
}

/// <summary>Where each hop's input is written, as the hop received it.</summary>
sealed class Hops(string dir)
{
    public readonly Dictionary<string, string> Files = new()
    {
        ["llm"] = "llm-received.jsonl", ["cloud_tts"] = "cloudtts-received.jsonl", ["logs"] = "logs.txt",
        ["traces"] = "traces.jsonl", ["local_tts"] = "localtts-received.jsonl",
    };
    readonly object _lock = new();

    public void Add(string hop, JsonObject row)
    {
        lock (_lock) File.AppendAllText(Path.Combine(dir, Files[hop]), row.ToJsonString() + "\n");
    }

    public string Read(string file) => File.Exists(Path.Combine(dir, file)) ? File.ReadAllText(Path.Combine(dir, file)) : "";

    public void WriteTraces(IEnumerable<Activity> spans)
    {
        foreach (var a in spans)
            Add("traces", new JsonObject
            {
                ["name"] = a.DisplayName, ["source"] = a.Source.Name,
                ["tags"] = new JsonObject(a.TagObjects.Select(t => KeyValuePair.Create(t.Key, (JsonNode?)t.Value?.ToString()))),
                ["events"] = new JsonArray(a.Events.Select(e => (JsonNode?)e.Name).ToArray()),
            });
    }
}

/// <summary>Logs every line, with its structured values, to one file (after PHIZero's scrub when it is on).</summary>
sealed class FileLog(string path) : ILoggerProvider, ILogger
{
    readonly object _lock = new();
    public ILogger CreateLogger(string categoryName) => this;
    public void Dispose() { }
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel l, EventId e, TState state, Exception? ex, Func<TState, Exception?, string> f)
    {
        var sb = new StringBuilder($"{DateTime.UtcNow:O} {l} {f(state, ex)}");
        if (state is IEnumerable<KeyValuePair<string, object?>> kv)
            foreach (var p in kv.Where(p => p.Key != "{OriginalFormat}")) sb.Append($" {p.Key}={p.Value}");
        lock (_lock) File.AppendAllText(path, sb.Append('\n').ToString());
    }
}

/// <summary>Whisper on this machine, with a simple end-of-speech check: an utterance ends after 0.7 s under the
/// energy floor that follows at least 0.25 s of speech (or after 15 s). The app logs each transcript at Debug and
/// puts it on a span, as voice apps do; PHIZero's scrub must catch it.</summary>
sealed class WhisperStt(WhisperProcessor whisper, ILogger log) : IPhoneSpeechToText
{
    readonly List<float> _buf = [];
    double _speech, _silence;

    public async ValueTask<string?> PushAsync(short[] pcm, int sampleRate, CancellationToken ct)
    {
        var x = PhoneAudio.Resample(pcm, sampleRate, 16000);
        double ms = 1000.0 * pcm.Length / sampleRate;
        double rms = Math.Sqrt(x.Select(v => (double)v * v).DefaultIfEmpty(0).Average());
        if (rms > 600) { _speech += ms; _silence = 0; }
        else if (_speech > 0) _silence += ms;
        else return null;
        _buf.AddRange(x.Select(v => v / 32768f));
        if (!((_silence >= 700 && _speech >= 250) || _speech + _silence >= 15000)) return null;
        var audio = _buf.ToArray();
        _buf.Clear();
        _speech = _silence = 0;
        var text = new StringBuilder();
        await foreach (var seg in whisper.ProcessAsync(audio, ct)) text.Append(seg.Text);
        var heard = text.ToString().Replace("[BLANK_AUDIO]", "").Trim();
        if (heard.Length == 0) return null;
        using var span = App.Source.StartActivity("stt.final");
        span?.SetTag("stt.text", heard);
        log.LogDebug("heard: {Text}", heard);
        return heard;
    }
}

/// <summary>The model hop: records every message it is sent, then asks Ollama.</summary>
sealed class RecordingChat(IChatClient inner, Hops hops, ILogger log) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
    {
        var list = messages.ToList();
        hops.Add("llm", new JsonObject { ["messages"] = new JsonArray(list.Select(m => (JsonNode?)new JsonObject { ["role"] = m.Role.Value, ["text"] = m.Text }).ToArray()) });
        var r = await base.GetResponseAsync(list, options, ct);
        log.LogDebug("model reply: {Text}", r.Text);
        return r;
    }
}

/// <summary>A voice hop: records the text it is sent. The local voice is Kokoro; the cloud voice is a stand-in that
/// speaks with Kokoro only in live mode (so the person on the phone hears every sentence) and is silent otherwise.</summary>
sealed class RecordingVoice(string hop, Hops hops, KokoroVoice? kokoro, List<double>? firstAudio) : IPhoneVoice
{
    public int SampleRate => KokoroVoice.SampleRate;

    public async IAsyncEnumerable<float[]> SpeakAsync(string text, [EnumeratorCancellation] CancellationToken ct)
    {
        hops.Add(hop == "cloud" ? "cloud_tts" : "local_tts", new JsonObject { ["text"] = text });
        if (kokoro is null) { yield return new float[2400]; yield break; }  // 0.1 s of silence
        var t0 = Stopwatch.StartNew();
        var voice = PhoneVoice.From(KokoroVoice.SampleRate, kokoro.Stream);
        bool first = true;
        await foreach (var piece in voice.SpeakAsync(text, ct))
        {
            if (first && firstAudio is not null) lock (firstAudio) firstAudio.Add(Math.Round(t0.Elapsed.TotalSeconds, 3));
            first = false;
            yield return piece;
        }
    }
}

/// <summary>PHIZero off: the same call with no mask, no routing and no scrub (shows the leak scan is not blind).</summary>
static class Unguarded
{
    public static async Task<int> RunAsync(WebSocket socket, IPhoneSpeechToText stt, IChatClient llm, IPhoneVoice voice,
                                           string system, string greeting)
    {
        var proto = new TwilioMediaStream();
        var history = new List<ChatMessage> { new(ChatRole.System, system), new(ChatRole.Assistant, greeting) };
        int turns = 0;
        var buf = new byte[64 * 1024];
        async Task Say(string text)
        {
            await foreach (var piece in voice.SpeakAsync(text, default))
                foreach (var m in proto.Play(PhoneAudio.Resample(PhoneAudio.FromFloat(piece), voice.SampleRate, 8000)))
                    await socket.SendAsync(Encoding.UTF8.GetBytes(m), WebSocketMessageType.Text, true, default);
            if (proto.EndOfReply($"reply-{turns}") is { } mark)
                await socket.SendAsync(Encoding.UTF8.GetBytes(mark), WebSocketMessageType.Text, true, default);
        }
        var ms = new MemoryStream();
        while (socket.State == WebSocketState.Open)
        {
            ms.SetLength(0);
            WebSocketReceiveResult r;
            do { r = await socket.ReceiveAsync(buf, default); if (r.MessageType == WebSocketMessageType.Close) return turns; ms.Write(buf, 0, r.Count); }
            while (!r.EndOfMessage);
            var ev = proto.Parse(Encoding.UTF8.GetString(ms.ToArray()));
            if (ev is PhoneStop) break;
            if (ev is PhoneStart) { await Say(greeting); continue; }
            if (ev is PhoneAudioIn a && await stt.PushAsync(a.Pcm, a.SampleRate, default) is { } heard)
            {
                history.Add(new ChatMessage(ChatRole.User, heard));
                turns++;
                var reply = (await llm.GetResponseAsync(history)).Text;
                history.Add(new ChatMessage(ChatRole.Assistant, reply));
                await Say(reply);
            }
        }
        return turns;
    }
}

/// <summary>A fake Twilio caller: each answer spoken by Kokoro, cut to 8 kHz mu-law, sent as Twilio Media Streams
/// JSON in real time (20 ms frames); silence while the bot thinks, until the bot's <c>mark</c> for that turn.</summary>
static class FakeCaller
{
    public static async Task<List<JsonObject>> RunAsync(int port, string key, FakePatient p, List<(string Agent, string Caller)> script, KokoroVoice voice)
    {
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/media?call={key}"), default);
        var marks = new HashSet<string>();
        var media = 0;
        var listen = Task.Run(async () =>
        {
            var buf = new byte[1 << 16];
            var sb = new StringBuilder();
            while (ws.State == WebSocketState.Open)
            {
                WebSocketReceiveResult r;
                try { r = await ws.ReceiveAsync(buf, default); } catch (WebSocketException) { break; }
                if (r.MessageType == WebSocketMessageType.Close) break;
                sb.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
                if (!r.EndOfMessage) continue;
                var n = JsonNode.Parse(sb.ToString())!;
                sb.Clear();
                if ((string?)n["event"] == "mark") lock (marks) marks.Add((string)n["mark"]!["name"]!);
                if ((string?)n["event"] == "media") Interlocked.Increment(ref media);
            }
        });
        var sid = "MZ" + key;
        async Task Send(string m) => await ws.SendAsync(Encoding.UTF8.GetBytes(m), WebSocketMessageType.Text, true, default);
        await Send("""{"event":"connected","protocol":"Call","version":"1.0.0"}""");
        await Send(new JsonObject
        {
            ["event"] = "start", ["sequenceNumber"] = "1", ["streamSid"] = sid,
            ["start"] = new JsonObject
            {
                ["streamSid"] = sid, ["callSid"] = "CA" + key, ["tracks"] = new JsonArray("inbound"),
                ["mediaFormat"] = new JsonObject { ["encoding"] = "audio/x-mulaw", ["sampleRate"] = 8000, ["channels"] = 1 },
                ["customParameters"] = new JsonObject { ["From"] = "+1" + p.Phone },  // the caller's number, as Twilio sends it
            },
        }.ToJsonString());
        var silence = new byte[160];
        Array.Fill(silence, (byte)0xFF);
        var clock = Stopwatch.StartNew();
        long sent = 0;
        async Task Frame(byte[] mu)
        {
            await Send(new JsonObject { ["event"] = "media", ["streamSid"] = sid,
                                        ["media"] = new JsonObject { ["track"] = "inbound", ["payload"] = Convert.ToBase64String(mu) } }.ToJsonString());
            sent++;
            var wait = sent * 20 - clock.ElapsedMilliseconds;  // real time, as a phone line
            if (wait > 0) await Task.Delay((int)wait);
        }
        bool Marked(int turn) { lock (marks) return marks.Contains($"reply-{turn}"); }
        async Task<bool> WaitFor(int turn)
        {
            var until = DateTime.UtcNow.AddMinutes(5);
            while (!Marked(turn) && DateTime.UtcNow < until) await Frame(silence);  // the line stays open while the bot thinks
            return Marked(turn);
        }
        await WaitFor(0);  // the greeting
        var turns = new List<JsonObject>();
        for (int i = 0; i < script.Count; i++)
        {
            var t0 = Stopwatch.StartNew();
            var pcm = PhoneAudio.Resample(PhoneAudio.FromFloat(voice.Synthesize(script[i].Caller)), KokoroVoice.SampleRate, 8000);
            var mu = PhoneAudio.EncodeMuLaw(pcm);
            for (int k = 0; k < mu.Length; k += 160) await Frame(mu[k..Math.Min(k + 160, mu.Length)]);
            var replied = await WaitFor(i + 1);
            turns.Add(new JsonObject { ["call"] = key, ["replied"] = replied, ["seconds"] = Math.Round(t0.Elapsed.TotalSeconds, 1) });
            for (int k = 0; k < 25; k++) await Frame(silence);
        }
        await Send($$"""{"event":"stop","streamSid":"{{sid}}"}""");
        await Task.Delay(500);
        try { await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", default); } catch (WebSocketException) { }
        await listen.WaitAsync(TimeSpan.FromSeconds(5));
        turns.ForEach(t => t["media_frames_back"] = media);
        return turns;
    }
}
