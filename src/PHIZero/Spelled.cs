using System.Text.RegularExpressions;

namespace PHIZero;

/// <summary>
/// Spelled-out and split values (spec/rules.yaml <c>spelled</c>). A known value can come back as
/// "Q-U-E-N-T-A-R-O", "M. A. R. I. S. O. L.", "Mike Alpha Romeo ...", "losiram", "3166103555" or
/// "555. Then 301. Then 6613." The vault (guard side) and the leak scan (proof side) both read text
/// through these helpers. Same rules as phizero.spelled in the Python package.
/// </summary>
public static class Spelled
{
    /// <summary>(start, end, lower-case letters or digits).</summary>
    public readonly record struct Run(int Start, int End, string Text);

    static readonly Regex Gap = new($@"^(?:{Rules.SpelledGap})$", RegexOptions.CultureInvariant);
    static readonly Regex Unit = new(@"(?<![A-Za-z])(?:"
        + string.Join("|", Rules.Nato.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape)) + @"|[A-Za-z])(?![A-Za-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Word4 = new("[A-Za-z]{4,}", RegexOptions.CultureInvariant);

    /// <summary>Runs of 2+ spelled letters (single letters or NATO words with only the gap between).</summary>
    public static List<Run> LetterRuns(string text)
    {
        var runs = new List<Run>();
        int start = -1, end = -1, n = 0;
        var acc = new System.Text.StringBuilder();
        foreach (Match m in Unit.Matches(text))
        {
            var w = m.Value.ToLowerInvariant();
            var ch = Rules.Nato.GetValueOrDefault(w, w);
            if (n > 0 && m.Index >= end && Gap.IsMatch(text[end..m.Index]))
            {
                end = m.Index + m.Length; acc.Append(ch); n++;
                continue;
            }
            if (n >= 2) runs.Add(new Run(start, end, acc.ToString()));
            start = m.Index; end = m.Index + m.Length; acc.Clear().Append(ch); n = 1;
        }
        if (n >= 2) runs.Add(new Run(start, end, acc.ToString()));
        return runs;
    }

    /// <summary>Digit runs (written or spoken) with their digits.</summary>
    public static List<Run> DigitRuns(string text) => Vault.NumRun.Matches(text)
        .Select(m => new Run(m.Index, m.Index + m.Value.TrimEnd(' ', ',', '.', '-', '/', '(', ')', '+').Length, Vault.SpokenToDigits(m.Value)))
        .Where(r => r.Text.Length > 0).ToList();

    /// <summary>(first, last, joined) for each run alone and each chain of up to join_max neighbouring
    /// runs no more than join_within characters apart (a value split over sentences).</summary>
    public static IEnumerable<(int First, int Last, string Joined)> Combos(IReadOnlyList<Run> runs)
    {
        for (int i = 0; i < runs.Count; i++)
        {
            var acc = runs[i].Text;
            yield return (i, i, acc);
            for (int j = i + 1; j < Math.Min(runs.Count, i + Rules.SpelledJoinMax); j++)
            {
                if (runs[j].Start - runs[j - 1].End > Rules.SpelledJoinWithin) break;
                acc += runs[j].Text;
                yield return (i, j, acc);
            }
        }
    }

    /// <summary>The shortest chains of runs whose joined text passes test (a value, or null). A chain
    /// that holds a shorter matching chain is dropped, so a stray letter next to the value is not masked.</summary>
    public static List<(int First, int Last, T Value)> Matches<T>(IReadOnlyList<Run> runs, Func<string, T?> test) where T : class
    {
        var found = new List<(int First, int Last, T Value)>();
        for (int i = 0; i < runs.Count; i++)
        {
            var acc = runs[i].Text;
            for (int j = i; j < Math.Min(runs.Count, i + Rules.SpelledJoinMax); j++)
            {
                if (j > i)
                {
                    if (runs[j].Start - runs[j - 1].End > Rules.SpelledJoinWithin) break;
                    acc += runs[j].Text;
                }
                if (test(acc) is { } v) { found.Add((i, j, v)); break; }
            }
        }
        return found.Where(f => !found.Any(g => g != f && f.First <= g.First && g.Last <= f.Last)).ToList();
    }

    /// <summary>(start, end, word reversed, lower-case) for each word of 4+ letters.</summary>
    public static List<Run> ReversedWords(string text) => Word4.Matches(text)
        .Select(m => new Run(m.Index, m.Index + m.Length, Reverse(m.Value.ToLowerInvariant()))).ToList();

    /// <summary>The joined letters or digits carry word forwards or backwards.</summary>
    public static bool HoldsValue(string joined, string word) =>
        joined.Contains(word, StringComparison.Ordinal) || Reverse(joined).Contains(word, StringComparison.Ordinal);

    public static string Reverse(string s) { var a = s.ToCharArray(); Array.Reverse(a); return new string(a); }
}
