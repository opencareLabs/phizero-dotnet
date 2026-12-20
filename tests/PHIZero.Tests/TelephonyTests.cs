using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Trace;
using PHIZero.Logging;
using PHIZero.Telemetry;
using PHIZero.Telephony;

namespace PHIZero.Tests;

/// <summary>v0.6: phone adapters for Twilio Media Streams and ACS media streaming, against local stand-ins
/// (a fake provider on a loopback WebSocket, a scripted STT, a worst-case model, recording voices). No real
/// accounts, fake patients only.</summary>
public class TelephonyTests
{
    // ---- audio ----

    [Fact]
    public void MuLawRoundTripAndResample()
    {
        var sine = Enumerable.Range(0, 800).Select(i => (short)(12000 * Math.Sin(2 * Math.PI * 440 * i / 8000.0))).ToArray();
        var back = PhoneAudio.DecodeMuLaw(PhoneAudio.EncodeMuLaw(sine));
        Assert.All(sine.Zip(back), p => Assert.InRange(Math.Abs(p.First - p.Second), 0, Math.Max(16, Math.Abs((int)p.First) / 16)));
        Assert.Equal(0xFF, PhoneAudio.LinearToMuLaw(0));  // G.711 silence
        Assert.Equal(0, PhoneAudio.MuLawToLinear(0xFF));
        Assert.InRange(PhoneAudio.MuLawToLinear(PhoneAudio.LinearToMuLaw(short.MaxValue)), 32000, 32767);
        Assert.InRange(PhoneAudio.MuLawToLinear(PhoneAudio.LinearToMuLaw(short.MinValue)), -32767, -32000);
        Assert.Equal(8000, PhoneAudio.Resample(new short[24000], 24000, 8000).Length);
        Assert.Equal(16000, PhoneAudio.Resample(new short[8000], 8000, 16000).Length);
        Assert.Empty(PhoneAudio.Resample([], 24000, 8000));
        Assert.Equal(PhoneAudio.FromPcm16(PhoneAudio.ToPcm16(sine)), sine);
        Assert.Throws<ArgumentOutOfRangeException>(() => PhoneAudio.Resample(sine, 0, 8000));
    }

    // ---- wire formats ----

    const string FakeAccount = "AC00000000000000000000000000000000";  // not a real account

    static string TwilioStart(string? from, string encoding = "audio/x-mulaw") => new JsonObject
    {
        ["event"] = "start", ["sequenceNumber"] = "1", ["streamSid"] = "MZ0001",
        ["start"] = new JsonObject
        {
            ["accountSid"] = FakeAccount, ["streamSid"] = "MZ0001", ["callSid"] = "CA0001", ["tracks"] = new JsonArray("inbound"),
            ["mediaFormat"] = new JsonObject { ["encoding"] = encoding, ["sampleRate"] = 8000, ["channels"] = 1 },
            ["customParameters"] = from is null ? new JsonObject() : new JsonObject { ["From"] = from },
        },
    }.ToJsonString();

    static string TwilioMedia(short[] pcm8k, string track = "inbound") => new JsonObject
    {
        ["event"] = "media", ["streamSid"] = "MZ0001",
        ["media"] = new JsonObject { ["track"] = track, ["chunk"] = "1", ["timestamp"] = "20", ["payload"] = Convert.ToBase64String(PhoneAudio.EncodeMuLaw(pcm8k)) },
    }.ToJsonString();

