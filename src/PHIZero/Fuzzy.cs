using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace PHIZero;

/// <summary>
/// Sound-alike matching for names that speech-to-text garbles ("Il-Sabot" for Ilsabet).
/// A heard word matches a known word when its spelling score is at least <c>high</c>, or at least
/// <c>low</c> and it has the same Metaphone or NYSIIS key. Same rules and numbers as the Python
/// package (phizero.fuzzy, rapidfuzz ratio + jellyfish keys).
/// </summary>
public static class Fuzzy
{
    static readonly Regex Word = new("[A-Za-z]+", RegexOptions.CultureInvariant);
    static readonly Regex Fragment = new(@"(?<![A-Za-z])[A-Za-z]{1,3}-\s?$", RegexOptions.CultureInvariant);
    static readonly Regex Gap = new(@"^(?:-\s?|\s)$", RegexOptions.CultureInvariant);
    static readonly ConcurrentDictionary<string, (string, string)> KeyCache = new();
    const string Vowels = "aeiou";

    public static IReadOnlySet<string> Common => Rules.Common;
    public static IReadOnlySet<string> Stop => Rules.StopWords;

    /// <summary>The words of a known value that may be matched loosely.</summary>
    public static List<string> SecretWords(string value) =>
        Word.Matches(value).Select(m => m.Value.ToLowerInvariant())
            .Where(w => w.Length >= Rules.FuzzyMinLen && !Rules.StreetWords.Contains(w)).ToList();

    /// <summary>rapidfuzz fuzz.ratio: normalized Indel similarity, 0-100.</summary>
    public static double Ratio(string a, string b)
    {
        int n = a.Length + b.Length;
        if (n == 0) return 100.0;
        int lcs = Lcs(a, b);
        return 100.0 * (1.0 - (double)(n - 2 * lcs) / n);
    }

