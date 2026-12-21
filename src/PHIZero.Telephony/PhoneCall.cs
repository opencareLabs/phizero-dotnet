using System.Diagnostics;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PHIZero.AI;

namespace PHIZero.Telephony;

/// <summary>Speech to text for the caller's audio. Runs on this machine or on an engine the policy allows PHI.</summary>
public interface IPhoneSpeechToText
{
    /// <summary>Takes the next piece of caller audio; returns a finished utterance when one ends, else null.</summary>
    ValueTask<string?> PushAsync(short[] pcm, int sampleRate, CancellationToken ct);
}

/// <summary>A voice the call can speak with. The engine name must be one in the policy.</summary>
public interface IPhoneVoice
{
    int SampleRate { get; }
    /// <summary>Audio pieces (float, -1..1) as they are ready; the first can play while the rest render.</summary>
    IAsyncEnumerable<float[]> SpeakAsync(string text, CancellationToken ct);
}

/// <summary>Wrap a local voice such as PHIZero.Kokoro's <c>KokoroVoice.Stream</c>:
/// <c>PhoneVoice.From(KokoroVoice.SampleRate, voice.Stream)</c>.</summary>
public sealed class PhoneVoice(int sampleRate, Func<string, IEnumerable<float[]>> stream) : IPhoneVoice
{
    public int SampleRate => sampleRate;

    public static PhoneVoice From(int sampleRate, Func<string, IEnumerable<float[]>> stream) => new(sampleRate, stream);

    public async IAsyncEnumerable<float[]> SpeakAsync(string text, [EnumeratorCancellation] CancellationToken ct)
    {
        // the voice renders on a worker thread so the socket loop is not held up
        var it = await Task.Run(() => stream(text).GetEnumerator(), ct).ConfigureAwait(false);
        try
        {
            while (await Task.Run(it.MoveNext, ct).ConfigureAwait(false)) yield return it.Current;
        }
        finally { it.Dispose(); }
    }
}

/// <summary>
/// One phone call through PHIZero, over the provider's media WebSocket (Twilio Media Streams or ACS
/// media streaming):
/// <list type="number">
/// <item>The caller's number from the call metadata goes into the call's vault (label PHONE), so it is
/// masked if the caller or the model says it, and it is never logged or put on a trace.</item>
/// <item>Caller audio goes to your speech to text (<see cref="IPhoneSpeechToText"/>), or ACS's own
/// transcription is used; each finished utterance, and keypad digits ended with #, is masked with the
/// agent's last question as context and sent to the LLM through <see cref="PHIZeroChatClient"/>, which runs
/// the final check before the model call.</item>
/// <item>The model's reply (with tokens) is cut into sentences by <see cref="TtsStream"/>: a sentence with PHI
/// is spoken by the local voice the policy names, a clean one by the cloud voice; the audio is resampled to
/// the line's rate and sent back as the provider's media messages.</item>
/// </list>
/// Logs carry counts and labels only; the trace has one span per turn with the allow-listed event names
/// <c>phone.turn</c>, <c>tts.routed</c> and <c>tts.cloud</c>. Use them with <c>PHIScrubProcessor</c> and
/// <c>AddPHIZeroScrub</c> so anything else you log is scrubbed too.
/// </summary>
public sealed class PhoneCall
{
    public static readonly ActivitySource Source = new("PHIZero.Telephony");

    /// <summary>The span event names this class writes; pass them to PHIScrubProcessor's allow-list.</summary>
    public static readonly IReadOnlyList<string> EventNames = ["phone.turn", "tts.routed", "tts.cloud"];

    readonly PHIGuard _guard;
    readonly IPhoneProtocol _protocol;
    readonly IPhoneSpeechToText? _stt;
    readonly IChatClient _llm;
    readonly string _cloudTts;
    readonly IReadOnlyDictionary<string, IPhoneVoice> _voices;
    readonly ILogger _log;
    readonly List<ChatMessage> _history = [];
    readonly StringBuilder _digits = new();
    PHISession? _session;
    string? _caller;
    string _callId;
    int _turns;

