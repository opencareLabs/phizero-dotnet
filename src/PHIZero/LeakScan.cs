using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PHIZero;

public sealed record Secret(string Value, string Label = "PHI");

/// <summary>
/// Leak scan: does any known PHI value appear in what left? Digits are compared as digit strings
/// (spoken or written), words exactly or by sound-alike match. Each find is "exact" or "fuzzy".
/// Results name values by index and label, never by value. Same rules as the Python leakscan.
/// </summary>
public static class LeakScan
{
    static readonly Regex Word4 = new("[a-z]{4,}", RegexOptions.CultureInvariant);
    static readonly HashSet<string> CommonSkip = ["with", "from", "that", "this", "your", "have", "test", "call", "lane", "street", "road",
        "doctor", "clinic", "march", "june", "july", "april", "nineteen", "seventy", "eighty", "fifty"];

    static List<string> DigitRuns(string text) =>
        Vault.NumRun.Matches(text).Select(m => Vault.SpokenToDigits(m.Value)).Where(d => d.Length >= 4).ToList();

    /// <summary>{secret index: "exact" | "fuzzy"} for each secret found in text.</summary>
    public static SortedDictionary<int, string> ScanTextDetail(string text, IReadOnlyList<Secret> secrets)
    {
        var low = text.ToLowerInvariant();
        var runs = DigitRuns(low);
        // spelled ("Q-U-E-N"), NATO, reversed and split forms count as exact (Spelled.cs)
        var joinedDigits = Spelled.Combos(Spelled.DigitRuns(low)).Select(c => c.Joined).Where(d => d.Length >= 4).ToList();
        var joinedLetters = Spelled.Combos(Spelled.LetterRuns(text)).Select(c => c.Joined).ToList();
        var words = Word4.Matches(low).Select(m => m.Value).Concat(Spelled.ReversedWords(text).Select(r => r.Text)).ToHashSet();
        var found = new SortedDictionary<int, string>();
        var loose = new Dictionary<string, int>();
        for (int i = 0; i < secrets.Count; i++)
        {
            var d = Vault.SpokenToDigits(secrets[i].Value);
            if (d.Length >= 4)
            {
                if (runs.Any(r => r.Contains(d) || (r.Length >= 6 && d.Contains(r)))
                    || joinedDigits.Any(j => Spelled.HoldsValue(j, d))) found[i] = "exact";
                continue;
            }
            var targets = Fuzzy.SecretWords(secrets[i].Value).Where(w => !CommonSkip.Contains(w)).ToList();
            if (targets.Any(words.Contains) || joinedLetters.Any(j => targets.Any(t => Spelled.HoldsValue(j, t))))
            { found[i] = "exact"; continue; }
            foreach (var t in targets) loose.TryAdd(t, i);
        }
        foreach (var (_, _, i) in Fuzzy.Find(text, loose)) found.TryAdd(i, "fuzzy");
        return found;
    }

    public static List<int> ScanText(string text, IReadOnlyList<Secret> secrets) => ScanTextDetail(text, secrets).Keys.ToList();

    /// <summary>The leak_scan block of the proof report (same keys as Python).</summary>
    public static JsonObject ScanFiles(IEnumerable<string> paths, IReadOnlyList<Secret> secrets)
    {
        var files = new JsonArray();
        var hits = new Dictionary<int, string>();
        foreach (var p in paths)
        {
            IEnumerable<string> items;
            if (Directory.Exists(p)) items = Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
            else if (File.Exists(p)) items = [p];
            else { files.Add(new JsonObject { ["file"] = p, ["bytes"] = 0, ["found"] = new JsonArray(), ["missing"] = true }); continue; }
            foreach (var q in items)
            {
                var f = ScanTextDetail(File.ReadAllText(q), secrets);
                foreach (var (i, kind) in f) if (hits.GetValueOrDefault(i) != "exact") hits[i] = kind;
                var found = new JsonArray(f.Select(kv => (JsonNode)new JsonObject
                    { ["index"] = kv.Key, ["label"] = secrets[kv.Key].Label, ["match"] = kv.Value }).ToArray());
                files.Add(new JsonObject { ["file"] = q, ["bytes"] = new FileInfo(q).Length, ["found"] = found });
            }
        }
        return new JsonObject
        {
            ["secrets_checked"] = secrets.Count, ["secrets_found"] = hits.Count,
            ["secrets_found_exact"] = hits.Values.Count(v => v == "exact"), ["secrets_found_fuzzy"] = hits.Values.Count(v => v == "fuzzy"),
            ["files"] = files,
        };
    }
}
