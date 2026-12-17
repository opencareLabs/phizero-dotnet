using Azure.Health.Deidentification;
using Azure.Identity;
using PHIZero.Azure;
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

    /// <summary>The NER model: PHIZERO_NER_MODEL, else models/bert-base-NER in this checkout.</summary>
    public static string NerDir { get; } = Environment.GetEnvironmentVariable("PHIZERO_NER_MODEL") is { Length: > 0 } e
        ? e : Path.Combine(Root, "models", "bert-base-NER");

    static Detector? _detector;
    public static Detector Detector => _detector ??= LiveAzureDetector() ?? new Detector(null, NerDir);

    /// <summary>Live check only (tools/azure-live/README.md): with PHIZERO_AZURE_DEID_ENDPOINT set, the tests use the
    /// Azure de-identification service as an extra finder (PHIZERO_AZURE_DEID_MODE=add) or in place of the
    /// local NER (=replace). Every call's text size goes to PHIZERO_AZURE_DEID_LOG. Unset: nothing is sent.</summary>
    static Detector? LiveAzureDetector()
    {
        if (Environment.GetEnvironmentVariable("PHIZERO_AZURE_DEID_ENDPOINT") is not { Length: > 0 } ep) return null;
        var client = new DeidentificationClient(new Uri(ep), new AzureCliCredential());
        var log = Environment.GetEnvironmentVariable("PHIZERO_AZURE_DEID_LOG");
        var azure = new AzureDeidFinder(text =>
        {
            if (log is { Length: > 0 }) lock (Lock) File.AppendAllText(log, System.Text.Encoding.UTF8.GetByteCount(text) + "\n");
            return client.DeidentifyText(new DeidentificationContent(text)
                { OperationType = DeidentificationOperationType.Tag }).Value.TaggerResult?.Entities ?? [];
        });
        return Environment.GetEnvironmentVariable("PHIZERO_AZURE_DEID_MODE") == "replace"
            ? Detector.With(null, new RulesFinder(), new BuiltinFinder(), azure)
            : new Detector(null, NerDir, [azure]);
    }

    static readonly Lock Lock = new();

    public static Policy TestPolicy() => Policy.Load(Path.Combine(Spec, "test-policy.yaml"));

    public static PHIGuard Guard() => new(TestPolicy(), Detector);
}
