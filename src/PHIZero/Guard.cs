using System.Collections;
using System.Text.Json;
using System.Text.RegularExpressions;
using PHIZero.Detection;

namespace PHIZero;

/// <summary>Text with PHI was headed somewhere the policy does not allow. Carries labels, never values.</summary>
public sealed class PHIBlockedException(string hop, IReadOnlyList<string> labels, string reason)
    : Exception($"{hop}: blocked [{string.Join(", ", labels.Distinct().Order(StringComparer.Ordinal))}] ({reason})")
{
    public string Hop { get; } = hop;
    public IReadOnlyList<string> Labels { get; } = labels;
    public string Reason { get; } = reason;
}

/// <summary>What a TTS engine gets for one LLM reply. Action: allowed | routed | blocked | clean.</summary>
public sealed record TtsRoute(string Text, string Engine, string Action, IReadOnlyList<string> Labels);

/// <summary>
/// The one object every adapter talks to.
/// <code>
/// var guard = new PHIGuard(Policy.Load("phizero.yaml"));
/// var s = guard.Session("call-42");
/// var masked = s.Mask(transcript, previousTurn: agentQuestion);   // -> LLM
/// var route = s.ForTts(llmReply, "cloud-tts");                    // -> TTS
/// </code>
/// </summary>
public sealed class PHIGuard
{
    readonly Dictionary<string, PHISession> _sessions = new();
    readonly Lock _lock = new();
    internal readonly List<(string Label, string Value)> Watched = new();

    public Policy Policy { get; }
    public Detector Detector { get; }
    public Ledger Ledger { get; }

    /// <summary>Where session vaults live: in this process by default, or a shared store
    /// (PHIZero.Redis) when several copies of the app serve the same calls.</summary>
    public IVaultStore VaultStore { get; }

    public PHIGuard(Policy policy, Detector? detector = null, Ledger? ledger = null, IVaultStore? vaultStore = null)
    {
        Policy = policy;
        Detector = detector ?? new Detector(policy.Detection);
        Ledger = ledger ?? new Ledger();
        VaultStore = vaultStore ?? new InMemoryVaultStore();
    }

    /// <summary>Values that may be said on any call today, e.g. the appointment list. A heard word
    /// that equals or sounds like one is masked, even on its first mention and when STT garbles it.</summary>
    public void Watch(string label, IEnumerable<string> values)
    {
        lock (_lock) Watched.AddRange(values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => (label, v)));
    }

    public PHISession Session(string sessionId)
    {
        lock (_lock)
        {
            if (!_sessions.TryGetValue(sessionId, out var s)) _sessions[sessionId] = s = new PHISession(this, sessionId);
            return s;
        }
    }

    /// <summary>Drop the session and purge its vault from the store (memory mode keeps tokens only for the call).</summary>
    public void EndSession(string sessionId)
    {
        lock (_lock) _sessions.Remove(sessionId);
        VaultStore.Purge(sessionId);
    }

    public List<string> AllVaultValues()
    {
        lock (_lock) return _sessions.Values.SelectMany(s => s.Vault.Values()).ToList();
    }

    internal List<(string, string)> WatchedCopy() { lock (_lock) return Watched.ToList(); }

    /// <summary>One-way scrub for logs and traces: every known or detected value -> [LABEL]. Runs
    /// the same full check as the last check before the LLM, again on its own output, until it
    /// finds nothing (at most 3 passes).</summary>
    public string Scrub(string text)
    {
        List<PHISession> sessions;
        lock (_lock) sessions = _sessions.Values.ToList();
        for (int pass = 0; pass < 3; pass++)
        {
            var spans = new List<Hit>();
            var bare = Text.Blank(text);
            foreach (var s in sessions)
            {
                spans.AddRange(s.Vault.FindKnown(bare).Select(h => new Hit(h.Start, h.End, s.Vault.LabelOf(h.Token) ?? "PHI")));
                spans.AddRange(s.WatchHits(bare).Select(h => new Hit(h.Start, h.End, h.Label)));
                if (s.NumberContext) spans.AddRange(PHISession.DigitRunSpans(bare));  // same digit masking as the model
            }
            if (sessions.Count == 0)
                spans.AddRange(Text.WatchFind(bare, WatchedCopy()).Select(h => new Hit(h.Start, h.End, h.Label)));
            spans.AddRange(Detector.Find(Text.Blank(text)).Select(sp => new Hit(sp.Start, sp.End, sp.Label)));
            var (outp, labels) = Text.Replace(text, spans, (lab, _) => $"[{lab}]");
            text = outp;
            if (labels.Count == 0) break;
        }
        return text;
    }
}

