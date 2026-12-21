using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace PHIZero;

/// <summary>
/// The policy file (YAML), the same schema as the Python package. One file says which engines may
/// see PHI, how each hop must be locked, and what may leave. Unknown keys are refused, so a typo
/// cannot switch a guard off.
/// </summary>
public sealed class Policy
{
    public int Version { get; set; } = 1;
    public DetectionSettings Detection { get; set; } = new();
    public VaultSettings Vault { get; set; } = new();
    public List<Engine> Engines { get; set; } = [];
    /// <summary>route_local or block: what to do when PHI is headed for a TTS engine not allowed PHI.</summary>
    public string TtsOnPhi { get; set; } = "route_local";
    /// <summary>The local TTS for sentences with PHI. Unset + route_local: <see cref="DefaultLocalTts"/> when the policy lists it.</summary>
    public string? LocalTts { get; set; }

    /// <summary>The local engine the examples and docs use (PHIZero.Kokoro). "local-piper" still works when named.</summary>
    public const string DefaultLocalTts = "local-kokoro";
    public TransitSettings Transit { get; set; } = new();
    public TranscriptSettings Transcripts { get; set; } = new();
    public Dictionary<string, ToolSettings> Tools { get; set; } = new();
    public ExportSettings Export { get; set; } = new();
    public ReadBackSettings ReadBack { get; set; } = new();
    public MemorySettings Memory { get; set; } = new();

    // observability: error and LLM-trace services (Sentry, Langfuse, LangSmith). memory: agent memory or vector stores.
    static readonly HashSet<string> Kinds = ["stt", "tts", "llm", "tool", "log", "trace", "storage", "observability", "memory", "other"];

    public Engine Engine(string name) =>
        Engines.FirstOrDefault(e => e.Name == name) ?? throw new KeyNotFoundException($"engine '{name}' is not in the policy");

    public static Policy Load(string path) => Parse(File.ReadAllText(path));

    public static Policy Parse(string yaml)
    {
        var d = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).Build();
        var p = d.Deserialize<Policy?>(yaml) ?? new Policy();
        p.Validate();
        return p;
    }

    void Validate()
    {
        if (Version != 1) throw new FormatException("version must be 1");
        if (TtsOnPhi is not ("route_local" or "block")) throw new FormatException("tts_on_phi must be route_local or block");
        if (Vault.Mode is not ("memory" or "encrypted_file")) throw new FormatException("vault.mode must be memory or encrypted_file");
        if (Transit.MinTls is not ("1.2" or "1.3")) throw new FormatException("transit.min_tls must be \"1.2\" or \"1.3\"");
        if (Transcripts.RetentionDays < 1) throw new FormatException("retention_days must be at least 1");
        if (ReadBack.PartialChars is < 1 or > 4) throw new FormatException("read_back.partial_chars must be 1 to 4");
        if (Memory.AllowLabels.Contains("SECRET")) throw new FormatException("memory.allow_labels may not list SECRET");
        var dup = Engines.GroupBy(e => e.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (dup.Count > 0) throw new FormatException($"engine names must be unique: [{string.Join(", ", dup.Order())}]");
        foreach (var e in Engines)
        {
            if (string.IsNullOrWhiteSpace(e.Name)) throw new FormatException("every engine needs a name");
            if (!Kinds.Contains(e.Kind)) throw new FormatException($"engine '{e.Name}': unknown kind '{e.Kind}'");
        }
        if (TtsOnPhi == "route_local" && string.IsNullOrEmpty(LocalTts) && Engines.Any(e => e.Name == DefaultLocalTts))
            LocalTts = DefaultLocalTts;
    }

    /// <summary>Rules that span sections. Returns problems as plain sentences.</summary>
    public List<string> CheckConsistency()
    {
        var problems = new List<string>();
        if (TtsOnPhi == "route_local")
        {
            if (string.IsNullOrEmpty(LocalTts)) problems.Add($"tts_on_phi is route_local but local_tts is not set (the default local engine is '{DefaultLocalTts}')");
            else
            {
                var e = Engines.FirstOrDefault(x => x.Name == LocalTts);
                if (e is null) problems.Add($"local_tts '{LocalTts}' is not in engines");
                else if (e.Kind != "tts" || !e.PhiAllowed) problems.Add($"local_tts '{LocalTts}' must be a tts engine with phi_allowed: true");
            }
        }
        foreach (var e in Engines.Where(e => e.Kind == "stt" && !e.PhiAllowed))
            problems.Add($"stt engine '{e.Name}' hears raw audio, so it must have phi_allowed: true (local or BAA/DPA vendor)");
        return problems;
    }
}

