using System.Text.Json;
using System.Text.Json.Nodes;

namespace PHIZero.Telephony;

/// <summary>Something that happened on the phone stream, in one shape for both providers.</summary>
public abstract record PhoneEvent;

/// <summary>The stream started. <paramref name="CallerNumber"/> is PHI: PHIZero keeps it in the call's vault,
/// so it is masked wherever it shows up later, and it is never logged.</summary>
public sealed record PhoneStart(string? CallId, string? StreamId, string? CallerNumber, int SampleRate) : PhoneEvent;

/// <summary>Caller audio, as 16-bit samples at <paramref name="SampleRate"/>. ACS names the speaker
/// (<paramref name="CallerNumber"/>, PHI) on each frame.</summary>
public sealed record PhoneAudioIn(short[] Pcm, int SampleRate, bool Silent, string? CallerNumber = null) : PhoneEvent;

/// <summary>A key the caller pressed.</summary>
public sealed record PhoneDtmf(string Digit) : PhoneEvent;

/// <summary>Text the provider's own speech to text heard (ACS real-time transcription).</summary>
public sealed record PhoneTranscript(string Text, bool Final, string? CallerNumber) : PhoneEvent;

/// <summary>A mark the app sent earlier was reached in playback (Twilio).</summary>
public sealed record PhoneMark(string Name) : PhoneEvent;

/// <summary>The stream ended.</summary>
public sealed record PhoneStop : PhoneEvent;

/// <summary>The wire format of one provider's media WebSocket.</summary>
public interface IPhoneProtocol
{
    /// <summary>The rate of the audio this side sends back.</summary>
    int OutputSampleRate { get; }

    /// <summary>One JSON message from the provider, or null for one PHIZero does not use.</summary>
    PhoneEvent? Parse(string json);

    /// <summary>JSON messages that play <paramref name="pcm"/> (at <see cref="OutputSampleRate"/>) to the caller.</summary>
    IEnumerable<string> Play(short[] pcm);

    /// <summary>A message sent after a reply's audio (a Twilio mark), or null.</summary>
    string? EndOfReply(string name);

    /// <summary>A message that stops audio already sent (barge-in), or null.</summary>
    string? StopPlayback();
}

/// <summary>
/// Twilio Media Streams (bidirectional, <c>&lt;Connect&gt;&lt;Stream&gt;</c>): 8 kHz mu-law, base64, in JSON
/// <c>connected</c>, <c>start</c>, <c>media</c>, <c>dtmf</c>, <c>mark</c> and <c>stop</c> events.
/// Twilio does not send the caller's number on the stream; pass it as a custom parameter
/// (<c>&lt;Parameter name="From" value="{{From}}"/&gt;</c>) and PHIZero reads it from <c>start.customParameters</c>.
/// The account id in <c>start</c> is never read or logged.
/// </summary>
public sealed class TwilioMediaStream : IPhoneProtocol
{
    public const int SampleRate = 8000;
    const int FrameSamples = 160;  // 20 ms
    string? _streamSid;

    public int OutputSampleRate => SampleRate;

    public PhoneEvent? Parse(string json) => PhoneJson.Guard(() => ParseCore(PhoneJson.Object(json, "Twilio")));

    PhoneEvent? ParseCore(JsonObject o)
    {
        switch (Str(o["event"]))
        {
            case "start":
                var st = o["start"] as JsonObject;
                _streamSid = Str(st?["streamSid"]) ?? Str(o["streamSid"]);
                var custom = st?["customParameters"] as JsonObject;
                var from = custom?.FirstOrDefault(kv => kv.Key.Equals("from", StringComparison.OrdinalIgnoreCase)
                                                          || kv.Key.Equals("caller", StringComparison.OrdinalIgnoreCase)).Value;
                var fmt = st?["mediaFormat"] as JsonObject;
                var enc = Str(fmt?["encoding"]);
                if (enc is not null && enc != "audio/x-mulaw")
                    throw new FormatException($"Twilio stream encoding {enc} is not audio/x-mulaw");
                return new PhoneStart(Str(st?["callSid"]), _streamSid, Str(from), SampleRate);
            case "media":
                var m = o["media"] as JsonObject;
                if (Str(m?["track"]) is { } track && track != "inbound") return null;  // our own audio echoed back
                var payload = Str(m?["payload"]) ?? "";
                return new PhoneAudioIn(PhoneAudio.DecodeMuLaw(Convert.FromBase64String(payload)), SampleRate, false);
            case "dtmf":
                return Str((o["dtmf"] as JsonObject)?["digit"]) is { Length: > 0 } d ? new PhoneDtmf(d) : null;
            case "mark":
                return new PhoneMark(Str((o["mark"] as JsonObject)?["name"]) ?? "");
            case "stop":
                return new PhoneStop();
            default:
                return null;  // "connected" and anything newer
        }
    }

    public IEnumerable<string> Play(short[] pcm)
    {
        var sid = _streamSid ?? throw new InvalidOperationException("no Twilio start event yet");
        for (int i = 0; i < pcm.Length; i += FrameSamples)
        {
            var frame = PhoneAudio.EncodeMuLaw(pcm.AsSpan(i, Math.Min(FrameSamples, pcm.Length - i)));
            yield return new JsonObject
            {
                ["event"] = "media", ["streamSid"] = sid, ["media"] = new JsonObject { ["payload"] = Convert.ToBase64String(frame) },
            }.ToJsonString();
        }
    }

