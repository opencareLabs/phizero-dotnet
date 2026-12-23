using System.Text.RegularExpressions;

namespace PHIZero.Detection;

public readonly record struct Span(int Start, int End, string Label, double Score);

/// <summary>
/// Finds PHI in one turn of text: the shared rules, a local NER model, optional extra finders
/// (e.g. Azure Health Data Services de-identification, off by default), then the same clean-up
/// as the Python package: the previous speaker's question gives the label of a short answer,
/// call ids, file names and traceback lines are kept, partial names grow over garbled neighbours.
/// One instance can serve many sessions.
/// </summary>
public sealed class Detector
{
    static readonly Dictionary<string, string> EntityMap = new Dictionary<string, string>
    {
        ["PERSON"] = "NAME", ["PHONE_NUMBER"] = "PHONE", ["EMAIL_ADDRESS"] = "EMAIL", ["LOCATION"] = "LOCATION",
        ["DATE_TIME"] = "DATE", ["US_SSN"] = "SSN", ["UK_NHS"] = "ID_NUMBER", ["CREDIT_CARD"] = "CARD",
        ["IBAN_CODE"] = "IBAN", ["IP_ADDRESS"] = "IP", ["URL"] = "URL", ["MEDICAL_LICENSE"] = "ID_NUMBER",
        ["US_PASSPORT"] = "ID_NUMBER",
    }.Concat(Rules.Recognizers.Select(r => KeyValuePair.Create(r.Entity, r.Label))).ToDictionary();

    const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static readonly Regex NumW = new(@"\b(?:zero|oh|one|two|three|four|five|six|seven|eight|nine)\b|\d", I);
    static readonly Regex Double = new(@"\bdouble\b", I);
    static readonly Regex Triple = new(@"\btriple\b", I);
    static readonly Regex Lower = new("[a-z]+", RegexOptions.CultureInvariant);
    static readonly Regex NameWord = new(@"[A-Za-z]+(?:-\s?[A-Za-z]+)*-?", RegexOptions.CultureInvariant);
    static readonly Regex Sep = new(@"^[\s,\-]{0,3}$", RegexOptions.CultureInvariant);
    static readonly Regex Alpha = new("^[A-Za-z]+$", RegexOptions.CultureInvariant);
    const string Edge = " ,.;:-\t\n";
    static readonly Regex CodeFileFull = new($@"^(?:{Rules.CodeFile})\z", Rules.CodeFile.Options);

    readonly DetectionSettings _cfg;
    readonly HashSet<string> _allow;
    public IReadOnlyList<IEntityFinder> Finders { get; }

    /// <param name="nerModelDir">Folder of the ONNX NER model; null = PHIZERO_NER_MODEL or ./models/bert-base-NER.</param>
    public Detector(DetectionSettings? cfg = null, string? nerModelDir = null, IEnumerable<IEntityFinder>? extra = null)
        : this(cfg, DefaultFinders(nerModelDir).Concat(extra ?? [])) { }

    Detector(DetectionSettings? cfg, IEnumerable<IEntityFinder> finders)
    {
        _cfg = cfg ?? new DetectionSettings();
        _allow = _cfg.AllowWords.ToHashSet();
        Finders = finders.ToList();
    }

    /// <summary>A detector with exactly these finders (no NER unless you add one).</summary>
    public static Detector With(DetectionSettings? cfg, params IEntityFinder[] finders) => new(cfg, (IEnumerable<IEntityFinder>)finders);

    static readonly Dictionary<string, BertNerFinder> NerCache = new();

    static IEnumerable<IEntityFinder> DefaultFinders(string? nerModelDir)
    {
        var dir = nerModelDir ?? BertNerFinder.DefaultDir()
                  ?? throw new FileNotFoundException("NER model not found: set PHIZERO_NER_MODEL to the bert-base-NER folder (see README.md), or use Detector.With(...)");
        BertNerFinder ner;
        lock (NerCache)
            if (!NerCache.TryGetValue(Path.GetFullPath(dir), out ner!)) NerCache[Path.GetFullPath(dir)] = ner = new BertNerFinder(dir);
        return [new RulesFinder(), new BuiltinFinder(), ner];
    }

    /// <summary>Label the answer will carry, judged from what the other speaker just asked.
    /// A question that asks for more than one item ("your full name, date of birth and record number")
    /// gives no single label: the answer may hold any of them.</summary>
    public static string? ExpectedLabel(string? previousTurn)
    {
        if (string.IsNullOrEmpty(previousTurn)) return null;
        var t = previousTurn.Trim();
        var tail = t.Length > 160 ? t[^160..] : t;
        string? expected = null;
        foreach (var (rx, label) in Rules.Ask)
        {
            if (!rx.IsMatch(tail)) continue;
            if (expected is not null && expected != label) return null;
            expected = label;
        }
        return expected;
    }

