using Microsoft.CognitiveServices.Speech;

namespace PHIZero.Azure;

/// <summary>
/// Azure AI Speech SDK checks. An Azure Speech engine is used only when the policy allows it
/// (SpeechEngines allow-list), and never with audio logging on (it keeps audio and transcripts in
/// Speech service storage for 30 days).
/// </summary>
public static class AzureSpeech
{
    /// <summary>Settings read from a SpeechConfig, in the policy's vendor-setting names.</summary>
    public static Dictionary<string, object?> SettingsOf(SpeechConfig config) => SettingsOf(config.GetProperty);

    public static Dictionary<string, object?> SettingsOf(Func<PropertyId, string> get) => new()
    {
        ["enable_audio_logging"] = string.Equals(get(PropertyId.SpeechServiceConnection_EnableAudioLogging), "true", StringComparison.OrdinalIgnoreCase),
    };

    /// <summary>The policy engine for this speech hop, checked with the live SpeechConfig settings.
    /// Throws PHIBlockedException when the engine is not on the allow-list, has the wrong kind, an STT
    /// engine is not allowed PHI, or a setting is a known trap (e.g. audio logging on).</summary>
    public static Engine Require(Policy policy, string engine, string kind, SpeechConfig config) =>
        Require(policy, engine, kind, SettingsOf(config));

    public static Engine Require(Policy policy, string engine, string kind, Dictionary<string, object?> live)
    {
        var e = SpeechEngines.Require(policy, engine, kind);
        var probe = new Engine { Name = e.Name, Kind = e.Kind, PhiAllowed = e.PhiAllowed, Endpoint = e.Endpoint, Vendor = e.Vendor ?? "azure_speech",
                                 Settings = new Dictionary<string, object?>(e.Settings) };
        foreach (var (k, v) in live) probe.Settings[k] = v;
        var fail = Vendors.CheckEngine(probe).FirstOrDefault(f => f.Severity == "fail");
        if (fail is not null) throw new PHIBlockedException(kind, [], $"engine '{engine}': {fail.Setting}={fail.Value}: {fail.Message}");
        return e;
    }
}

/// <summary>
/// Speaks LLM replies through the guard: a sentence with PHI goes to the local engine the policy
/// names (or is spoken as neutral words), a clean sentence goes to Azure Speech.
/// </summary>
public sealed class PHIZeroSpeechSynthesizer(PHIGuard guard, string azureEngine, Func<string, CancellationToken, Task<byte[]>> azure,
                                             Func<string, CancellationToken, Task<byte[]>> local)
{
    /// <summary>Use an Azure SpeechSynthesizer (created with a null AudioConfig, so audio comes back as bytes).</summary>
    public PHIZeroSpeechSynthesizer(PHIGuard guard, string azureEngine, SpeechSynthesizer synthesizer,
                                    Func<string, CancellationToken, Task<byte[]>> local)
        : this(guard, azureEngine, async (t, _) => (await synthesizer.SpeakTextAsync(t).ConfigureAwait(false)).AudioData, local) { }

    public async Task<(byte[] Audio, TtsRoute Route)> SpeakAsync(string sessionId, string text, CancellationToken ct = default)
    {
        var route = guard.Session(sessionId).ForTts(text, azureEngine);
        var audio = route.Engine == azureEngine ? await azure(route.Text, ct).ConfigureAwait(false) : await local(route.Text, ct).ConfigureAwait(false);
        return (audio, route);
    }
}
