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
}