    static int Lcs(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
                cur[j] = a[i - 1] == b[j - 1] ? prev[j - 1] + 1 : Math.Max(prev[j], cur[j - 1]);
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    static (string Meta, string Nys) Keys(string w) => KeyCache.GetOrAdd(w, x => (Metaphone(x), Nysiis(x)));

    /// <summary>0 when not alike, else the spelling score. Both lower-case letters only.</summary>
    public static double Score(string heard, string known)
    {
        int min = Rules.FuzzyMinLen;
        if (known.Length < min || Common.Contains(heard)) return 0.0;
        var cands = new List<string> { heard };
        if (heard.Length > min && Vowels.Contains(heard[0])) cands.Add(heard[1..]);  // "Adouvernuy"
        double best = 0.0;
        foreach (var c in cands)
        {
            if (c.Length < min || Math.Abs(c.Length - known.Length) > Math.Max(2, known.Length / 3)) continue;
            double r = Ratio(c, known);
            if (r >= Rules.FuzzyHigh || (r >= Rules.FuzzyLow && (Keys(c).Meta == Keys(known).Meta || Keys(c).Nys == Keys(known).Nys)))
                best = Math.Max(best, r);
        }
        return best;
    }

    /// <summary>A 7+ letter word ending like a drug name ("Listenapril"): never taken as a name.</summary>
    public static bool DrugLike(string word)
    {
        var w = word.ToLowerInvariant();
        return w.Length >= 7 && Rules.DrugSuffixes.Any(s => w.EndsWith(s, StringComparison.Ordinal));
    }

    public static bool Similar(string heard, string known) => Score(heard.ToLowerInvariant(), known.ToLowerInvariant()) > 0;

    /// <summary>(start, end, letters) for each heard word, plus pairs split by a hyphen or a short piece.</summary>
    public static List<(int Start, int End, string W)> Candidates(string text)
    {
        var words = Word.Matches(text).Select(m => (m.Index, End: m.Index + m.Length, W: m.Value.ToLowerInvariant())).ToList();
        var outp = words.Where(w => w.W.Length >= Rules.FuzzyMinLen).ToList();
        for (int k = 0; k + 1 < words.Count; k++)
        {
            var (a, b, x) = words[k];
            var (c, d, y) = words[k + 1];
            if (Stop.Contains(x) || Stop.Contains(y)) continue;  // "Quentaro on" is not one word
            string gap = text[b..c];
            if (Gap.IsMatch(gap) && (gap.StartsWith('-') || Math.Min(x.Length, y.Length) <= 4))
                outp.Add((a, d, x + y));
        }
        return outp;
    }

    /// <summary>Spans of text that equal or sound like a known word: (start, end, known[word]).</summary>
    public static List<(int Start, int End, T Value)> Find<T>(string text, IReadOnlyDictionary<string, T> known)
    {
        var hits = new List<(int, int, T)>();
        if (known.Count == 0) return hits;
        foreach (var (a, b, w) in Candidates(text))
        {
            double best = 0.0;
            bool found = false;
            T val = default!;
            foreach (var (k, v) in known)
            {
                double s = Score(w, k);
                if (s > best) { best = s; val = v; found = true; }
            }
            if (!found) continue;
            var m = Fragment.Match(text[..a]);
            hits.Add((m.Success ? m.Index : a, b, val));
        }
        return hits;
    }

    // ---- jellyfish 1.x phonetic keys (ported from jellyfish/_jellyfish.py) ----

    static bool In(string x, string set) => set.Contains(x, StringComparison.Ordinal);

    public static string Metaphone(string input)
    {
        var r = new StringBuilder();
        string s = input.ToLowerInvariant().Normalize(NormalizationForm.FormKD);
        if (s.StartsWith("kn") || s.StartsWith("gn") || s.StartsWith("pn") || s.StartsWith("wr") || s.StartsWith("ae"))
            s = s[1..];
        int i = 0;
        while (i < s.Length)
        {
            string c = s[i].ToString();
            string next = i < s.Length - 1 ? s[i + 1].ToString() : "*****";
            string nextnext = i < s.Length - 2 ? s[i + 2].ToString() : "*****";
            if (c == next && c != "c") { i++; continue; }
            string prev = i > 0 ? s[i - 1].ToString() : "";
            switch (c)
            {
                case "a" or "e" or "i" or "o" or "u":
                    if (i == 0 || prev == " ") r.Append(c);
                    break;
                case "b":
                    if (!(i != 0 && prev == "m") || next != "*****") r.Append('b');  // silent "mb" at the end
                    break;
                case "c":
                    if ((next == "i" && nextnext == "a") || next == "h") { r.Append('x'); i++; }
                    else if (In(next, "iey")) { r.Append('s'); i++; }
                    else r.Append('k');
                    break;
                case "d":
                    if (next == "g" && In(nextnext, "iey")) { r.Append('j'); i += 2; }
                    else r.Append('t');
                    break;
                case "f" or "j" or "l" or "m" or "n" or "r":
                    r.Append(c);
                    break;
                case "g":
                    if (In(next, "iey")) r.Append('j');
                    else if (next == "h" && !In(nextnext, "aeiou")) i++;
                    else if (next == "n" && nextnext == "*****") i++;  // silent "gn" at the end
                    else r.Append('k');
                    break;
                case "h":
                    if (i == 0 || In(next, "aeiou") || !In(prev, "aeiou")) r.Append('h');
                    break;
                case "k":
                    if (i == 0 || prev != "c") r.Append('k');
                    break;
                case "p":
                    if (next == "h") { r.Append('f'); i++; } else r.Append('p');
                    break;
                case "q":
                    r.Append('k');
                    break;
                case "s":
                    if (next == "h") { r.Append('x'); i++; }
                    else if (next == "i" && In(nextnext, "oa")) { r.Append('x'); i += 2; }
                    else r.Append('s');
                    break;
                case "t":
                    if (next == "i" && In(nextnext, "oa")) r.Append('x');
                    else if (next == "h") { r.Append('0'); i++; }
                    else if (next != "c" || nextnext != "h") r.Append('t');
                    break;
                case "v":
                    r.Append('f');
                    break;
                case "w":
                    if (i == 0 && next == "h") { i++; r.Append('w'); }
                    else if (In(next, "aeiou")) r.Append('w');
                    break;
                case "x":
                    if (i == 0)
                        r.Append(next == "h" || (next == "i" && In(nextnext, "oa")) ? 'x' : 's');
                    else r.Append("ks");
                    break;
                case "y":
                    if (In(next, "aeiou")) r.Append('y');
                    break;
                case "z":
                    r.Append('s');
                    break;
                case " ":
                    if (r.Length > 0 && r[^1] != ' ') r.Append(' ');
                    break;
            }
            i++;
        }
        return r.ToString().ToUpperInvariant();
    }

    public static string Nysiis(string input)
    {
        if (input.Length == 0) return "";
        string s = input.ToUpperInvariant();
        if (s.StartsWith("MAC")) s = "MCC" + s[3..];
        else if (s.StartsWith("KN")) s = s[1..];
        else if (s.StartsWith('K')) s = "C" + s[1..];
        else if (s.StartsWith("PH") || s.StartsWith("PF")) s = "FF" + s[2..];
        else if (s.StartsWith("SCH")) s = "SSS" + s[3..];
        if (s.EndsWith("IE") || s.EndsWith("EE")) s = s[..^2] + "Y";
        else if (s.EndsWith("DT") || s.EndsWith("RT") || s.EndsWith("RD") || s.EndsWith("NT") || s.EndsWith("ND")) s = s[..^2] + "D";
        var key = new List<string> { s[0].ToString() };
        int i = 1, n = s.Length;
        while (i < n)
        {
            string ch = s[i].ToString();
            if (ch == "E" && i + 1 < n && s[i + 1] == 'V') { ch = "AF"; i++; }
            else if (In(ch, "AEIOU")) ch = "A";
            else if (ch == "Q") ch = "G";
            else if (ch == "Z") ch = "S";
            else if (ch == "M") ch = "N";
            else if (ch == "K") ch = i + 1 < n && s[i + 1] == 'N' ? "N" : "C";
            else if (ch == "S" && s.Substring(i + 1, Math.Min(2, n - i - 1)) == "CH") { ch = "SS"; i += 2; }
            else if (ch == "P" && i + 1 < n && s[i + 1] == 'H') { ch = "F"; i++; }
            else if (ch == "H" && (!In(s[i - 1].ToString(), "AEIOU") || (i + 1 < n && !In(s[i + 1].ToString(), "AEIOU")) || i + 1 == n))
                ch = In(s[i - 1].ToString(), "AEIOU") ? "A" : s[i - 1].ToString();
            else if (ch == "W" && In(s[i - 1].ToString(), "AEIOU")) ch = s[i - 1].ToString();
            if (ch[^1] != key[^1][^1]) key.Add(ch);
            i++;
        }
        string k = string.Concat(key);
        if (k.EndsWith('S') && k != "S") k = k[..^1];
        if (k.EndsWith("AY")) k = k[..^2] + "Y";
        if (k.EndsWith('A') && k != "A") k = k[..^1];
        return k;
    }
}