    [Fact]
    public void TwilioMessagesParseAndPlay()
    {
        var t = new TwilioMediaStream();
        Assert.Null(t.Parse("""{"event":"connected","protocol":"Call","version":"1.0.0"}"""));
        var start = Assert.IsType<PhoneStart>(t.Parse(TwilioStart("+15553016613")));
        Assert.Equal(("CA0001", "MZ0001", "+15553016613", 8000), (start.CallId, start.StreamId, start.CallerNumber, start.SampleRate));
        Assert.Null(Assert.IsType<PhoneStart>(new TwilioMediaStream().Parse(TwilioStart(null))).CallerNumber);
        var audio = Assert.IsType<PhoneAudioIn>(t.Parse(TwilioMedia(new short[160])));
        Assert.Equal(160, audio.Pcm.Length);
        Assert.Null(t.Parse(TwilioMedia(new short[160], "outbound")));
        Assert.Equal("5", Assert.IsType<PhoneDtmf>(t.Parse("""{"event":"dtmf","streamSid":"MZ0001","dtmf":{"track":"inbound_track","digit":"5"}}""")).Digit);
        Assert.Equal("reply-1", Assert.IsType<PhoneMark>(t.Parse("""{"event":"mark","streamSid":"MZ0001","mark":{"name":"reply-1"}}""")).Name);
        Assert.IsType<PhoneStop>(t.Parse("""{"event":"stop","streamSid":"MZ0001","stop":{"callSid":"CA0001"}}"""));
        Assert.Throws<FormatException>(() => new TwilioMediaStream().Parse(TwilioStart(null, "audio/l16")));
        Assert.Throws<FormatException>(() => t.Parse("[1,2]"));

        var frames = t.Play(new short[400]).Select(f => JsonNode.Parse(f)!).ToList();
        Assert.Equal(3, frames.Count);  // 160 + 160 + 80 samples
        Assert.All(frames, f => Assert.Equal(("media", "MZ0001"), ((string)f["event"]!, (string)f["streamSid"]!)));
        Assert.Equal(160, Convert.FromBase64String((string)frames[0]["media"]!["payload"]!).Length);
        Assert.Equal("clear", (string)JsonNode.Parse(t.StopPlayback()!)!["event"]!);
        Assert.Equal("reply-2", (string)JsonNode.Parse(t.EndOfReply("reply-2")!)!["mark"]!["name"]!);
        Assert.Throws<InvalidOperationException>(() => new TwilioMediaStream().Play(new short[10]).ToList());
    }

    static string AcsAudio(short[] pcm, string rawId = "4:+15553016613", bool silent = false) => new JsonObject
    {
        ["kind"] = "AudioData",
        ["audioData"] = new JsonObject { ["timestamp"] = "2026-12-18T00:00:00Z", ["participantRawID"] = rawId, ["data"] = Convert.ToBase64String(PhoneAudio.ToPcm16(pcm)), ["silent"] = silent },
    }.ToJsonString();

    static string AcsTranscript(string text, string status = "Final", string rawId = "4:+15553016613") => new JsonObject
    {
        ["kind"] = "TranscriptionData",
        ["transcriptionData"] = new JsonObject { ["text"] = text, ["format"] = "display", ["confidence"] = 0.9, ["offset"] = 1, ["duration"] = 2,
                                                 ["participantRawID"] = rawId, ["resultStatus"] = status },
    }.ToJsonString();

    const string AcsMeta = """{"kind":"AudioMetadata","audioMetadata":{"subscriptionId":"sub-1","encoding":"PCM","sampleRate":16000,"channels":1,"length":640}}""";

    [Fact]
    public void AcsMessagesParseAndPlay()
    {
        var a = new AcsMediaStream();
        Assert.Equal(16000, Assert.IsType<PhoneStart>(a.Parse(AcsMeta)).SampleRate);
        var audio = Assert.IsType<PhoneAudioIn>(a.Parse(AcsAudio(new short[320])));
        Assert.Equal((320, 16000, "+15553016613"), (audio.Pcm.Length, audio.SampleRate, audio.CallerNumber));
        Assert.Null(Assert.IsType<PhoneAudioIn>(a.Parse(AcsAudio(new short[320], "8:acs:00000000-0000-0000-0000-000000000000"))).CallerNumber);
        Assert.True(Assert.IsType<PhoneAudioIn>(a.Parse(AcsAudio(new short[320], silent: true))).Silent);
        Assert.Equal("7", Assert.IsType<PhoneDtmf>(a.Parse("""{"kind":"DtmfData","dtmfData":{"data":"7"}}""")).Digit);
        var tr = Assert.IsType<PhoneTranscript>(a.Parse(AcsTranscript("This is Marisol Quentaro.")));
        Assert.True(tr.Final);
        Assert.False(Assert.IsType<PhoneTranscript>(a.Parse(AcsTranscript("This is", "Intermediate"))).Final);
        Assert.Null(a.Parse("""{"kind":"TranscriptionMetadata","transcriptionMetadata":{"locale":"en-US"}}"""));
        Assert.Throws<FormatException>(() => new AcsMediaStream().Parse("""{"kind":"AudioMetadata","audioMetadata":{"encoding":"OPUS"}}"""));
        Assert.Equal(24000, Assert.IsType<PhoneStart>(new AcsMediaStream().Parse(AcsMeta.Replace("16000", "24000"))).SampleRate);

        var frames = a.Play(new short[700]).Select(f => JsonNode.Parse(f)!).ToList();
        Assert.Equal(3, frames.Count);  // 320 + 320 + 60 samples at 16 kHz
        Assert.Equal(640, Convert.FromBase64String((string)frames[0]["audioData"]!["data"]!).Length);
        Assert.Equal("StopAudio", (string)JsonNode.Parse(a.StopPlayback()!)!["kind"]!);
        Assert.Null(a.EndOfReply("x"));
        Assert.Equal("+15553016613", AcsMediaStream.CallerNumber("4:+15553016613"));
        Assert.Null(AcsMediaStream.CallerNumber("8:acs:abc"));
        Assert.Null(AcsMediaStream.CallerNumber(null));
    }

