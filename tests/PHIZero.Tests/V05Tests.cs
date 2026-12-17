using OpenTelemetry;
using OpenTelemetry.Trace;
using PHIZero.Detection;
using PHIZero.Redis;
using StackExchange.Redis;

namespace PHIZero.Tests;

/// <summary>v0.5: ported ID checks, the streamed TTS cut, spelled forms, and shared vault stores (fake values only).</summary>
public class V05Tests
{
    [Fact]
    public void NhsCheckDigit()
    {
        Assert.True(RulesFinder.NhsMod11("4857773457"));
        Assert.False(RulesFinder.NhsMod11("4857773450"));
        Assert.False(RulesFinder.NhsMod11("485777345"));
    }

    [Fact]
    public void DeaCheckDigit()
    {
        Assert.True(RulesFinder.DeaLuhn("BQ3141594"));
        Assert.False(RulesFinder.DeaLuhn("BQ3141595"));
    }

    [Fact]
    public void RuleWithFailedCheckIsDropped()
    {
        var f = new RulesFinder();
        Assert.Contains(f.Find("NHS 485 777 3457", null), r => r.Entity == "PHZ_UK_NHS" && r.Score == 1.0);
        Assert.DoesNotContain(f.Find("NHS 485 777 3450", null), r => r.Entity == "PHZ_UK_NHS");
    }

    [Fact]
    public void PassportNeedsContext()
    {
        var f = new RulesFinder();
        // Presidio's scores: 0.1 alone (under min_score 0.35), 0.45 with "passport" before it
        Assert.Contains(f.Find("ref C31415926", null), r => r.Entity == "PHZ_US_PASSPORT" && r.Score < 0.35);
        Assert.Contains(f.Find("passport C31415926", null), r => r.Entity == "PHZ_US_PASSPORT" && r.Score >= 0.4);
    }

    [Theory]
    [InlineData("PER", "PERSON"), InlineData("PATIENT", "PERSON"), InlineData("HCW", "PERSON"), InlineData("HOSPITAL", "LOCATION"),
     InlineData("ID", "UK_NHS"), InlineData("PHONE", "PHONE_NUMBER"), InlineData("DATE", "DATE_TIME"), InlineData("VENDOR", "ORGANIZATION")]
    public void NerLabelsOfBothModelKindsMap(string label, string entity) => Assert.Equal(entity, BertNerFinder.EntityOf(label));

    [Fact]
    public void LetterRunsAndNato()
    {
        Assert.Equal(["quen", "mar"], Spelled.LetterRuns("It is Q-U-E-N, then Mike Alpha Romeo.").Select(r => r.Text));
        Assert.Empty(Spelled.LetterRuns("I need some B12 now"));
    }

    [Fact]
    public void MatchesKeepsShortestChain()
    {
        var runs = Spelled.LetterRuns("Room B C. Then M-A-R. Then I-S-O-L.");
        var found = Spelled.Matches(runs, acc => acc.Contains("marisol") ? "hit" : null);
        Assert.Equal([(1, 2)], found.Select(f => (f.First, f.Last)));
    }

    [Fact]
    public void LeakScanReadsSpelledReversedAndSplit()
    {
        Secret[] s = [new("Marisol", "NAME"), new("5553016613", "PHONE")];
        Assert.Equal([0], LeakScan.ScanText("M. A. R. I. S. O. L.", s));
        Assert.Equal([0], LeakScan.ScanText("Mike Alpha Romeo India Sierra Oscar Lima", s));
        Assert.Equal([0], LeakScan.ScanText("losiram", s));
        Assert.Equal([1], LeakScan.ScanText("It is 555. Then 301. Then 6613.", s));
        Assert.Equal([1], LeakScan.ScanText("3166103555", s));
        Assert.Empty(LeakScan.ScanText("I am in room B, ward C, bed 4.", s));
    }