public sealed class Engine
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "other";
    /// <summary>True only for local engines or vendors under a signed BAA / DPA with retention off.</summary>
    public bool PhiAllowed { get; set; }
    /// <summary>"inproc" for an engine inside this process, else a URL.</summary>
    public string Endpoint { get; set; } = "inproc";
    public string? Vendor { get; set; }
    public Dictionary<string, object?> Settings { get; set; } = new();
    public string? CaFile { get; set; }
    public MtlsSettings? Mtls { get; set; }
}

public sealed class MtlsSettings { public string Cert { get; set; } = ""; public string Key { get; set; } = ""; }

public sealed class DetectionSettings
{
    public string Language { get; set; } = "en";
    /// <summary>Read by the Python package only (its spaCy name finder).</summary>
    public string SpacyModel { get; set; } = "en_core_web_lg";
    public double MinScore { get; set; } = 0.35;
    /// <summary>Words that are never PHI in this deployment (clinic name, agent name).</summary>
    public List<string> AllowWords { get; set; } = [];
    /// <summary>v0.8.1: keep dates and places (labels DATE and LOCATION) as they are, for a clinic whose
    /// de-identification rests on HIPAA expert determination instead of Safe Harbor. Off by default: Safe Harbor
    /// masks them. Dates of birth, street addresses, ages over 89 and every other kind are still masked.</summary>
    public bool KeepDatesPlaces { get; set; }
}

public sealed class VaultSettings
{
    public string Mode { get; set; } = "memory";
    public string? Path { get; set; }
    public string KeyEnv { get; set; } = "PHIZERO_VAULT_KEY";
}

public sealed class TransitSettings
{
    public string MinTls { get; set; } = "1.2";
    public bool RequireMtls { get; set; }
}

public sealed class TranscriptSettings
{
    public bool Encrypt { get; set; } = true;
    public string KeyEnv { get; set; } = "PHIZERO_TRANSCRIPT_KEY";
    public int RetentionDays { get; set; } = 30;
    public string Dir { get; set; } = "transcripts";
}

public sealed class ToolSettings
{
    public List<string> AllowPhi { get; set; } = [];
    /// <summary>v0.8 (N7): arguments that name a record (patient_id, mrn). Each must be a token issued in this
    /// call, or a value a tool returned in this call; raw text the model typed is blocked.</summary>
    public List<string> IdArgs { get; set; } = [];
}

/// <summary>v0.8 (N1): the read-back gate, off by default. A value of one of <see cref="Labels"/> that came
/// from a tool result or Remember() (the record), and that the caller did not say in this call, is not
/// spoken until the app calls SetVerified(); after that only its last <see cref="PartialChars"/> letters or
/// digits ("ending in 4 2"), or none with partial_after_verified: false. Same rule as the Python package.</summary>
public sealed class ReadBackSettings
{
    public bool Enabled { get; set; }
    public List<string> Labels { get; set; } = ["DOB", "ADDRESS", "MRN", "MEMBER_ID"];
    public bool PartialAfterVerified { get; set; } = true;
    public int PartialChars { get; set; } = 2;
}

/// <summary>v0.8 (N3): labels ForMemory() writes as real values; every other find is a token that stops
/// resolving when the session ends. SECRET may not be listed.</summary>
public sealed class MemorySettings { public List<string> AllowLabels { get; set; } = []; }

public sealed class ExportSettings
{
    public List<string> AllowedEnums { get; set; } = [];
    public string IdPattern { get; set; } = @"^[A-Za-z0-9_.:\-]{1,64}$";
}