    // ---- stand-ins ----

    /// <summary>A loopback WebSocket pair: the fake provider on one end, PhoneCall on the other.</summary>
    static async Task<(WebSocket Provider, WebSocket App, IDisposable Cleanup)> SocketPair()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var connect = new TcpClient();
        var accept = listener.AcceptTcpClientAsync();
        await connect.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        var server = await accept;
        listener.Stop();
        var provider = WebSocket.CreateFromStream(connect.GetStream(), isServer: false, subProtocol: null, keepAliveInterval: TimeSpan.Zero);
        var app = WebSocket.CreateFromStream(server.GetStream(), isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.Zero);
        return (provider, app, new Both(connect, server));
    }

    sealed class Both(IDisposable a, IDisposable b) : IDisposable { public void Dispose() { a.Dispose(); b.Dispose(); } }

    /// <summary>Speech to text stand-in: after every <c>Frames</c> audio frames, the next scripted line.</summary>
    sealed class ScriptedStt(IReadOnlyList<string> lines, int frames) : IPhoneSpeechToText
    {
        int _n, _line;
        public ValueTask<string?> PushAsync(short[] pcm, int sampleRate, CancellationToken ct)
        {
            Assert.True(pcm.Length > 0 && sampleRate > 0);
            return ++_n % frames == 0 && _line < lines.Count ? ValueTask.FromResult<string?>(lines[_line++]) : ValueTask.FromResult<string?>(null);
        }
    }

    /// <summary>The cloud model stand-in, worst case: it repeats every token it got, and says the caller's
    /// real first name, which it should not know. Records every message it receives.</summary>
    sealed class WorstCaseModel(IReadOnlyList<string> questions, string firstName) : IChatClient
    {
        public readonly List<string> Received = [];
        int _turn;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
        {
            var list = messages.ToList();
            Received.AddRange(list.Select(m => m.Text));
            var tokens = Vault.Token.Matches(list[^1].Text).Select(m => m.Value).Distinct();
            var q = questions[Math.Min(++_turn, questions.Count - 1)];
            var reply = string.Join(" ", tokens.Select(t => $"I have {t} on file.")) + $" Thanks {firstName}. {q}";
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply.Trim())));
        }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken ct = default) { await Task.Yield(); yield break; }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    /// <summary>A voice stand-in: records the text and returns 50 ms of tone per word, at 24 kHz like Kokoro.</summary>
    sealed class RecordingVoice : IPhoneVoice
    {
        public readonly List<string> Said = [];
        public int SampleRate => 24000;
        public async IAsyncEnumerable<float[]> SpeakAsync(string text, [EnumeratorCancellation] CancellationToken ct)
        {
            lock (Said) Said.Add(text);
            await Task.Yield();
            foreach (var _ in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                yield return Enumerable.Range(0, 1200).Select(i => (float)(0.3 * Math.Sin(i / 5.0))).ToArray();
        }
    }

    sealed class ListLogger(List<string> lines) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel l, EventId e, TState state, Exception? ex, Func<TState, Exception?, string> f)
        {
            lock (lines)
            {
                lines.Add(f(state, ex));
                if (state is IEnumerable<KeyValuePair<string, object?>> kv)
                    lines.AddRange(kv.Where(p => p.Key != "{OriginalFormat}").Select(p => $"{p.Key}={p.Value}"));
            }
        }
    }

    static readonly string[] Questions =
    [
        "Thanks for calling Riverside Family Clinic. Who am I speaking with?",
        "And your date of birth?",
        "And your medical record number, please?",
        "What is the best number to call you back on?",
        "What is your home address?",
        "And your insurance member ID?",
        "You are all set. See you Tuesday.",
    ];

    static string[] CallerLines(FakePatient p) =>
    [
        $"Hi, this is {p.Name}.",
        $"It's {p.DobSpoken}.",
        $"It's {string.Join(" ", p.Mrn.ToCharArray())}.",
        $"{p.Phone[..3]} {p.Phone[3..6]} {p.Phone[6..]}.",
        $"{p.Address}.",
        $"It's {p.MemberId}.",
    ];

    sealed record CallResult(List<string> Llm, List<string> Cloud, List<string> Local, List<string> Logs, string Traces,
                             List<string> Sent, PhoneCall Call);

    /// <summary>One whole call: the fake provider sends the start, caller audio (or ACS transcripts), then stop.</summary>
    static async Task<CallResult> RunCall(FakePatient p, bool acs, bool acsTranscription = false)
    {
        var guard = TestPaths.Guard();
        var logs = new List<string>();
        using var lf = LoggerFactory.Create(b => b.AddPHIZeroScrub(guard, new ListLogger(logs)));
        var exported = new List<Activity>();
        using var tp = Sdk.CreateTracerProviderBuilder().AddSource(PhoneCall.Source.Name).SetSampler(new AlwaysOnSampler())
            .AddProcessor(new PHIScrubProcessor(guard, PhoneCall.EventNames, UnknownEventNames.Drop)).AddInMemoryExporter(exported).Build();
        var model = new WorstCaseModel(Questions, p.First);
        var (cloud, local) = (new RecordingVoice(), new RecordingVoice());
        var lines = CallerLines(p);
        const int framesPerLine = 5;
        IPhoneProtocol protocol = acs ? new AcsMediaStream() : new TwilioMediaStream();
        var call = new PhoneCall(guard, protocol, model, "cloud-llm", "cloud-tts",
            new Dictionary<string, IPhoneVoice> { ["cloud-tts"] = cloud, ["local-piper"] = local },
            stt: acsTranscription ? null : new ScriptedStt(lines, framesPerLine), callId: acs ? "acs-call-" + p.First : null,
            log: lf.CreateLogger("phone")) { Greeting = Questions[0], EndSessionOnStop = false };

        var (provider, app, cleanup) = await SocketPair();
        using (cleanup)
        {
            var run = call.RunAsync(app);
            var sent = new List<string>();
            var reader = Task.Run(async () =>
            {
                var buf = new byte[1 << 16];
                var sb = new StringBuilder();
                while (provider.State is WebSocketState.Open or WebSocketState.CloseSent)
                {
                    WebSocketReceiveResult r;
                    try { r = await provider.ReceiveAsync(buf, CancellationToken.None); }
                    catch (WebSocketException) { break; }
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    sb.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
                    if (r.EndOfMessage) { lock (sent) sent.Add(sb.ToString()); sb.Clear(); }
                }
            });
            async Task Send(string m) => await provider.SendAsync(Encoding.UTF8.GetBytes(m), WebSocketMessageType.Text, true, CancellationToken.None);
            var number = "+1" + p.Phone;
            if (acs)
            {
                await Send(AcsMeta);
                foreach (var line in lines)
                    if (acsTranscription)
                    {
                        await Send(AcsTranscript(line[..Math.Min(6, line.Length)], "Intermediate", "4:" + number));
                        await Send(AcsTranscript(line, "Final", "4:" + number));
                    }
                    else
                        for (int i = 0; i < framesPerLine; i++) await Send(AcsAudio(new short[320].Select((_, k) => (short)(3000 * Math.Sin(k / 3.0))).ToArray(), "4:" + number));
                await provider.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
            }
            else
            {
                await Send("""{"event":"connected","protocol":"Call","version":"1.0.0"}""");
                await Send(TwilioStart(number));
                foreach (var _ in lines)
                    for (int i = 0; i < framesPerLine; i++) await Send(TwilioMedia(new short[160].Select((_, k) => (short)(3000 * Math.Sin(k / 3.0))).ToArray()));
                await Send("""{"event":"stop","streamSid":"MZ0001","stop":{"callSid":"CA0001"}}""");
            }
            await run.WaitAsync(TimeSpan.FromSeconds(60));
            if (app.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await app.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
            await reader.WaitAsync(TimeSpan.FromSeconds(10));
            tp.ForceFlush();
            var traces = string.Join("\n", exported.SelectMany(a => new[] { a.DisplayName }
                .Concat(a.TagObjects.Select(t => $"{t.Key}={t.Value}"))
                .Concat(a.Events.Select(e => e.Name))
                .Concat(a.Events.SelectMany(e => e.Tags).Select(t => $"{t.Key}={t.Value}"))));
            Assert.All(exported.SelectMany(a => a.Events), e => Assert.Contains(e.Name, PhoneCall.EventNames));
            return new CallResult(model.Received, cloud.Said, local.Said, logs, traces, sent, call);
        }
    }

    static void AssertNoLeak(IReadOnlyList<CallResult> calls, IReadOnlyList<FakePatient> patients)
    {
        var secrets = patients.SelectMany(p => p.SecretList()).ToList();
        Assert.Equal(18, secrets.Count);
        var hops = new Dictionary<string, string>
        {
            ["llm"] = string.Join("\n", calls.SelectMany(c => c.Llm)),
            ["cloud voice"] = string.Join("\n", calls.SelectMany(c => c.Cloud)),
            ["logs"] = string.Join("\n", calls.SelectMany(c => c.Logs)),
            ["traces"] = string.Join("\n", calls.Select(c => c.Traces)),
        };
        foreach (var (hop, text) in hops)
            Assert.True(LeakScan.ScanText(text, secrets).Count == 0, $"{hop}: {string.Join(",", LeakScan.ScanText(text, secrets))}\n{text}");
        // the caller still hears all 18, from the local voice
        Assert.Equal(18, LeakScan.ScanText(string.Join("\n", calls.SelectMany(c => c.Local)), secrets).Count);
        // the caller's number from the call metadata is nowhere but the local voice
        foreach (var p in patients)
            foreach (var (_, text) in hops)
                Assert.DoesNotContain(p.Phone[6..], text);
        Assert.DoesNotContain(FakeAccount, string.Join("\n", hops.Values));
        Assert.All(calls, c => Assert.Equal(6, c.Call.Turns));
        // each hop was really used (an empty hop would pass the leak check)
        Assert.All(calls, c => Assert.Contains("[NAME_1]", string.Join("\n", c.Llm)));
        Assert.All(calls, c => Assert.Contains(c.Logs, l => l.Contains("tokens to the model")));
        Assert.All(calls, c => Assert.Contains("tts.routed", c.Traces));
        Assert.All(calls, c => Assert.NotEmpty(c.Cloud));
    }

    [Fact]
    public async Task TwilioCallZeroOf18ReachTheModelCloudVoiceLogsAndTraces()
    {
        var patients = Evals.FakePatients(3);
        var calls = new List<CallResult>();
        foreach (var p in patients) calls.Add(await RunCall(p, acs: false));
        AssertNoLeak(calls, patients);
        var media = calls[0].Sent.Select(s => JsonNode.Parse(s)!).Where(n => (string?)n["event"] == "media").ToList();
        Assert.NotEmpty(media);
        Assert.All(media, n => Assert.Equal("MZ0001", (string)n["streamSid"]!));
        Assert.All(media, n => Assert.InRange(Convert.FromBase64String((string)n["media"]!["payload"]!).Length, 1, 160));
        Assert.Contains(calls[0].Sent, s => s.Contains("\"mark\"") && s.Contains("reply-6"));
        Assert.Contains(calls[0].Cloud, s => s.Contains("Who am I speaking with?"));  // the greeting, clean, on the cloud voice
    }

    [Fact]
    public async Task AcsCallWithLocalSttZeroOf18()
    {
        var patients = Evals.FakePatients(3);
        var calls = new List<CallResult>();
        foreach (var p in patients) calls.Add(await RunCall(p, acs: true));
        AssertNoLeak(calls, patients);
        var audio = calls[0].Sent.Select(s => JsonNode.Parse(s)!).Where(n => (string?)n["kind"] == "AudioData").ToList();
        Assert.NotEmpty(audio);
        Assert.All(audio, n => Assert.InRange(Convert.FromBase64String((string)n["audioData"]!["data"]!).Length, 2, 640));
    }

    [Fact]
    public async Task AcsCallWithAcsTranscriptionZeroOf18()
    {
        var patients = Evals.FakePatients(3);
        var calls = new List<CallResult>();
        foreach (var p in patients) calls.Add(await RunCall(p, acs: true, acsTranscription: true));
        AssertNoLeak(calls, patients);  // intermediate results are not sent to the model
    }

    [Fact]
    public async Task KeypadDigitsAreATurnAndAreMasked()
    {
        var guard = TestPaths.Guard();
        var model = new WorstCaseModel(["Please key in your record number and press hash.", "Thanks."], "Marisol");
        var voice = new RecordingVoice();
        var call = new PhoneCall(guard, new TwilioMediaStream(), model, "cloud-llm", "cloud-tts",
            new Dictionary<string, IPhoneVoice> { ["cloud-tts"] = voice, ["local-piper"] = voice }) { Greeting = "Please key in your record number and press hash." };
        var (provider, app, cleanup) = await SocketPair();
        using (cleanup)
        {
            var run = call.RunAsync(app);
            var drain = Task.Run(async () => { var b = new byte[1 << 16]; try { while (true) { var r = await provider.ReceiveAsync(b, CancellationToken.None); if (r.MessageType == WebSocketMessageType.Close) break; } } catch (WebSocketException) { } });
            async Task Send(string m) => await provider.SendAsync(Encoding.UTF8.GetBytes(m), WebSocketMessageType.Text, true, CancellationToken.None);
            await Send(TwilioStart(null));
            await Send("not json at all");                     // malformed messages are skipped, the call goes on
            await Send("""{"event":"dtmf","dtmf":[1]}""");
            foreach (var d in "01815908#")
                await Send("{\"event\":\"dtmf\",\"streamSid\":\"MZ0001\",\"dtmf\":{\"track\":\"inbound_track\",\"digit\":\"" + d + "\"}}");
            await Send("""{"event":"stop","streamSid":"MZ0001"}""");
            await run.WaitAsync(TimeSpan.FromSeconds(30));
            await app.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
            await drain.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Equal(1, call.Turns);
        var sent = string.Join("\n", model.Received);
        Assert.Empty(LeakScan.ScanText(sent, [new("01815908", "MRN")]));
        Assert.Matches(new Regex(@"\[(MRN|ID_NUMBER|PHONE)_1\]"), sent);
    }

    [Fact]
    public async Task HangUpWithoutCloseMessageEndsTheCall()
    {
        // Twilio can drop the socket when the caller hangs up, with no close message: the call must end cleanly
        var guard = TestPaths.Guard();
        var voice = new RecordingVoice();
        var call = new PhoneCall(guard, new TwilioMediaStream(), new WorstCaseModel(["Hello."], "Marisol"), "cloud-llm", "cloud-tts",
            new Dictionary<string, IPhoneVoice> { ["cloud-tts"] = voice, ["local-piper"] = voice });
        var (provider, app, cleanup) = await SocketPair();
        using (cleanup)
        {
            var run = call.RunAsync(app);
            await provider.SendAsync(Encoding.UTF8.GetBytes(TwilioStart(null)), WebSocketMessageType.Text, true, CancellationToken.None);
            provider.Abort();  // the TCP connection closes with no WebSocket close frame
            await run.WaitAsync(TimeSpan.FromSeconds(30));
        }
        Assert.Equal(0, call.Turns);
    }

    [Fact]
    public void ConstructorChecksVoices()
    {
        var guard = TestPaths.Guard();
        var v = new RecordingVoice();
        var ex = Assert.Throws<ArgumentException>(() => new PhoneCall(guard, new TwilioMediaStream(), new WorstCaseModel(["x"], "x"), "cloud-llm", "cloud-tts",
            new Dictionary<string, IPhoneVoice> { ["cloud-tts"] = v }));
        Assert.Contains("local-piper", ex.Message);
    }
}