    [Fact]
    public void SentenceCutHoldsSpelledPieces()
    {
        Assert.Equal(0, TtsStream.SentenceCut("Your name is M. A. "));
        Assert.Equal(0, TtsStream.SentenceCut("It starts with 555. "));
        Assert.Equal(0, TtsStream.SentenceCut("I will call [PHO"));
        var full = "Your name is M. A. R. I. S. O. L. Is that right? ";
        Assert.Equal(full.Length, TtsStream.SentenceCut(full));
        Assert.Equal("Thanks. ".Length, TtsStream.SentenceCut("Thanks. See you."));
    }

    static PHIGuard Copy(IVaultStore store) => new(TestPaths.TestPolicy(), TestPaths.Detector, vaultStore: store);

    /// <summary>Two copies of an app behind a load balancer: one masks, the other puts the value back.</summary>
    static void TwoCopiesShareTokens(IVaultStore store, string call)
    {
        var a = Copy(store).Session(call);
        var b = Copy(store).Session(call);
        Assert.Equal("Hi, this is [NAME_1].", a.Mask("Hi, this is Marisol Quentaro.", "Who am I speaking with?"));
        Assert.Equal("Thanks Marisol Quentaro.", b.Unmask("Thanks [NAME_1]."));
        Assert.Equal("[PHONE_1]", b.Remember("PHONE", "555 301 6613"));
        Assert.Equal("[PHONE_1]", a.Remember("PHONE", "five five five, three zero one, six six one three"));
        var r = a.ForTts("Call [NAME_1].", "cloud-tts");
        Assert.Equal(("Call Marisol Quentaro.", "local-piper", "routed"), (r.Text, r.Engine, r.Action));
        Assert.Contains("[NAME_1]", b.Mask("Quentaro again.", ""));
    }

    [Fact]
    public void InMemoryStoreSharedByTwoGuards()
    {
        var store = new InMemoryVaultStore();
        TwoCopiesShareTokens(store, "call-mem");
        Copy(store).EndSession("call-mem");
        Assert.Empty(store.Entries("call-mem"));
    }