    static int Digits(string s) => NumW.Matches(s).Count + Double.Matches(s).Count + 2 * Triple.Matches(s).Count;

    public List<Span> Find(string text, string? previousTurn = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var expected = ExpectedLabel(previousTurn);
        IReadOnlyList<string>? context = string.IsNullOrEmpty(previousTurn) ? null
            : Lower.Matches(previousTurn.ToLowerInvariant()).Select(m => m.Value).ToList();
        var spans = new List<Span>();
        foreach (var r in Finders.SelectMany(f => f.Find(text, context)))
        {
            if (r.End <= r.Start || r.Score < _cfg.MinScore || _allow.Contains(text[r.Start..r.End])) continue;
            if (!EntityMap.TryGetValue(r.Entity, out var label)) continue;
            int a = r.Start, b = r.End;
            if (label == "NAME")
            {
                (a, b) = TrimNameEdges(text, a, b);
                if (b <= a) continue;
            }
            else if (label == "LOCATION" && StreetOnly(text[a..b]))
                continue;  // "the pharmacy on Main Street": a street with no house number (spaCy calls it a facility, not a place)
            else if (label == "URL" && CodeFileFull.IsMatch(text[a..b].Trim()))
                continue;  // "lk_agent.py" in a log line is a source file, not a web address
            else if (label == "ID_NUMBER" && Rules.TraceLine.IsMatch(text[..a]))
                continue;  // 'File "x.py", line 1026' in a traceback
            else if ((r.Entity is "PHZ_SPOKEN_NUMBER" or "PHONE_NUMBER" or "PHZ_MEMBER_ID" || (r.Entity == "PHZ_MRN" && r.Score < 0.5))
                     && expected is null && InSlug(text, a, b))
                continue;  // a log/call id such as "intake-p2-t0-1765723499999"; known values are still masked
            var piece = text[a..b];
            if (label == "DATE")
            {
                if (expected == "DOB") label = "DOB";
                else if (!Rules.SpecificDate.IsMatch(piece)) continue;  // "last week": not PHI
            }
            if (label == "ID_NUMBER" && r.Entity == "PHZ_SPOKEN_NUMBER")
            {
                if (expected is "MRN" or "PHONE" or "MEMBER_ID" or "DOB" or "CARD" or "EXPIRY" or "SECRET") label = expected;
                else if (Digits(piece) is 10 or 11 or 12) label = "PHONE";
            }
            if (label == "MRN" && r.Entity == "PHZ_MRN" && r.Score < 0.5 && expected is not (null or "MRN"))
                label = expected is "PHONE" or "MEMBER_ID" ? expected : label;
            if (expected == "ADDRESS" && label is "LOCATION" or "ID_NUMBER") label = "ADDRESS";
            spans.Add(new Span(a, b, label, r.Score));
        }
        spans.AddRange(WholeAnswer(text, expected, spans));
        spans = GrowNames(text, spans).Where(s => !(s.Label == "NAME" && Rules.MedicineSlot(text, s.Start))).ToList();
        if (_cfg.KeepDatesPlaces) spans = spans.Where(s => !KeptByExpertDetermination.Contains(s.Label)).ToList();
        return Merge(spans.Select(s => Trim(text, s)).OfType<Span>().ToList());
    }

    /// <summary>v0.8.1: the labels <see cref="DetectionSettings.KeepDatesPlaces"/> leaves in the text.</summary>
    public static readonly IReadOnlySet<string> KeptByExpertDetermination = new HashSet<string> { "DATE", "LOCATION" };

    /// <summary>The agent asked for one item and the reply is short: the reply is that item.</summary>
    static List<Span> WholeAnswer(string text, string? expected, List<Span> spans)
    {
        // v0.8: also a card expiry or a secret asked for by name. Keypad entries are masked by the keypad rule.
        if (expected is not ("NAME" or "ADDRESS" or "DOB" or "EXPIRY" or "SECRET") || (Rules.Keypad?.IsMatch(text) ?? false)) return [];
        var m = Rules.Filler.Match(text);
        int start = m.Success && m.Index == 0 ? m.Length : 0;
        var others = spans.Where(s => s.Label != expected && s.End > start).Select(s => s.Start).ToList();
        int stop = others.Count > 0 && others.Min() > start ? others.Min() : text.Length;
        var body = text[start..stop].TrimEnd(' ', '.', '!', '?', ',', ';', ':', '-');
        int limit = expected == "NAME" ? 5 : expected is "EXPIRY" or "SECRET" ? 6 : 12;
        if (body.Length == 0 || body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length > limit) return [];
        int end = start + body.Length;
        var found = spans.Where(s => s.Label == expected && s.End > start && s.Start < end).ToList();
        if (found.Count > 0 && expected == "NAME") return [];  // GrowNames finishes a partial name
        if (found.Count > 0) return [new Span(start, found.Max(s => s.End), expected, 0.5)];
        return [new Span(start, end, expected, 0.5)];
    }

