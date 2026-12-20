using System.Text.RegularExpressions;

namespace PHIZero.Detection;

/// <summary>One raw find before PHIZero's rules: <c>Entity</c> uses Presidio's entity names
/// (PERSON, PHONE_NUMBER, LOCATION, DATE_TIME, PHZ_MRN, ...) so both packages map them the same way.</summary>
public readonly record struct RawFind(int Start, int End, string Entity, double Score);

/// <summary>A source of raw finds: the rules, the local NER model, or an optional cloud service.</summary>
public interface IEntityFinder
{
    /// <param name="context">Lower-case words of the question just asked, or null.</param>
    IEnumerable<RawFind> Find(string text, IReadOnlyList<string>? context);
}

/// <summary>The pattern finders in spec/rules.yaml, with Presidio's context boost: a find whose
/// context word is among the 5 words before it, or in the question just asked, gains 0.35 (at least 0.4).</summary>
public sealed class RulesFinder : IEntityFinder
{
    static readonly Regex Words = new("[a-z]+", RegexOptions.CultureInvariant);

    public IEnumerable<RawFind> Find(string text, IReadOnlyList<string>? context)
    {
        var lower = text.ToLowerInvariant();
        foreach (var r in Rules.Recognizers)
            foreach (var (_, rx, score, group) in r.Patterns)
                foreach (Match whole in rx.Matches(text))
                {
                    // `group`: only that group is the value ("I work at [Quillon Freight]")
                    Capture m = group > 0 ? whole.Groups[group] : whole;
                    if (m.Length == 0 || (group > 0 && !whole.Groups[group].Success)) continue;
                    if (RuledOut(r, text, m.Index, m.Index + m.Length)) continue;
                    if (r.Validate is { } check)
                    {
                        // as Presidio: a find that passes its check scores 1.0; one that fails is dropped
                        if (!Validate(check, m.Value)) continue;
                        yield return new RawFind(m.Index, m.Index + m.Length, r.Entity, 1.0);
                        continue;
                    }
                    double s = score;
                    if (r.Context.Count > 0 && Supported(lower, m.Index, r.Context, context))
                        s = Math.Min(1.0, Math.Max(s + 0.35, 0.4));
                    yield return new RawFind(m.Index, m.Index + m.Length, r.Entity, s);
                }
    }

    /// <summary>v0.7: the text before the value ends with the rule's <c>not_if_before</c>, or the text after
    /// it starts with <c>not_if_after</c> ("The building is [100] years old": a thing's age, not a person's).</summary>
    public static bool RuledOut(RecognizerRule r, string text, int start, int end) =>
        (r.NotIfBefore is { } b && b.IsMatch(text[..start])) || (r.NotIfAfter is { } a && a.IsMatch(text[end..]));

    /// <summary>A check named by a rule's <c>validate</c> (spec/rules.yaml), on the found value.</summary>
    public static bool Validate(string check, string value) => check switch
    {
        "nhs_mod11" => NhsMod11(NoGaps(value)),
        "dea_luhn" => DeaLuhn(NoGaps(value)),
        "not_everyday" => NotEveryday(value),
        "plate_like" => PlateLike(value),
        _ => throw new InvalidOperationException($"unknown validate '{check}' in rules.yaml"),
    };

    static string NoGaps(string value) => value.Replace("-", "").Replace(" ", "");

    static readonly Regex LowerWords = new("[a-z]+", RegexOptions.CultureInvariant);
    static readonly Regex PlateGaps = new(@"[\s,\-]+", RegexOptions.CultureInvariant);
    static readonly HashSet<string> PlateNumberWords =
    [
        "zero", "oh", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
        "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty", "thirty", "forty",
        "fifty", "sixty", "seventy", "eighty", "ninety",
    ];

    /// <summary>An employer: has a letter, and a capitalised word or a word that is not everyday English
    /// ("Quillon Freight", "quillon freight"), not "home", "kids" or "myself".</summary>
    public static bool NotEveryday(string value)
    {
        if (!value.Any(char.IsAsciiLetter)) return false;
        var words = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Any(w => char.IsUpper(w[0]))
               || LowerWords.Matches(value.ToLowerInvariant()).Any(m => !Rules.Common.Contains(m.Value) && !Rules.StopWords.Contains(m.Value));
    }

    /// <summary>A plate: at least one letter and one digit (a number word counts as a digit), 2 to 12 of them.</summary>
    public static bool PlateLike(string value)
    {
        int letters = 0, digits = 0;
        foreach (var tok in PlateGaps.Split(value.ToLowerInvariant().Trim()))
        {
            if (PlateNumberWords.Contains(tok)) { digits++; continue; }
            letters += tok.Count(char.IsAsciiLetter);
            digits += tok.Count(char.IsAsciiDigit);
        }
        return letters >= 1 && digits >= 1 && letters + digits is >= 2 and <= 12;
    }

    /// <summary>The NHS number check: weights 10..1 over the 10 digits, total divisible by 11 (as Presidio).</summary>
    public static bool NhsMod11(string digits)
    {
        if (digits.Length != 10 || !digits.All(char.IsAsciiDigit)) return false;
        int total = 0;
        for (int i = 0; i < 10; i++) total += (digits[i] - '0') * (10 - i);
        return total % 11 == 0;
    }

    /// <summary>Presidio's DEA certificate check over the digits after the two letters.</summary>
    public static bool DeaLuhn(string value)
    {
        var d = value.Length > 2 ? value[2..].Where(char.IsAsciiDigit).Select(c => c - '0').ToList() : [];
        if (d.Count < 2) return false;
        int check = d[^1];
        d.RemoveAt(d.Count - 1);
        int even = 0, odd = 0;
        for (int k = d.Count - 1, n = 0; k >= 0; k--, n++) { if (n % 2 == 0) even += d[k]; else odd += d[k]; }
        return (2 * even + odd - check) % 10 == 0;
    }

