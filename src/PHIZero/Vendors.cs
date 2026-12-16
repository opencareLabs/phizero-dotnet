using System.Globalization;
using System.Text.Json.Serialization;

namespace PHIZero;

/// <summary>One vendor-setting trap found in the policy. Same fields as the Python Finding.</summary>
public sealed record VendorFinding(
    [property: JsonPropertyName("engine")] string Engine,
    [property: JsonPropertyName("vendor")] string Vendor,
    [property: JsonPropertyName("setting")] string Setting,
    [property: JsonPropertyName("value")] string Value,
    [property: JsonPropertyName("severity")] string Severity,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("source")] string Source);

/// <summary>
/// Vendor settings check: known retention, training and logging traps, read from each vendor's
/// own docs (dates are when they were read). A setting left out of the policy is judged by the
/// vendor's default. A docs-based list, not a live API check: confirm in each console.
/// </summary>
public static class Vendors
{
    sealed record Rule(string Vendor, string Setting, object? Default, Func<object?, bool> IsBad, string Severity, string Message, string Source);

    static bool True(object? v) => v is true || (v is string s && s.Equals("true", StringComparison.OrdinalIgnoreCase));
    static bool False(object? v) => v is false || (v is string s && s.Equals("false", StringComparison.OrdinalIgnoreCase));

    static readonly Rule[] RulesList =
    [
        new("google_stt", "data_logging", false, True, "fail",
            "Speech-to-Text data logging is on: Google keeps audio to improve models, and logged data is not deleted with the project. Do not opt in under a BAA.",
            "https://docs.cloud.google.com/speech-to-text/docs/v1/data-logging (read 2026-12-14)"),
        new("azure_speech", "batch_output_storage", "microsoft", v => !Equals(Str(v), "customer"), "warn",
            "Batch transcription output is kept in Microsoft-managed storage. Use your own storage account (with customer-managed keys) or set timeToLive.",
            "https://learn.microsoft.com/en-us/azure/foundry/responsible-ai/speech-service/speech-to-text/data-privacy-security (updated 2026-11-30)"),
        new("azure_speech", "custom_endpoint_logging", false, True, "fail",
            "Custom Speech endpoint logging stores audio and transcripts. Turn it off, or keep it in your own storage.",
            "https://learn.microsoft.com/en-us/azure/ai-services/speech-service/speech-encryption-of-data-at-rest (read 2026-12-14)"),
        new("azure_speech", "enable_audio_logging", false, True, "fail",
            "Speech SDK audio logging (SpeechConfig.EnableAudioLogging) keeps audio and transcripts in Speech service storage for 30 days, unless the resource uses bring-your-own-storage.",
            "https://learn.microsoft.com/en-us/azure/ai-services/speech-service/logging-audio-transcription (updated 2026-11-30, read 2026-12-15)"),
        new("elevenlabs", "enable_logging", true, v => !False(v), "fail",
            "ElevenLabs keeps request text and audio unless enable_logging=false (Zero Retention Mode, Enterprise only).",
            "https://elevenlabs.io/docs/eleven-api/resources/zero-retention-mode (read 2026-12-14); pipecat#1675"),
        new("openai", "zero_data_retention", false, v => !True(v), "warn",
            "OpenAI API keeps inputs and outputs up to 30 days for abuse monitoring unless your org has zero data retention.",
            "https://developers.openai.com/api/docs/guides/your-data (read 2026-12-14)"),
        new("deepgram", "mip_opt_out", false, v => !True(v), "fail",
            "Deepgram's hosted API enrols you in the Model Improvement Program, which keeps audio, unless you opt out.",
            "https://github.com/orgs/deepgram/discussions/1292 (2025-06-18)"),
        new("*", "debug_log_retention_days", 0, v => double.TryParse(Str(v), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0, "warn",
            "Vendor debug or support logs keep request data for this many days; make sure your BAA/DPA covers them.",
            "https://x.com/DnuLkjkjh/status/2052425381857374375 (2026-05-07, user report)"),
    ];

    static string? Str(object? v) => v is null ? null : Convert.ToString(v, CultureInfo.InvariantCulture);

    /// <summary>Python repr() of a setting value, so reports read the same in both packages.</summary>
    static string Repr(object? v) => v switch
    {
        null => "None",
        bool b => b ? "True" : "False",
        string s when s.Equals("true", StringComparison.OrdinalIgnoreCase) => "True",
        string s when s.Equals("false", StringComparison.OrdinalIgnoreCase) => "False",
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _) => s,
        string s => $"'{s}'",
        _ => Str(v) ?? "None",
    };

    public static List<VendorFinding> CheckEngine(Engine e)
    {
        var outp = new List<VendorFinding>();
        e.Settings.TryGetValue("baa_or_dpa", out var baa);
        e.Settings.TryGetValue("self_hosted", out var self);  // a service you run on your own closed network
        if (e.PhiAllowed && e.Endpoint is not ("inproc" or "local") && !True(baa) && !True(self))
            outp.Add(new(e.Name, e.Vendor ?? "?", "baa_or_dpa", Repr(baa), "fail",
                "This remote engine is allowed PHI but no signed BAA (US) or DPA (EU/UK) is recorded. Set baa_or_dpa: true only after signing.",
                "45 CFR 164.502(e); GDPR Art 28"));
        if (e.Vendor is null) return outp;
        foreach (var r in RulesList)
        {
            if (r.Vendor != e.Vendor && r.Vendor != "*") continue;
            object? v;
            if (!e.Settings.TryGetValue(r.Setting, out v))
            {
                if (r.Vendor == "*") continue;
                v = r.Default;
            }
            if (r.IsBad(v)) outp.Add(new(e.Name, e.Vendor, r.Setting, Repr(v), r.Severity, r.Message, r.Source));
        }
        return outp;
    }

    public static List<VendorFinding> CheckAll(IEnumerable<Engine> engines) => engines.SelectMany(CheckEngine).ToList();
}

/// <summary>
/// STT/TTS engine allow-list. Every speech engine a pipeline calls must be in the policy, with the
/// right kind; an STT engine hears raw audio, so it must be allowed PHI (local, or a vendor under a
/// BAA/DPA). Known cloud speech vendors: azure_speech (Azure AI Speech SDK), google_stt, deepgram,
/// elevenlabs, openai.
/// </summary>
public static class SpeechEngines
{
    public static readonly IReadOnlySet<string> KnownVendors = new HashSet<string> { "azure_speech", "google_stt", "deepgram", "elevenlabs", "openai" };

    /// <summary>The engine, if the policy lets this pipeline use it for <paramref name="kind"/>; else throws.</summary>
    public static Engine Require(Policy policy, string engine, string kind)
    {
        Engine e;
        try { e = policy.Engine(engine); }
        catch (KeyNotFoundException) { throw new PHIBlockedException(kind, [], $"engine '{engine}' is not on the policy allow-list"); }
        if (e.Kind != kind) throw new PHIBlockedException(kind, [], $"engine '{engine}' is a {e.Kind} engine, not {kind}");
        if (kind == "stt" && !e.PhiAllowed) throw new PHIBlockedException(kind, [], $"stt engine '{engine}' hears raw audio but is not allowed PHI");
        var fails = Vendors.CheckEngine(e).Where(f => f.Severity == "fail").ToList();
        if (fails.Count > 0) throw new PHIBlockedException(kind, [], $"engine '{engine}': {fails[0].Setting}={fails[0].Value}: {fails[0].Message}");
        return e;
    }
}