    /// <param name="llm">The model client (not yet wrapped; PhoneCall wraps it with PHIZeroChatClient for <paramref name="llmEngine"/>).</param>
    /// <param name="voices">Engine name -> voice, for the cloud voice and the local one the policy names in local_tts.</param>
    /// <param name="callId">The call id when the provider does not send one on the stream (ACS: the
    /// call connection id from Call Automation). Twilio's callSid is used when this is null.</param>
    /// <param name="systemPrompt">Kept as the first message; it is masked like the rest.</param>
    public PhoneCall(PHIGuard guard, IPhoneProtocol protocol, IChatClient llm, string llmEngine, string cloudTtsEngine,
                     IReadOnlyDictionary<string, IPhoneVoice> voices, IPhoneSpeechToText? stt = null, string? callId = null,
                     string? systemPrompt = null, ILogger? log = null)
    {
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        _protocol = protocol ?? throw new ArgumentNullException(nameof(protocol));
        _llm = new PHIZeroChatClient(llm ?? throw new ArgumentNullException(nameof(llm)), guard, llmEngine, _ => _callId!) { Unmask = false };
        _cloudTts = cloudTtsEngine;
        _voices = voices;
        _stt = stt;
        _callId = callId ?? "";
        _log = log ?? NullLogger.Instance;
        var local = guard.Policy.LocalTts;
        foreach (var name in new[] { cloudTtsEngine, local })
            if (name is not null && !voices.ContainsKey(name))
                throw new ArgumentException($"no voice for engine '{name}'", nameof(voices));
        if (systemPrompt is not null) _history.Add(new ChatMessage(ChatRole.System, systemPrompt));
    }

    /// <summary>End the PHIZero session (and its vault) when the stream stops. Default: on.</summary>
    public bool EndSessionOnStop { get; init; } = true;

    /// <summary>Said when the stream starts (by the cloud voice when it holds no PHI), and used as the context of
    /// the caller's first answer ("Who am I speaking with?").</summary>
    public string? Greeting { get; init; }

    /// <summary>Number of caller turns sent to the model.</summary>
    public int Turns => _turns;