    /// <summary>Part of a name was found: grow it over the capitalised words right next to it that
    /// are not everyday English, so a garbled piece is not left behind.</summary>
    static List<Span> GrowNames(string text, List<Span> spans)
    {
        var words = NameWord.Matches(text).Select(m => (X: m.Index, Y: m.Index + m.Length)).ToList();
        bool Namey(int x, int y)
        {
            var w = new string(text[x..y].ToLowerInvariant().Where(c => c is >= 'a' and <= 'z').ToArray());
            return char.IsUpper(text[x]) && !Fuzzy.Common.Contains(w) && !Fuzzy.Stop.Contains(w) && !Fuzzy.DrugLike(w);
        }
        var outp = new List<Span>();
        foreach (var s in spans)
        {
            if (s.Label is not ("NAME" or "ADDRESS")) { outp.Add(s); continue; }
            int a = s.Start, b = s.End;
            foreach (var (x, y) in words)
                if ((x < a && a < y) || (x < b && b < y)) { a = Math.Min(a, x); b = Math.Max(b, y); }
            foreach (var (x, y) in words.Where(w => w.Y <= a).Reverse())
            {
                if (!Sep.IsMatch(text[y..a]) || !Namey(x, y)) break;
                a = x;
            }
            foreach (var (x, y) in words.Where(w => w.X >= b))
            {
                if (!Sep.IsMatch(text[b..x]) || !Namey(x, y)) break;
                b = y;
            }
            outp.Add(new Span(a, b, s.Label, s.Score));
        }
        return outp;
    }

    /// <summary>Drop everyday non-name words the name finder took in at either edge of a name.</summary>
    static (int, int) TrimNameEdges(string text, int a, int b)
    {
        // shortcut: the Python package also reads spaCy's part-of-speech tags here; this drops an
        // edge word that is a stop word, not a word, or an everyday word written in lower case.
        var toks = BertNerFinder.BasicTokens(text[a..b]).Select(t => (S: t.Start + a, E: t.End + a)).ToList();
        bool Drop((int S, int E) t)
        {
            var w = text[t.S..t.E];
            var lw = w.ToLowerInvariant();
            return Fuzzy.Stop.Contains(lw) || !Alpha.IsMatch(w) || (Fuzzy.Common.Contains(lw) && char.IsLower(w[0])) || Fuzzy.DrugLike(lw);
        }
        while (toks.Count > 0 && Drop(toks[0])) toks.RemoveAt(0);
        while (toks.Count > 0 && Drop(toks[^1])) toks.RemoveAt(toks.Count - 1);
        if (toks.Count == 0) return (a, a);
        return (Math.Max(a, toks[0].S), Math.Min(b, toks[^1].E));
    }

    static bool StreetOnly(string piece)
    {
        var words = Lower.Matches(piece.ToLowerInvariant()).Select(m => m.Value).ToList();
        return words.Count >= 2 && Rules.StreetWords.Contains(words[^1]) && !piece.Any(char.IsDigit);
    }

    /// <summary>The digits sit inside one identifier of 3+ letter-led parts joined by - or _.</summary>
    static bool InSlug(string text, int a, int b)
    {
        while (b > a && Edge.Contains(text[b - 1])) b--;
        foreach (Match m in Rules.Slug.Matches(text))
            if (m.Index <= a && b <= m.Index + m.Length && m.Value.Count(c => c is '-' or '_') >= 2) return true;
        return false;
    }

    static Span? Trim(string text, Span s)
    {
        int a = s.Start, b = s.End;
        while (a < b && Edge.Contains(text[a])) a++;
        while (b > a && Edge.Contains(text[b - 1])) b--;
        return b > a ? s with { Start = a, End = b } : null;
    }

    static List<Span> Merge(List<Span> spans)
    {
        var sorted = spans.OrderBy(s => s.Start).ThenBy(s => -(s.End - s.Start)).ToList();
        var outp = new List<Span>();
        foreach (var s in sorted)
        {
            if (outp.Count > 0 && s.Start < outp[^1].End)
            {
                var p = outp[^1];
                var pk = (Rules.Priority.GetValueOrDefault(p.Label), p.End - p.Start);
                var sk = (Rules.Priority.GetValueOrDefault(s.Label), s.End - s.Start);
                var win = pk.CompareTo(sk) >= 0 ? p : s;
                outp[^1] = new Span(p.Start, Math.Max(p.End, s.End), win.Label, Math.Max(p.Score, s.Score));
            }
            else outp.Add(s);
        }
        return outp;
    }
}