    public string? EndOfReply(string name) => _streamSid is null ? null : new JsonObject
    {
        ["event"] = "mark", ["streamSid"] = _streamSid, ["mark"] = new JsonObject { ["name"] = name },
    }.ToJsonString();

    public string? StopPlayback() => _streamSid is null ? null
        : new JsonObject { ["event"] = "clear", ["streamSid"] = _streamSid }.ToJsonString();

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToString();
}

/// <summary>
/// Azure Communication Services Call Automation media streaming (bidirectional) over WebSocket:
/// <c>AudioMetadata</c>, <c>AudioData</c> (16-bit PCM, base64, 16 or 24 kHz), <c>DtmfData</c>, and with
/// real-time transcription on, <c>TranscriptionMetadata</c> and <c>TranscriptionData</c>. Audio goes back as
/// <c>AudioData</c>; <c>StopAudio</c> stops it. The caller's phone identity (<c>participantRawID</c>
/// "4:+1...") is PHI; PHIZero keeps the number in the vault and never logs it.
/// ACS's own transcription is a cloud speech-to-text hop that hears PHI: list it in the policy as an STT engine.
/// </summary>
public sealed class AcsMediaStream(int sampleRate = 16000) : IPhoneProtocol
{
    int _rate = sampleRate;

    public int OutputSampleRate => _rate;

    public PhoneEvent? Parse(string json) => PhoneJson.Guard(() => ParseCore(PhoneJson.Object(json, "ACS")));

    PhoneEvent? ParseCore(JsonObject o)
    {
        var kind = Str(o["kind"]);
        switch (kind)
        {
            case "AudioMetadata":
                var md = o["audioMetadata"] as JsonObject;
                if (Str(md?["encoding"]) is { } enc && !enc.Equals("PCM", StringComparison.OrdinalIgnoreCase))
                    throw new FormatException($"ACS audio encoding {enc} is not PCM");
                if (md?["sampleRate"] is JsonValue r && r.TryGetValue<int>(out var rate))
                    _rate = rate is >= 8000 and <= 48000 && rate % 50 == 0 ? rate : throw new FormatException($"ACS sample rate {rate} is not supported");
                return new PhoneStart(null, Str(md?["subscriptionId"]), null, _rate);
            case "AudioData":
                var ad = o["audioData"] as JsonObject;
                var silent = ad?["silent"] is JsonValue sv && sv.TryGetValue<bool>(out var b) && b;
                var data = Str(ad?["data"]) ?? "";
                return new PhoneAudioIn(PhoneAudio.FromPcm16(Convert.FromBase64String(data)), _rate, silent,
                    CallerNumber(Str(ad?["participantRawID"])));
            case "DtmfData":
                return Str((o["dtmfData"] as JsonObject)?["data"]) is { Length: > 0 } d ? new PhoneDtmf(d) : null;
            case "TranscriptionData":
                var td = o["transcriptionData"] as JsonObject;
                return new PhoneTranscript(Str(td?["text"]) ?? "",
                    string.Equals(Str(td?["resultStatus"]) ?? Str(td?["resultState"]), "Final", StringComparison.OrdinalIgnoreCase),
                    CallerNumber(Str(td?["participantRawID"])));
            default:
                return null;  // TranscriptionMetadata and anything newer
        }
    }

    /// <summary>"4:+15553016613" (a phone participant) -> "+15553016613"; ACS user ids and the rest -> null.</summary>
    public static string? CallerNumber(string? rawId) =>
        rawId is { Length: > 2 } && rawId.StartsWith("4:", StringComparison.Ordinal) ? rawId[2..] : null;

    public IEnumerable<string> Play(short[] pcm)
    {
        int frame = _rate / 50;  // 20 ms
        for (int i = 0; i < pcm.Length; i += frame)
        {
            var bytes = PhoneAudio.ToPcm16(pcm.AsSpan(i, Math.Min(frame, pcm.Length - i)));
            yield return new JsonObject
            {
                ["kind"] = "AudioData", ["audioData"] = new JsonObject { ["data"] = Convert.ToBase64String(bytes) }, ["stopAudio"] = null,
            }.ToJsonString();
        }
    }

    public string? EndOfReply(string name) => null;

    public string? StopPlayback() =>
        new JsonObject { ["kind"] = "StopAudio", ["audioData"] = null, ["stopAudio"] = new JsonObject() }.ToJsonString();

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToString();
}

/// <summary>Messages from the provider are untrusted: a malformed one becomes a FormatException, nothing else.</summary>
static class PhoneJson
{
    public static JsonObject Object(string json, string who)
    {
        try
        {
            return JsonNode.Parse(json) as JsonObject ?? throw new FormatException($"{who} message is not a JSON object");
        }
        catch (JsonException e) { throw new FormatException($"{who} message is not valid JSON", e); }
    }

    public static PhoneEvent? Guard(Func<PhoneEvent?> parse)
    {
        try { return parse(); }
        catch (FormatException) { throw; }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or JsonException or OverflowException)
        {
            throw new FormatException("malformed phone message", e);
        }
    }
}