internal readonly record struct Hit(int Start, int End, string Label, string? Token = null);

/// <summary>One call or chat. Holds its own token vault.</summary>
public sealed class PHISession
{
    readonly List<(string Label, string Value)> _watched = new();
    readonly HashSet<string> _unsure = new();
    readonly Lock _lock = new();

    public PHIGuard Guard { get; }
    public string Id { get; }
    public Vault Vault { get; }
    public string? LastAgentTurn { get; private set; }
    public Policy Policy => Guard.Policy;

    internal PHISession(PHIGuard guard, string id) { Guard = guard; Id = id; Vault = new Vault(guard.VaultStore, id); }

    /// <summary>Like PHIGuard.Watch, for this session only (e.g. the record found by caller ID).</summary>
    public void Watch(string label, IEnumerable<string> values)
    {
        lock (_lock) _watched.AddRange(values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => (label, v)));
    }

    /// <summary>Words the STT was unsure of. A capitalised one that is not an everyday word is masked as a NAME.</summary>
    public void NoteUnsure(IEnumerable<string> words)
    {
        lock (_lock)
            foreach (var w in words)
                if (!string.IsNullOrEmpty(w)) _unsure.Add(w.Trim(' ', ',', '.', ';', ':', '!', '?', '"', '\''));
    }

    internal List<(int Start, int End, string Label, string Value)> WatchHits(string bare)
    {
        List<(string, string)> all;
        lock (_lock) all = Guard.WatchedCopy().Concat(_watched).ToList();
        return Text.WatchFind(bare, all);
    }

    static readonly Regex UnsureWord = new(@"^[A-Za-z][A-Za-z'\-]*$", RegexOptions.CultureInvariant);

    List<Hit> UnsureSpans(string bare)
    {
        var outp = new List<Hit>();
        List<string> words;
        lock (_lock) words = _unsure.ToList();
        foreach (var w in words)
        {
            var lw = w.ToLowerInvariant().Replace("'", "");  // "I'm" -> "im", a stop word
            var head = w.ToLowerInvariant().Split('\'')[0];    // "That's" -> "that"
            if (w.Length < 3 || !char.IsUpper(w[0]) || !UnsureWord.IsMatch(w) || Fuzzy.Common.Contains(lw) || Fuzzy.Stop.Contains(lw)
                || Fuzzy.DrugLike(lw) || (w.Contains('\'') && (Fuzzy.Common.Contains(head) || Fuzzy.Stop.Contains(head)))) continue;
            foreach (Match m in Regex.Matches(bare, $"(?<![A-Za-z]){Regex.Escape(w)}(?![A-Za-z])", RegexOptions.CultureInvariant))
                if (!Rules.MedicineSlot(bare, m.Index)) outp.Add(new Hit(m.Index, m.Index + m.Length, "NAME"));
        }
        return outp;
    }

    // ---- LLM hop ----

    /// <summary>Replace PHI with stable tokens. previousTurn is what the other speaker said just
    /// before: null means "use the last agent turn seen"; "" means "no context". engine: the policy engine the
    /// masked text goes to, kept on the ledger event so a report can count per vendor.</summary>
    public string Mask(string text, string? previousTurn = null, string hop = "llm", string? engine = null)
    {
        var prev = previousTurn ?? LastAgentTurn;
        var bare = Text.Blank(text);  // tokens already in the text are never re-masked
        var spans = Guard.Detector.Find(bare, prev).Select(s => new Hit(s.Start, s.End, s.Label)).ToList();
        // the caller's own flow (no explicit context, or the last agent turn): the number-ask window applies
        var callerTurn = previousTurn is null || previousTurn == LastAgentTurn;
        if ((callerTurn && NumberContext) || (!string.IsNullOrEmpty(prev) && NumberAsk.IsMatch(prev)))
        {
            var digits = DigitRunSpans(bare);
            spans.AddRange(digits);
            // a piece was said: the next caller turn may hold the next piece, so the window stays open
            if (digits.Count > 0 && callerTurn) lock (_lock) _sinceNumberAsk = 0;
        }
        spans.AddRange(Vault.FindKnown(bare).Select(h => new Hit(h.Start, h.End, Vault.LabelOf(h.Token) ?? "PHI", h.Token)));
        spans.AddRange(WatchHits(bare).Select(h => new Hit(h.Start, h.End, h.Label, Vault.TokenFor(h.Label, h.Value))));
        spans.AddRange(UnsureSpans(bare));
        var (outp, labels) = Text.Replace(text, spans, Vault.TokenFor);
        if (labels.Count > 0) Guard.Ledger.Add(hop, "masked", engine: engine, labels: labels, session: Id);
        return outp;
    }

    /// <summary>Mask only values the vault already knows (exact and sound-alike).</summary>
    public string MaskKnown(string text, string hop = "llm", string? engine = null)
    {
        var spans = Vault.FindKnown(Text.Blank(text)).Select(h => new Hit(h.Start, h.End, Vault.LabelOf(h.Token) ?? "PHI", h.Token)).ToList();
        var (outp, labels) = Text.Replace(text, spans, Vault.TokenFor);
        if (labels.Count > 0) Guard.Ledger.Add(hop, "masked", engine: engine, labels: labels, session: Id, reason: "found by the final check");
        return outp;
    }

    /// <summary>Remember what the agent said, so the next caller answer has context.</summary>
    public void NoteAgentTurn(string text)
    {
        LastAgentTurn = text;
        lock (_lock) _sinceNumberAsk = NumberAsk.IsMatch(text ?? "") ? 0 : _sinceNumberAsk + 1;
    }

    // v0.7: an agent turn that asks for a number, an ID or a date. The caller's answer, and the turn after it, may
    // hold the value in pieces ("0 1 8." then "1 5 9 0 8."); each piece is too short for the detector on its own.
    internal static readonly Regex NumberAsk = new(@"\b(?:numbers?|digits?|id|dob|date of birth|birth\s?date|born|phone|mrn|record|member|"
        + @"account|policy|ssn|social security|zip|postal code|code)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    int _sinceNumberAsk = 99;  // agent turns since the agent last asked for a number, an ID or a date

    /// <summary>True for the caller turn that answers an ask for a number, an ID or a date, and the turn after it:
    /// a caller often says a record number in pieces, so every 3+ digit run there is masked.</summary>
    public bool NumberContext { get { lock (_lock) return _sinceNumberAsk <= 1; } }

    /// <summary>Inside the number-ask window: every run of 2 or more digits, written or spoken ("zero eight"), as an
    /// ID_NUMBER span (the last piece of a split number is often two digits).</summary>
    internal static List<Hit> DigitRunSpans(string bare) =>
        Vault.NumRun.Matches(bare).Where(m => Vault.SpokenToDigits(m.Value).Length >= 2)
            .Select(m => new Hit(m.Index, m.Index + m.Value.TrimEnd(' ', ',', '.', '-', '/', '(', ')', '+').Length, "ID_NUMBER")).ToList();

    /// <summary>Throw PHIBlockedException if text still holds PHI and the engine may not have it.</summary>
    public void AssertClean(string text, string engine, string hop = "llm")
    {
        if (Policy.Engine(engine).PhiAllowed) return;
        var labels = Learn(text);
        if (labels.Count > 0)
        {
            Guard.Ledger.Add(hop, "blocked", engine, labels, "raw PHI to engine without phi_allowed", Id);
            throw new PHIBlockedException(hop, labels, $"engine '{engine}' is not allowed PHI");
        }
        Guard.Ledger.Add(hop, "allowed", engine, session: Id);
    }

    /// <summary>Add a value this session should treat as known PHI before anyone says it. Returns its token.</summary>
    public string Remember(string label, string value) => Vault.TokenFor(label, value);

    internal List<Hit> RawSpans(string text)
    {
        var bare = Text.Blank(text);
        var spans = Vault.FindKnown(bare).Select(h => new Hit(h.Start, h.End, Vault.LabelOf(h.Token) ?? "PHI")).ToList();
        spans.AddRange(WatchHits(bare).Select(h => new Hit(h.Start, h.End, h.Label)));
        spans.AddRange(Guard.Detector.Find(bare).Select(s => new Hit(s.Start, s.End, s.Label)));
        return spans;
    }

    /// <summary>Labels the full check finds (known values, watch lists, the detector).</summary>
    public List<string> RawLabels(string text) => RawSpans(text).Select(h => h.Label).ToList();

    static readonly Regex Gap3 = new(@"\s{3,}", RegexOptions.CultureInvariant);
    static readonly Regex AlNum = new("[A-Za-z0-9]", RegexOptions.CultureInvariant);

    /// <summary>Run the full check and keep every value it finds in the vault. Returns the labels found.</summary>
    public List<string> Learn(string text)
    {
        var bare = Text.Blank(text);
        var labels = Vault.FindKnown(bare).Select(h => Vault.LabelOf(h.Token) ?? "PHI").ToList();
        foreach (var (_, _, lab, v) in WatchHits(bare)) { labels.Add(lab); Vault.TokenFor(lab, v); }
        foreach (var s in Guard.Detector.Find(bare))
        {
            labels.Add(s.Label);
            foreach (var part0 in Gap3.Split(bare[s.Start..s.End]))  // a span may run over a blanked token
            {
                var part = part0.Trim(' ', ',', '.', ';', ':', '-', '\t', '\n');
                if (AlNum.IsMatch(part)) Vault.TokenFor(s.Label, part);
            }
        }
        return labels;
    }

    public string Unmask(string text) => Vault.Rehydrate(text);

    // ---- TTS hop ----

    /// <summary>Decide what a TTS engine gets for this LLM reply (which may hold tokens).</summary>
    public TtsRoute ForTts(string text, string engine)
    {
        var tokens = Vault.Token.Matches(text).Select(m => m.Value).Where(t => Vault.ValueOf(t) is not null).ToList();
        var labels = tokens.Select(t => Vault.LabelOf(t)!).ToList();
        var raw = RawLabels(text);
        var e = Policy.Engine(engine);
        var all = labels.Concat(raw).ToList();
        if (tokens.Count == 0 && raw.Count == 0)
        {
            Guard.Ledger.Add("tts", "allowed", engine, session: Id);
            return new TtsRoute(text, engine, "clean", []);
        }
        if (e.PhiAllowed)
        {
            Guard.Ledger.Add("tts", "rehydrated", engine, all, session: Id);
            return new TtsRoute(Vault.Rehydrate(text), engine, "allowed", all);
        }
        if (Policy.TtsOnPhi == "route_local" && !string.IsNullOrEmpty(Policy.LocalTts))
        {
            Guard.Ledger.Add("tts", "routed", Policy.LocalTts, all, $"{engine} not allowed PHI", Id);
            return new TtsRoute(Vault.Rehydrate(text), Policy.LocalTts, "routed", all);
        }
        if (raw.Count > 0) text = Mask(text, "", "tts", engine);
        var neutral = Vault.Token.Replace(text, m => Rules.Neutral.GetValueOrDefault(Vault.LabelOf(m.Value) ?? "", "that detail"));
        Guard.Ledger.Add("tts", "blocked", engine, all, "PHI spoken as neutral words", Id);
        return new TtsRoute(neutral, engine, "blocked", all);
    }

    /// <summary>For a streamed LLM reply: Push() each chunk, End() at the end; each returns the TTS
    /// routes for the whole sentences it could release (see <see cref="PHIZero.TtsStream.SentenceCut"/>).</summary>
    public TtsStream TtsStream(string engine) => new PHIZero.TtsStream(this, engine);

    // ---- tools ----

    /// <summary>Real values back only for labels this tool may get; raw PHI of other labels is blocked.
    /// Values may be strings, dictionaries, lists or JsonElements; other values pass unchanged.</summary>
    public IDictionary<string, object?> ToolArgs(string tool, IDictionary<string, object?> args)
    {
        var allow = Policy.Tools.TryGetValue(tool, out var cfg) ? cfg.AllowPhi.ToHashSet() : [];
        var hop = $"tool:{tool}";
        var bad = new List<string>();
        var given = new List<string>();
        object? Walk(object? v)
        {
            switch (v)
            {
                case string s:
                    bad.AddRange(RawLabels(s).Where(l => !allow.Contains(l)));
                    given.AddRange(Vault.Token.Matches(s).Select(m => Vault.LabelOf(m.Value)).Where(l => l is not null && allow.Contains(l)).Select(l => l!));
                    return Vault.Rehydrate(s, allow);
                case JsonElement { ValueKind: JsonValueKind.String } je:
                    return Walk(je.GetString());
                case IDictionary<string, object?> d:
                    return d.ToDictionary(kv => kv.Key, kv => Walk(kv.Value));
                case IList l:
                    return l.Cast<object?>().Select(Walk).ToList();
                default:
                    return v;
            }
        }
        var outp = (IDictionary<string, object?>)Walk(new Dictionary<string, object?>(args))!;
        if (bad.Count > 0)
        {
            Guard.Ledger.Add(hop, "blocked", labels: bad, reason: "PHI label not in tool allowlist", session: Id);
            throw new PHIBlockedException(hop, bad, $"tool '{tool}' may not receive [{string.Join(", ", bad.Distinct().Order(StringComparer.Ordinal))}]");
        }
        Guard.Ledger.Add(hop, given.Count > 0 ? "rehydrated" : "allowed", labels: given, session: Id);
        return outp;
    }

    /// <summary>Mask what a tool returns before it goes back into the LLM context.</summary>
    public object? ToolResult(string tool, object? result) => result switch
    {
        string s => Mask(s, "", $"tool:{tool}:result"),
        JsonElement { ValueKind: JsonValueKind.String } je => Mask(je.GetString()!, "", $"tool:{tool}:result"),
        IDictionary<string, object?> d => d.ToDictionary(kv => kv.Key, kv => ToolResult(tool, kv.Value)),
        IList l => l.Cast<object?>().Select(x => ToolResult(tool, x)).ToList(),
        _ => result,
    };
}