    /// <summary>Run the call until the provider stops the stream or closes the socket.</summary>
    public async Task RunAsync(WebSocket socket, CancellationToken ct = default)
    {
        var buf = new byte[64 * 1024];
        var msg = new MemoryStream();
        try
        {
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                msg.SetLength(0);
                WebSocketReceiveResult r;
                do
                {
                    r = await socket.ReceiveAsync(buf, ct).ConfigureAwait(false);
                    if (r.MessageType == WebSocketMessageType.Close) return;
                    msg.Write(buf, 0, r.Count);
                    if (msg.Length > 4 * 1024 * 1024) throw new InvalidDataException("phone message over 4 MiB");
                } while (!r.EndOfMessage);
                if (r.MessageType != WebSocketMessageType.Text) continue;
                PhoneEvent? ev;
                try { ev = _protocol.Parse(Encoding.UTF8.GetString(msg.GetBuffer(), 0, (int)msg.Length)); }
                catch (FormatException)
                {
                    _log.LogWarning("phone message skipped: not in the provider's format");  // no content: it may hold PHI
                    continue;
                }
                if (ev is PhoneStop) break;
                if (ev is not null) await HandleAsync(ev, socket, ct).ConfigureAwait(false);
            }
        }
        catch (WebSocketException e) when (e.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely)
        {
            // a hang-up: Twilio can drop the socket without a close message; the call simply ended
            _log.LogInformation("phone line closed without a close message");
        }
        finally
        {
            _log.LogInformation("phone call ended after {Turns} turns", _turns);
            if (EndSessionOnStop && _session is not null) _guard.EndSession(_session.Id);
        }
    }

    PHISession Session()
    {
        if (_session is not null) return _session;
        if (string.IsNullOrEmpty(_callId)) _callId = "call-" + Guid.NewGuid().ToString("N");
        return _session = _guard.Session(_callId);
    }

    void NoteCaller(string? number)
    {
        if (string.IsNullOrWhiteSpace(number) || number == _caller) return;
        _caller = number;
        Session().Remember("PHONE", number);
        // the digits alone too ("+1 555 301 6613" is said as "555 301 6613")
        var d = new string(number.Where(char.IsAsciiDigit).ToArray());
        if (d.Length == 11 && d[0] == '1') Session().Remember("PHONE", d[1..]);
    }

    async Task HandleAsync(PhoneEvent ev, WebSocket socket, CancellationToken ct)
    {
        switch (ev)
        {
            case PhoneStart s:
                if (string.IsNullOrEmpty(_callId) && s.CallId is { Length: > 0 } id) _callId = id;
                NoteCaller(s.CallerNumber);
                Session();
                _log.LogInformation("phone call started, {Rate} Hz", s.SampleRate);
                if (Greeting is { Length: > 0 } hello)
                {
                    Session().NoteAgentTurn(hello);
                    _history.Add(new ChatMessage(ChatRole.Assistant, hello));
                    await SpeakReplyAsync(hello, socket, null, ct).ConfigureAwait(false);
                }
                break;
            case PhoneAudioIn a:
                if (a.CallerNumber is not null && a.CallerNumber != _caller) NoteCaller(a.CallerNumber);
                if (_stt is null || a.Silent && a.Pcm.All(x => x == 0)) break;
                if (await _stt.PushAsync(a.Pcm, a.SampleRate, ct).ConfigureAwait(false) is { Length: > 0 } heard)
                    await TurnAsync(heard, socket, ct).ConfigureAwait(false);
                break;
            case PhoneTranscript t when t.Final && t.Text.Trim().Length > 0:
                NoteCaller(t.CallerNumber);
                await TurnAsync(t.Text, socket, ct).ConfigureAwait(false);
                break;
            case PhoneDtmf d:
                if (d.Digit == "#")
                {
                    var keyed = _digits.ToString();
                    _digits.Clear();
                    // v0.8 (N5): the keypad tag the shared `keypad` rule masks in any turn, as LiveKit sends it
                    if (keyed.Length > 0) await TurnAsync($"<dtmf_inputs>{string.Join(" ", keyed.ToCharArray())}</dtmf_inputs>", socket, ct).ConfigureAwait(false);
                }
                else if (_digits.Length < 64) _digits.Append(d.Digit);
                break;
        }
    }

    /// <summary>One caller turn: mask, ask the model, speak the reply.</summary>
    internal async Task TurnAsync(string heard, WebSocket socket, CancellationToken ct)
    {
        var s = Session();
        using var span = Source.StartActivity("phone.turn");
        var masked = s.Mask(heard, s.LastAgentTurn);
        // logs and traces get the text the model gets, never the raw speech-to-text output
        span?.SetTag("stt.text", masked);
        _log.LogDebug("heard: {Text}", masked);
        _history.Add(new ChatMessage(ChatRole.User, masked));
        span?.AddEvent(new ActivityEvent("phone.turn"));
        _turns++;
        var resp = await _llm.GetResponseAsync(_history, cancellationToken: ct).ConfigureAwait(false);
        var reply = resp.AdditionalProperties?[PHIZeroChatClient.MaskedTextKey] as string ?? resp.Text;
        _history.Add(new ChatMessage(ChatRole.Assistant, reply));
        _log.LogInformation("turn {Turn}: {Tokens} tokens to the model", _turns, Vault.Token.Matches(masked).Count);
        await SpeakReplyAsync(reply, socket, span, ct).ConfigureAwait(false);
    }

    async Task SpeakReplyAsync(string reply, WebSocket socket, Activity? span, CancellationToken ct)
    {
        var stream = Session().TtsStream(_cloudTts);
        foreach (var route in stream.Push(reply).Concat(stream.End()))
        {
            if (route.Text.Trim().Length == 0) continue;
            span?.AddEvent(new ActivityEvent(route.Engine == _cloudTts ? "tts.cloud" : "tts.routed"));
            await SpeakAsync(route, socket, ct).ConfigureAwait(false);
        }
        if (_protocol.EndOfReply($"reply-{_turns}") is { } mark) await SendAsync(socket, mark, ct).ConfigureAwait(false);
    }

    async Task SpeakAsync(TtsRoute route, WebSocket socket, CancellationToken ct)
    {
        if (!_voices.TryGetValue(route.Engine, out var voice))
            throw new PHIBlockedException("tts", route.Labels, $"no voice for engine '{route.Engine}'");
        await foreach (var piece in voice.SpeakAsync(route.Text, ct).ConfigureAwait(false))
        {
            var pcm = PhoneAudio.Resample(PhoneAudio.FromFloat(piece), voice.SampleRate, _protocol.OutputSampleRate);
            foreach (var m in _protocol.Play(pcm)) await SendAsync(socket, m, ct).ConfigureAwait(false);
        }
    }

    static Task SendAsync(WebSocket socket, string json, CancellationToken ct) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);
}