    [Fact]
    public void VaultSaveLoadKeepsEntries()
    {
        var v = new Vault();
        v.TokenFor("NAME", "Marisol Quentaro");
        v.TokenFor("PHONE", "555 301 6613");
        var key = Crypto.DecodeKey(Crypto.GenerateKey());
        var path = Path.GetTempFileName();
        try
        {
            v.Save(path, key);
            var w = Vault.Load(path, key);
            Assert.Equal(v.Items(), w.Items());
            Assert.Equal("[NAME_2]", w.TokenFor("NAME", "Tobias Lindqvar"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void TraceEventNamesOffTheAllowListAreRenamed()
    {
        var guard = TestPaths.Guard();
        guard.Session("t").Remember("NAME", "Marisol Quentaro");
        var exported = new List<System.Diagnostics.Activity>();
        var src = new System.Diagnostics.ActivitySource("phz-v05");
        using (var tp = Sdk.CreateTracerProviderBuilder().AddSource("phz-v05")
                   .SetSampler(new AlwaysOnSampler())
                   .AddProcessor(new PHIZero.Telemetry.PHIScrubProcessor(guard, ["tts.routed"]))
                   .AddInMemoryExporter(exported).Build())
        {
            using var a = src.StartActivity("turn")!;
            a.AddEvent(new System.Diagnostics.ActivityEvent("caller Marisol Quentaro said hi",
                tags: new System.Diagnostics.ActivityTagsCollection { ["text"] = "Caller: Marisol Quentaro" }));
            a.AddEvent(new System.Diagnostics.ActivityEvent("tts.routed"));
            a.AddEvent(new System.Diagnostics.ActivityEvent("exception"));
        }
        var span = Assert.Single(exported);
        Assert.Equal(["phizero.event", "tts.routed", "exception"], span.Events.Select(e => e.Name));
        var tags = string.Join(" ", span.Events.SelectMany(e => e.Tags).Select(t => t.Value));
        Assert.Empty(LeakScan.ScanText(tags, [new("Marisol", "NAME")]));
        Assert.Contains("Caller:", tags);
    }

    // ---- RedisVaultStore: runs when PHIZERO_TEST_REDIS names a server (CI starts one; see ci.yml) ----

    static readonly string? RedisAddr = Environment.GetEnvironmentVariable("PHIZERO_TEST_REDIS");

    static RedisVaultStore Store(IConnectionMultiplexer c, byte[] key) => new(c.GetDatabase(), key, TimeSpan.FromMinutes(5), "phztest");

    [Fact]
    public void RedisStoreSharedSealedExpiringPurged()
    {
        if (string.IsNullOrEmpty(RedisAddr)) return;  // no server here; CI runs it
        // the store's API is sync: with the other test classes busy on the thread pool, the client's reader
        // waited for a thread and timed out (seen once the v0.6 phone and fuzz tests ran alongside)
        ThreadPool.GetMinThreads(out var workers, out var io);
        ThreadPool.SetMinThreads(Math.Max(workers, 64), io);
        using var c1 = ConnectionMultiplexer.Connect(RedisAddr + ",allowAdmin=true");
        using var c2 = ConnectionMultiplexer.Connect(RedisAddr);
        var key = Crypto.DecodeKey(Crypto.GenerateKey());
        var call = "call-" + Guid.NewGuid().ToString("N");
        TwoCopiesShareTokens(Store(c1, key), call);  // two connections = two copies of the app
        TwoCopiesShareTokensConcurrent(Store(c1, key), Store(c2, key), call + "-x");

        var server = c1.GetServer(c1.GetEndPoints()[0]);
        var keys = server.Keys(pattern: "phztest:*").ToList();
        Assert.NotEmpty(keys);
        var db = c1.GetDatabase();
        var raw = string.Join("\n", keys.SelectMany(k => db.HashGetAll(k)).Select(h => h.Name + "=" + h.Value));
        foreach (var plain in new[] { "Marisol", "Quentaro", "marisol", "5553016613", "555 301", call })
            Assert.DoesNotContain(plain, raw + string.Join("\n", keys));
        Assert.All(keys, k => Assert.True(db.KeyTimeToLive(k) is { } t && t > TimeSpan.Zero && t <= TimeSpan.FromMinutes(5)));

        // another key does not even find the session (its key names are keyed hashes)
        Assert.Empty(Store(c1, Crypto.DecodeKey(Crypto.GenerateKey())).Entries(call));
        // and a sealed value moved into another session does not open there
        var other = "call-" + Guid.NewGuid().ToString("N");
        var store = Store(c1, key);
        var before = server.Keys(pattern: "phztest:*").Select(k => k.ToString()).ToHashSet();
        store.TokenFor(other, "NAME", "zz", "Placeholder Person");
        var src = keys.First(k => k.ToString().EndsWith(":v"));
        var dst = server.Keys(pattern: "phztest:*").Select(k => k.ToString()).First(k => k.EndsWith(":v") && !before.Contains(k));
        var moved = db.HashGetAll(src)[0];
        db.HashSet(dst, "[NAME_9]", moved.Value);
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => store.Entries(other));
        store.Purge(other);

        var s = Store(c2, key);
        Assert.NotEmpty(s.Entries(call));
        Copy(s).EndSession(call);
        Copy(s).EndSession(call + "-x");
        Assert.Empty(s.Entries(call));
        Assert.All(keys, k => Assert.False(db.KeyExists(k)));
    }

    static void TwoCopiesShareTokensConcurrent(IVaultStore a, IVaultStore b, string call)
    {
        var values = Enumerable.Range(0, 40).Select(i => $"Fakename{i:D2} Testperson").ToList();
        var ta = new string[values.Count];
        var tb = new string[values.Count];
        // both copies ask for the same values at the same time, in opposite order (4 threads each,
        // so blocked test threads do not starve the client's own reader of thread-pool threads)
        var p = new ParallelOptions { MaxDegreeOfParallelism = 4 };
        Parallel.Invoke(
            () => Parallel.For(0, values.Count, p, i => ta[i] = new Vault(a, call).TokenFor("NAME", values[i])),
            () => Parallel.For(0, values.Count, p, i => tb[i] = new Vault(b, call).TokenFor("NAME", values[values.Count - 1 - i])));
        Assert.Equal(values.Count, ta.Distinct().Count());
        Assert.Equal(ta, tb.Reverse());
    }
}
