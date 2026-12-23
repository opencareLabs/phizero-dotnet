using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PHIZero;

public sealed record Secret(string Value, string Label = "PHI");

/// <summary>
/// Leak scan: does any known PHI value appear in what left? Digits are compared as digit strings
/// (spoken or written), words exactly or by sound-alike match. Each find is "exact", "fuzzy" or "fragment"
/// (a piece of a value: 3+ digits, or 2 said on their own). Results name values by index and label, never by value.
/// Same rules as the Python leakscan.
/// </summary>
public static class LeakScan
{
    static readonly Regex Word4 = new("[a-z]{4,}", RegexOptions.CultureInvariant);
    static readonly HashSet<string> CommonSkip = ["with", "from", "that", "this", "your", "have", "test", "call", "lane", "street", "road",
        "doctor", "clinic", "march", "june", "july", "april", "nineteen", "seventy", "eighty", "fifty"];

    static List<string> DigitRuns(string text) =>
        Vault.NumRun.Matches(text).Select(m => Vault.SpokenToDigits(m.Value)).Where(d => d.Length >= 4).ToList();

    static readonly Regex Decimal = new(@"^\d\.\d$", RegexOptions.CultureInvariant);
    // a time, a date or a decimal with a fraction ("19:21:48.219", "13:51:33.896170Z", "2026-12-20", "8.25") is not a piece
    static readonly Regex Clock = new(@"^(?:\d+\.\d{2,}|\d{4}-\d{2}-\d{2}.*)$", RegexOptions.CultureInvariant | RegexOptions.Singleline);
    // a value right after a version key ("scope.version": "5.3.0", sdk.version=1.45.3) is a software version, not a piece
    static readonly Regex VersionKey = new(@"version[""']?\s*[:=]\s*[""']?$", RegexOptions.CultureInvariant);

    /// <summary>A run at the edge of a long letters-and-digits word is part of an ID, not a piece: a trace or span id
    /// such as "319c0e5f8a2b7d41" (12+ characters with a letter in them). Only a written run counts here.</summary>
    static bool InLongId(string text, int start, int end)
    {
        for (int i = start; i < end; i++) if (!char.IsAsciiDigit(text[i])) return false;
        int a = start, b = end;
        while (a > 0 && char.IsAsciiLetterOrDigit(text[a - 1])) a--;
        while (b < text.Length && char.IsAsciiLetterOrDigit(text[b])) b++;
        if (b - a < 12) return false;
        for (int i = a; i < b; i++) if (char.IsAsciiLetter(text[i])) return true;
        return false;
    }

    /// <summary>Digit runs that may be a piece of a value: 3+ digits, or 2 digits said on their own ("zero eight",
    /// "08."). A run inside a time, a date or a decimal with a fraction ("19:21:48.219", "2026-12-20", "8.25") is not a
    /// piece, nor a 2-digit run inside an ID, a decimal, a key=value counter or a stack-trace line number
    /// ("a6ce95", "8.3", "Turn=12", "line 44").</summary>
    static List<string> PieceRuns(string text)
    {
        var outp = new List<string>();
        foreach (Match m in Vault.NumRun.Matches(text))
        {
            var d = Vault.SpokenToDigits(m.Value);
            if (d.Length < 2) continue;
            var raw = m.Value.TrimEnd(' ', ',', '.', '-', '/', '(', ')', '+');
            var before = m.Index > 0 ? text[m.Index - 1] : ' ';
            var after = m.Index + raw.Length < text.Length ? text[m.Index + raw.Length] : ' ';
            if (Clock.IsMatch(raw) || before == ':' || after == ':' || JsonNumber(text, m.Index)
                || VersionKey.IsMatch(text.Substring(Math.Max(0, m.Index - 24), Math.Min(24, m.Index))))
                continue;  // a time, a date, a decimal with a fraction, a JSON number ("input_tokens": 166) or a version
            if (d.Length >= 3)
            {
                // not inside an ID ("0x2a016bf0") nor at the edge of a long one ("319c0e5f8a2b7d41")
                if (!(char.IsLetterOrDigit(before) && char.IsLetterOrDigit(after)) && !InLongId(text, m.Index, m.Index + raw.Length))
                    outp.Add(d);
                continue;
            }
            if (!(char.IsLetterOrDigit(before) || ":-/#_=".Contains(before) || char.IsLetterOrDigit(after) || ":_".Contains(after)
                  || Decimal.IsMatch(raw) || JsonNumber(text, m.Index)
                  || (m.Index >= 5 && text.AsSpan(m.Index - 5, 5).SequenceEqual("line "))))  // stack trace line numbers
                outp.Add(d);
        }
        return outp;
    }

    /// <summary>A JSON number: <c>"chars": 19</c>.</summary>
    static bool JsonNumber(string text, int at)
    {
        int k = at - 1;
        while (k >= 0 && char.IsWhiteSpace(text[k])) k--;
        return k >= 1 && text[k] == ':' && text[k - 1] == '"';
    }

    /// <summary>{secret index: "exact" | "fuzzy"} for each secret found in text.</summary>
    public static SortedDictionary<int, string> ScanTextDetail(string text, IReadOnlyList<Secret> secrets)
    {
        var low = text.ToLowerInvariant();
        var runs = DigitRuns(low);
        var shortRuns = PieceRuns(low);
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
                else if (shortRuns.Any(d.Contains)) found[i] = "fragment";  // a piece, e.g. a number split across turns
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
