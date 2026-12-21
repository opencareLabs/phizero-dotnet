using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using PHIZero.Sentry;
using Sentry;
using Sentry.Extensibility;
using Sentry.Protocol.Envelopes;

namespace PHIZero.Observability.Tests;

/// <summary>Sentry for .NET: crash reports, transactions, breadcrumbs and logs leave with no PHI. A fake transport keeps
/// every envelope in memory; no Sentry account or network is used. SentrySdk is global, so these run one at a time.</summary>
[Collection("sentry")]
public class SentryTests
{
    const string Dsn = "https://public@o0.ingest.example.invalid/1";

    sealed class FakeTransport : ITransport
    {
        readonly List<string> _sent = [];
        public async Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
        {
            using var ms = new MemoryStream();
            await envelope.SerializeAsync(ms, null, cancellationToken);
            lock (_sent) _sent.Add(Encoding.UTF8.GetString(ms.ToArray()));
        }
        public string Text() { lock (_sent) return string.Join("\n", _sent); }
    }

    static (FakeTransport, IDisposable) Start(PHIGuard? guard, Action<SentryOptions>? more = null)
    {
        var t = new FakeTransport();
        var sdk = SentrySdk.Init(o =>
        {
            o.Dsn = Dsn;
            o.Transport = t;
            o.AutoSessionTracking = false;
            o.SendClientReports = false;
            o.AttachStacktrace = true;
            more?.Invoke(o);
            if (guard is not null) o.UsePHIZero(guard);
        });
        return (t, sdk);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Crash(string transcript) => throw new InvalidOperationException($"booking failed for {transcript}");

    static void CaptureCrash()
    {
        try { Crash(Setup.Line); }
        catch (Exception e) { SentrySdk.CaptureException(e); }
        SentrySdk.Flush(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void WithoutPHIZeroTheCrashReportLeaks()
    {
        var (t, sdk) = Start(null);
        using (sdk) CaptureCrash();
        Assert.Equal(3, LeakScan.ScanText(t.Text(), Setup.Secrets).Count);
    }

    [Fact]
    public void CrashReportIsScrubbedAndStillPointsAtTheBug()
    {
        var g = Setup.SeededGuard();
        var (t, sdk) = Start(g);
        using (sdk) CaptureCrash();
        var outp = t.Text();
        Assert.True(g.Ledger.Count("sentry:event", "blocked") == 0, string.Join("; ", g.Ledger.Events.Select(e => e.Reason)));
        Assert.Empty(LeakScan.ScanText(outp, Setup.Secrets));
        Assert.Contains("InvalidOperationException", outp);
        Assert.Contains("Crash", outp);
        Assert.Contains("[NAME]", outp);
        Assert.Equal(1, g.Ledger.Count("sentry:event", "scrubbed"));
    }

    [Fact]
    public void BreadcrumbsTagsAndMessages()
    {
        var g = Setup.SeededGuard();
        var (t, sdk) = Start(g);
        using (sdk)
        {
            SentrySdk.AddBreadcrumb(Setup.Line, "stt", data: new Dictionary<string, string> { ["text"] = Setup.Line });
            SentrySdk.ConfigureScope(s => s.SetTag("caller", "Marisol Quentaro"));
            SentrySdk.CaptureMessage($"low confidence on {Setup.Line}");
            SentrySdk.Flush(TimeSpan.FromSeconds(5));
        }
        var outp = t.Text();
        Assert.Contains("\"category\":\"stt\"", outp);
        Assert.Empty(LeakScan.ScanText(outp, Setup.Secrets));
    }

    [Fact]
    public void TransactionsAndSpans()
    {
        var g = Setup.SeededGuard();
        var (t, sdk) = Start(g, o => o.TracesSampleRate = 1.0);
        using (sdk)
        {
            var tx = SentrySdk.StartTransaction($"call for {Setup.Line}", "agent.turn");
            var span = tx.StartChild("gen_ai.chat", $"llm call for {Setup.Line}");
            span.SetData("gen_ai.request.messages", $"[{{\"role\":\"user\",\"content\":\"{Setup.Line}\"}}]");
            span.SetData("gen_ai.usage.input_tokens", 42);
            span.Finish();
            tx.Finish();
            SentrySdk.Flush(TimeSpan.FromSeconds(5));
        }
        var outp = t.Text();
        Assert.Contains("gen_ai.request.messages", outp);
        Assert.Contains("agent.turn", outp);
        Assert.Empty(LeakScan.ScanText(outp, Setup.Secrets));
        Assert.Equal(1, g.Ledger.Count("sentry:transaction", "scrubbed"));
    }

    [Fact]
    public void SentryLogs()
    {
        var g = Setup.SeededGuard();
        var (t, sdk) = Start(g);  // Sentry 7.x sends structured logs with no switch to turn them on
        using (sdk)
        {
            SentrySdk.Logger.LogInfo("caller said {0}", Setup.Line);
            SentrySdk.Flush(TimeSpan.FromSeconds(5));
        }
        var outp = t.Text();
        Assert.Contains("caller said", outp);
        Assert.Empty(LeakScan.ScanText(outp, Setup.Secrets));
        Assert.Equal(1, g.Ledger.Count("sentry:log", "scrubbed"));
    }

    [Fact]
    public void TokensKeepTheirShapeAndKeptKeysStay()
    {
        var g = Setup.SeededGuard();
        var n = JsonNode.Parse("""{"message":"Booked [NAME_1] for [DOB_1]","frames":[{"function":"Marisol","lineno":44}]}""");
        var outp = PHISentry.Tree(g, n, null, [])!.ToJsonString();
        Assert.Contains("Booked [NAME_1] for [DOB_1]", outp);
        Assert.Contains("\"function\":\"Marisol\"", outp);  // frame names are code, kept
    }
}