/// <summary>Streamed LLM text -> TTS routes, one per releasable piece (<see cref="PHISession.TtsStream"/>).</summary>
public sealed class TtsStream
{
    static readonly Regex SentenceEnd = new(@"[.!?](?:\s|$)|\n", RegexOptions.CultureInvariant);

    readonly PHISession _session;
    readonly string _engine;
    readonly System.Text.StringBuilder _buf = new();

    internal TtsStream(PHISession session, string engine) { _session = session; _engine = engine; }

    // A sentence that ends in a lone letter, a NATO word or a digit may be one piece of a value spelled
    // or read out over several sentences ("M. A. R.", "555. Then 301."): hold it for the next one.
    static readonly Regex Hold = new(@"(?:(?<![A-Za-z])[A-Za-z]|\b(?:" + string.Join("|", Rules.Nato.Keys.Select(Regex.Escape))
        + @"|zero|oh|one|two|three|four|five|six|seven|eight|nine)|\d)[.!?]?\s*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Characters; past this a held sentence is released anyway.</summary>
    public const int MaxHold = 400;

    /// <summary>Where a streamed buffer can be cut for one TTS route, or 0: after a sentence end with no
    /// token cut in half ("[PHO" "NE_1]"), and not after a sentence that may hold one piece of a spelled
    /// or split value, unless the buffer is longer than <see cref="MaxHold"/>. Same rule as
    /// phizero.guard.sentence_cut.</summary>
    public static int SentenceCut(string buf)
    {
        foreach (Match m in SentenceEnd.Matches(buf))
        {
            var head = buf[..(m.Index + m.Length)];
            if (head.Count(c => c == '[') != head.Count(c => c == ']')) continue;
            if (!Hold.IsMatch(head) || head.Length > MaxHold) return head.Length;
        }
        return 0;
    }

    public List<TtsRoute> Push(string chunk)
    {
        _buf.Append(chunk);
        var outp = new List<TtsRoute>();
        int cut;
        while ((cut = SentenceCut(_buf.ToString())) > 0)
        {
            var piece = _buf.ToString(0, cut);
            _buf.Remove(0, cut);
            if (!string.IsNullOrWhiteSpace(piece)) outp.Add(_session.ForTts(piece, _engine));
        }
        return outp;
    }

    public List<TtsRoute> End()
    {
        var piece = _buf.ToString();
        _buf.Clear();
        return string.IsNullOrWhiteSpace(piece) ? [] : [_session.ForTts(piece, _engine)];
    }
}

internal static class Text
{
    static readonly Regex Placeholder = new(@"\[[A-Z][A-Z_]*(?:_\d+)?\]", RegexOptions.CultureInvariant);

