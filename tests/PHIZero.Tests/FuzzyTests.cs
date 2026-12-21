using System.Text.Json;

namespace PHIZero.Tests;

/// <summary>The sound-alike port matches the Python reference (jellyfish + rapidfuzz) word for word.</summary>
public class FuzzyTests
{
    static readonly JsonElement Golden = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestPaths.Spec, "fuzzy-golden.json"))).RootElement;

    [Fact]
    public void PhoneticKeysMatchJellyfish()
    {
        var bad = new List<string>();
        foreach (var p in Golden.GetProperty("keys").EnumerateObject())
        {
            var (meta, nys) = (p.Value[0].GetString(), p.Value[1].GetString());
            if (Fuzzy.Metaphone(p.Name) != meta) bad.Add($"metaphone {p.Name}: {Fuzzy.Metaphone(p.Name)} != {meta}");
            if (Fuzzy.Nysiis(p.Name) != nys) bad.Add($"nysiis {p.Name}: {Fuzzy.Nysiis(p.Name)} != {nys}");
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad.Take(30)) + $"\n({bad.Count} differ)");
    }

    [Fact]
    public void RatioAndScoreMatchPython()
    {
        var bad = new List<string>();
        foreach (var p in Golden.GetProperty("pairs").EnumerateArray())
        {
            string h = p[0].GetString()!, k = p[1].GetString()!;
            double ratio = p[2].GetDouble(), score = p[3].GetDouble();
            if (Math.Abs(Fuzzy.Ratio(h, k) - ratio) > 1e-4) bad.Add($"ratio {h}/{k}: {Fuzzy.Ratio(h, k)} != {ratio}");
            if (Math.Abs(Fuzzy.Score(h, k) - score) > 1e-4) bad.Add($"score {h}/{k}: {Fuzzy.Score(h, k)} != {score}");
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad.Take(30)) + $"\n({bad.Count} differ)");
    }

    [Fact]
    public void CommonWordsNeverMatch()
    {
        foreach (var (word, name) in new[] { ("branch", "brannoch"), ("clean", "caelan"), ("lies", "liesl"), ("brunch", "brannoch") })
        {
            Assert.Contains(word, Fuzzy.Common);
            Assert.False(Fuzzy.Similar(word, name));
        }
        Assert.True(Fuzzy.Similar("ilsabot", "ilsabet"));
        Assert.True(Fuzzy.Similar("adouvernuy", "duvernoy"));
    }

    [Fact]
    public void LeakScanCountsGarbledNames()
    {
        var secrets = new List<Secret> { new("Ilsabet", "NAME"), new("Duvernoy", "NAME") };
        Assert.Equal("1:exact", string.Join(",", LeakScan.ScanTextDetail("heard: Duvernoy", secrets).Select(kv => $"{kv.Key}:{kv.Value}")));
        Assert.Equal("0:fuzzy", string.Join(",", LeakScan.ScanTextDetail("heard: Il-Sabot", secrets).Select(kv => $"{kv.Key}:{kv.Value}")));
        Assert.Equal("1:fuzzy", string.Join(",", LeakScan.ScanTextDetail("heard: Il- Adouvernuy", secrets).Select(kv => $"{kv.Key}:{kv.Value}")));
        Assert.Equal([0, 1], LeakScan.ScanText("heard: Il-Sabot, Il- Adouvernuy", secrets));
    }

    [Fact]
    public void LeakScanCountsNumberFragments()
    {
        // live call 3: a record number split across two phone turns, one piece reached the model as "1.9.0H."
        var mrn = new List<Secret> { new("01815908", "MRN") };
        Assert.Equal("0:fragment", string.Join(",", LeakScan.ScanTextDetail("1.5.9H.", mrn).Select(kv => $"{kv.Key}:{kv.Value}")));
        Assert.Equal("0:fragment", string.Join(",", LeakScan.ScanTextDetail("zero one eight", mrn).Select(kv => $"{kv.Key}:{kv.Value}")));
        Assert.Equal("0:exact", string.Join(",", LeakScan.ScanTextDetail("0 1 8 - 1 5 9 - 0 8", mrn).Select(kv => $"{kv.Key}:{kv.Value}")));
        Assert.Empty(LeakScan.ScanText("it's [MRN_1], call at 10 or 11", mrn));  // 2-digit runs and other numbers are not pieces
        Assert.Empty(LeakScan.ScanText("room 427", mrn));
        // v0.7: a 2-digit tail said on its own is a piece too; 2 digits inside a time, an ID or a decimal are not
        Assert.Equal("0:fragment", string.Join(",", LeakScan.ScanTextDetail("zero eight.", mrn).Select(kv => $"{kv.Key}:{kv.Value}")));
        Assert.Equal("0:fragment", string.Join(",", LeakScan.ScanTextDetail("heard: 08.", mrn).Select(kv => $"{kv.Key}:{kv.Value}")));
        Assert.Empty(LeakScan.ScanText("at 12:08, span a6ce59, took 9.0 s", mrn));
        Assert.Empty(LeakScan.ScanText("{\"chars\": 18, \"span_id\": \"0x2a018bf0\"}", mrn));  // a JSON number, an ID
        // v0.8.1: SDK versions and the edges of trace or span ids are not pieces; the same digits said alone still are
        var phone = new List<Secret> { new("5553016613", "PHONE") };
        Assert.Empty(LeakScan.ScanText("{\"scope.version\": \"5.3.0\", \"trace_id\": \"530c0e5f8a2b7d41\", \"span_id\": \"9e1f2a3b4c5d6613\"}", phone));
        Assert.Equal("0:fragment", string.Join(",", LeakScan.ScanTextDetail("the code is 530", phone).Select(kv => $"{kv.Key}:{kv.Value}")));
        // times and dates in log lines and spans are not pieces (v0.7 Pipecat rerun: "19:21:48.219" vs 555 194 8219)
        Assert.Empty(LeakScan.ScanText("2026-12-20 19:21:48.219 | DEBUG | x, \"start_time\": \"2026-12-20T13:51:33.194821Z\"",
            [new("5551948219", "PHONE")]));
        Assert.Empty(LeakScan.ScanText("\"gen_ai.usage.input_tokens\": 194, \"turn\": 821", [new("5551948219", "PHONE")]));  // JSON counters
    }
}