    static bool Supported(string lower, int start, IReadOnlyList<string> want, IReadOnlyList<string>? context)
    {
        // shortcut: Presidio reads spaCy lemmas of the 5 keywords before the find; here the
        // 5 lower-case words before it, minus stop words. Matches are substring, like Presidio.
        var before = Words.Matches(lower[..start]).Select(m => m.Value).Where(w => !Rules.StopWords.Contains(w)).TakeLast(5);
        var pool = before.Concat(context ?? []).ToList();
        return want.Any(c => pool.Any(k => k.Contains(c, StringComparison.Ordinal)));
    }
}

/// <summary>Stand-ins for Presidio's built-in recognizers (phone, email, URL, IP, SSN, card, IBAN)
/// and for spaCy's DATE entity (specific dates only).</summary>
public sealed class BuiltinFinder : IEntityFinder
{
    const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const RegexOptions S = RegexOptions.CultureInvariant;
    const string Ord = "first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth|eleventh|twelfth|thirteenth|fourteenth|fifteenth|sixteenth|seventeenth|eighteenth|nineteenth|twentieth|thirtieth|(?:twenty|thirty)[\\s-](?:first|second|third|fourth|fifth|sixth|seventh|eighth|ninth)";
    const string Month = "January|February|March|April|May|June|July|August|September|October|November|December|Jan|Feb|Mar|Apr|Jun|Jul|Aug|Sep|Sept|Oct|Nov|Dec";

    static readonly (Regex Rx, string Entity, double Score)[] Patterns =
    [
        (new(@"(?<![\w+])(?:\+?1[\s.-]?)?(?:\(\d{3}\)\s?|\d{3}[\s.-]?)\d{3}[\s.-]?\d{4}(?!\w)", S), "PHONE_NUMBER", 0.4),
        (new(@"(?<![\w+])\+(?:[2-9]\d{0,2})(?:[\s.-]?\d{2,4}){2,5}(?!\w)", S), "PHONE_NUMBER", 0.4),
        (new(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b", S), "EMAIL_ADDRESS", 0.5),
        (new(@"\b(?:https?|wss?|ftps?)://[^\s""'<>]+", I), "URL", 0.6),
        (new(@"\bwww\.[^\s""'<>]+", I), "URL", 0.5),
        (new(@"\b(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+(?:com|org|net|edu|gov|io|ai|co|uk|us|de|fr|nl|in|info|biz|health|app|dev|me)\b(?:/[^\s""'<>]*)?", I), "URL", 0.5),
        (new(@"\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)\b", S), "IP_ADDRESS", 0.6),
        (new(@"\b\d{3}-\d{2}-\d{4}\b", S), "US_SSN", 0.5),
        (new($@"\b(?:{Month})\.?\s+(?:\d{{1,2}}(?:st|nd|rd|th)?|{Ord})\b(?:,?\s+(?:\d{{4}}|nineteen(?:[\s-]+[a-z]+){{1,2}}|two thousand(?:\s+and)?(?:[\s-]+[a-z]+){{0,2}}))?", S), "DATE_TIME", 0.85),
        (new($@"\b(?:\d{{1,2}}(?:st|nd|rd|th)?|the\s+(?:{Ord}))\s+of\s+(?:{Month})\b(?:,?\s+\d{{4}})?", S), "DATE_TIME", 0.85),
        (new(@"(?<![\w.-])(?:19|20)\d{2}(?![\w.-])", S), "DATE_TIME", 0.85),
    ];
    // Presidio's card pattern (a 13-digit run starting with 1 is a millisecond timestamp, not a card), then Luhn.
    static readonly Regex Card = new(@"\b(?!1\d{12}(?!\d))((4\d{3})|(5[0-5]\d{2})|(6\d{3})|(1\d{3})|(3\d{3}))[- ]?(\d{3,4})[- ]?(\d{3,4})[- ]?(\d{3,5})\b", S);
    static readonly Regex Iban = new(@"\b[A-Z]{2}\d{2}(?:[ ]?[A-Z0-9]{4}){2,7}(?:[ ]?[A-Z0-9]{1,4})?\b", S);

    public IEnumerable<RawFind> Find(string text, IReadOnlyList<string>? context)
    {
        foreach (var (rx, entity, score) in Patterns)
            foreach (Match m in rx.Matches(text))
                yield return new RawFind(m.Index, m.Index + m.Length, entity, score);
        foreach (Match m in Card.Matches(text))
            if (Luhn(m.Value)) yield return new RawFind(m.Index, m.Index + m.Length, "CREDIT_CARD", 1.0);
        foreach (Match m in Iban.Matches(text))
            if (IbanOk(m.Value)) yield return new RawFind(m.Index, m.Index + m.Length, "IBAN_CODE", 1.0);
    }

    static bool Luhn(string s)
    {
        var d = s.Where(char.IsDigit).Select(c => c - '0').Reverse().ToArray();
        if (d.Length < 13) return false;
        int sum = 0;
        for (int i = 0; i < d.Length; i++) sum += i % 2 == 1 ? (d[i] * 2 > 9 ? d[i] * 2 - 9 : d[i] * 2) : d[i];
        return sum % 10 == 0;
    }

    static bool IbanOk(string s)
    {
        var t = s.Replace(" ", "");
        if (t.Length < 15 || t.Length > 34) return false;
        var r = t[4..] + t[..4];
        int mod = 0;
        foreach (var c in r)
        {
            int v = char.IsDigit(c) ? c - '0' : c - 'A' + 10;
            mod = v > 9 ? (mod * 100 + v) % 97 : (mod * 10 + v) % 97;
        }
        return mod == 1;
    }
}