    /// <summary>Tokens ([NAME_1]) and scrub placeholders ([NAME]) -> spaces of the same length.</summary>
    public static string Blank(string text) => Placeholder.Replace(text, m => new string(' ', m.Length));

    public static bool ContainsToken(string text) => Vault.Token.IsMatch(text);

    /// <summary>Spans of text that equal or sound like a word of a watched value.</summary>
    public static List<(int Start, int End, string Label, string Value)> WatchFind(string text, List<(string Label, string Value)> watched)
    {
        if (watched.Count == 0) return [];
        var words = new Dictionary<string, (string, string)>();
        foreach (var (lab, v) in watched)
            foreach (var w in Fuzzy.SecretWords(v))
                if (!Fuzzy.Common.Contains(w)) words.TryAdd(w, (lab, v));
        return Fuzzy.Find(text, words).Select(h => (h.Start, h.End, h.Value.Item1, h.Value.Item2)).ToList();
    }

    /// <summary>Replace non-overlapping spans using make(label, value). Longest span wins; on a tie a
    /// value the vault already knows wins, so "Marisol" said alone gets the same token as before.</summary>
    public static (string Text, List<string> Labels) Replace(string text, IEnumerable<Hit> spans, Func<string, string, string> make)
    {
        var norm = spans.OrderBy(s => s.Start).ThenBy(s => -(s.End - s.Start)).ThenBy(s => s.Token is null ? 1 : 0).ToList();
        var keep = new List<Hit>();
        foreach (var s in norm)
        {
            if (keep.Count > 0 && s.Start < keep[^1].End)
            {
                if (s.End > keep[^1].End) keep[^1] = keep[^1] with { End = s.End, Token = null };
                continue;
            }
            keep.Add(s);
        }
        var sb = new System.Text.StringBuilder();
        var labels = new List<string>();
        int last = 0;
        foreach (var h in keep)
        {
            var piece = text[h.Start..h.End];
            if (Vault.Token.IsMatch(piece.Trim()) && Vault.Token.Match(piece.Trim()).Length == piece.Trim().Length) continue;
            sb.Append(text, last, h.Start - last);
            sb.Append(h.Token ?? make(h.Label, piece));
            labels.Add(h.Label);
            last = h.End;
        }
        sb.Append(text, last, text.Length - last);
        return (sb.ToString(), labels);
    }
}
