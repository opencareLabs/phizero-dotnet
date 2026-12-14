using PHIZero.Detection;

namespace PHIZero.Tests;

static class TestPaths
{
    public static string Root { get; } = FindRoot();

    public static string Spec => Path.Combine(Root, "spec");

    static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "spec", "rules.yaml"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("repository root with spec/rules.yaml not found");
    }

    /// <summary>The NER model: PHIZERO_NER_MODEL, else dotnet/models/bert-base-NER in this checkout.</summary>
    public static string NerDir { get; } = Environment.GetEnvironmentVariable("PHIZERO_NER_MODEL") is { Length: > 0 } e
        ? e : Path.Combine(Root, "dotnet", "models", "bert-base-NER");

    static Detector? _detector;
    public static Detector Detector => _detector ??= new Detector(null, NerDir);

    public static Policy TestPolicy() => Policy.Load(Path.Combine(Spec, "test-policy.yaml"));

    public static PHIGuard Guard() => new(TestPolicy(), Detector);
}
