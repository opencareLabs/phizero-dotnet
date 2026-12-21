using PHIZero.Detection;

namespace PHIZero.Observability.Tests;

static class Setup
{
    public static string Root { get; } = FindRoot();

    static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "spec", "rules.yaml"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("repository root with spec/rules.yaml not found");
    }

    /// <summary>The NER model: PHIZERO_NER_MODEL, else models/bert-base-NER in this checkout (as PHIZero.Tests).</summary>
    static string NerDir => Environment.GetEnvironmentVariable("PHIZERO_NER_MODEL") is { Length: > 0 } e
        ? e : Path.Combine(Root, "models", "bert-base-NER");

    static readonly Lazy<Detector> Det = new(() => new Detector(null, NerDir));

    public static Policy TestPolicy() => Policy.Load(Path.Combine(Root, "spec", "test-policy.yaml"));

    public static readonly Secret[] Secrets = [new("Quentaro", "NAME"), new("5552104491", "PHONE"), new("44729183", "MRN")];
    public const string Line = "turn heard: this is Marisol Quentaro, call me on 555 210 4491, MRN 44729183";

    /// <summary>A guard whose vault knows the caller's name, as after the first caller turn.</summary>
    public static PHIGuard SeededGuard()
    {
        var g = new PHIGuard(TestPolicy(), Det.Value);
        var s = g.Session("obs");
        s.NoteAgentTurn("Who am I speaking with?");
        s.Mask("This is Marisol Quentaro.");
        return g;
    }
}
