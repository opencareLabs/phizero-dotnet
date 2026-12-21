using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PHIZero;

/// <summary>
/// Token vault: real value &lt;-&gt; stable token, per session. The LLM sees "[PHONE_1]"; the
/// vault puts the real number back afterwards. The same value always gets the same token.
/// </summary>
public sealed class Vault
{
    public static readonly Regex Token = new(@"\[([A-Z][A-Z_]*)_(\d+)\]", RegexOptions.CultureInvariant);
    internal static readonly Regex NumRun = new(
        @"(?:(?:\b(?:zero|oh|one|two|three|four|five|six|seven|eight|nine|double|triple)\b|\d)[\s,.\-/()+]*)+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex DigitWord = new(@"double|triple|zero|oh|one|two|three|four|five|six|seven|eight|nine|\d",
        RegexOptions.CultureInvariant);
    static readonly Regex NonAlnum = new("[^a-z0-9]+", RegexOptions.CultureInvariant);
    static readonly Dictionary<string, string> WordNum = new()
    {
        ["zero"] = "0", ["oh"] = "0", ["one"] = "1", ["two"] = "2", ["three"] = "3", ["four"] = "4",
        ["five"] = "5", ["six"] = "6", ["seven"] = "7", ["eight"] = "8", ["nine"] = "9",
    };
    static readonly HashSet<string> LooseLabels = ["NAME", "ADDRESS", "LOCATION", "EMPLOYER"];
    static readonly byte[] Aad = "phizero-vault-v1"u8.ToArray();

    readonly IVaultStore _store;
    readonly string _session;
    // Entries never change once made, so a copy may keep the ones it has seen; FindKnown and
    // Items read the store each time, so tokens made by another copy of the app are seen too.
    readonly Dictionary<string, VaultEntry> _byToken = new();
    readonly Dictionary<string, string> _byCanon = new();
    readonly Lock _lock = new();

    /// <summary>A vault of its own, in this process (the default).</summary>
    public Vault() : this(new InMemoryVaultStore(), "vault") { }

    /// <summary>The vault of one session, kept in <paramref name="store"/> (e.g. a shared
    /// <c>RedisVaultStore</c> from PHIZero.Redis, so every copy of the app sees the same tokens).</summary>
    public Vault(IVaultStore store, string sessionId)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _session = sessionId ?? throw new ArgumentNullException(nameof(sessionId));
    }

    public int Count => Entries().Count;

    List<VaultEntry> Entries()
    {
        var all = _store.Entries(_session).ToList();
        lock (_lock)
            foreach (var e in all)
            {
                _byToken[e.Token] = e;
                _byCanon.TryAdd(Canon(e.Value), e.Token);
            }
        return all;
    }

    VaultEntry? Entry(string token)
    {
        lock (_lock) if (_byToken.TryGetValue(token, out var e)) return e;
        if (!Token.IsMatch(token)) return null;
        Entries();  // made by another copy since we last looked?
        lock (_lock) return _byToken.GetValueOrDefault(token);
    }

    public static string SpokenToDigits(string s)
    {
        var sb = new StringBuilder();
        int mult = 1;
        foreach (Match m in DigitWord.Matches(s.ToLowerInvariant()))
        {
            var w = m.Value;
            if (w == "double") mult = 2;
            else if (w == "triple") mult = 3;
            else
            {
                var d = WordNum.GetValueOrDefault(w, w);
                for (int i = 0; i < mult; i++) sb.Append(d);
                mult = 1;
            }
        }
        return sb.ToString();
    }

    public static string Canon(string value)
    {
        var d = SpokenToDigits(value);
        if (d.Length >= 4) return "#" + d;
        return NonAlnum.Replace(value.ToLowerInvariant(), " ").Trim();
    }

    public string TokenFor(string label, string value)
    {
        var key = Canon(value);
        lock (_lock) if (_byCanon.TryGetValue(key, out var tok)) return tok;
        var e = _store.TokenFor(_session, label, key, value.Trim());  // atomic in the store
        lock (_lock)
        {
            _byToken[e.Token] = e;
            _byCanon.TryAdd(key, e.Token);
        }
        return e.Token;
    }

    public string? LabelOf(string token) => Entry(token)?.Label;
    public string? ValueOf(string token) => Entry(token)?.Value;
    public List<string> Values() => Entries().Select(e => e.Value).ToList();

    /// <summary>(token, value, label) for every entry.</summary>
    public List<(string Token, string Value, string Label)> Items() => Entries().Select(e => (e.Token, e.Value, e.Label)).ToList();

    /// <summary>Put real values back. With allowLabels, only those labels come back. A SECRET (v0.8) comes
    /// back only when allowLabels names it (a tool whose allow_phi lists SECRET).</summary>
    public string Rehydrate(string text, IReadOnlySet<string>? allowLabels = null) => Token.Replace(text, m =>
    {
        if (Entry(m.Value) is not { } e) return m.Value;
        if (allowLabels is not null && !allowLabels.Contains(e.Label)) return m.Value;
        if (e.Label == "SECRET" && allowLabels is null) return m.Value;
        return e.Value;
    });

    /// <summary>Spans of values this vault already holds: (start, end, token). Catches a value said
    /// again later, written differently, first or last names alone, and sound-alike names.</summary>
    public List<(int Start, int End, string Token)> FindKnown(string text)
    {
        var hits = new List<(int, int, string)>();
        var entries = Entries();
        var canon = entries.Select(e => KeyValuePair.Create(Canon(e.Value), e.Token)).DistinctBy(kv => kv.Key).ToList();
        var labels = entries.ToDictionary(e => e.Token, e => e.Label);
        var digitKeys = canon.Where(kv => kv.Key.StartsWith('#')).Select(kv => (D: kv.Key[1..], Tok: kv.Value)).ToList();
        if (digitKeys.Count > 0)
        {
            var runs = Spelled.DigitRuns(text);
            foreach (var r in runs)  // one run alone: also a part of a value ("210 4491")
                if (r.Text.Length >= 6 && digitKeys.FirstOrDefault(k => k.D.Contains(r.Text, StringComparison.Ordinal)).Tok is { } t)
                    hits.Add((r.Start, r.End, t));
                // v0.7: a short value the vault learned (a piece of a number split across phone turns) said again
                else if (r.Text.Length >= 2 && digitKeys.FirstOrDefault(k => k.D == r.Text).Tok is { } st)
                    hits.Add((r.Start, r.End, st));
            // one run, or neighbouring runs joined ("555. Then 301. Then 6613."), forwards or backwards
            foreach (var (i, j, tok) in Spelled.Matches(runs, d =>
                         d.Length >= 4 ? digitKeys.FirstOrDefault(k => Spelled.HoldsValue(d, k.D)).Tok : null))
                for (int k = i; k <= j; k++) hits.Add((runs[k].Start, runs[k].End, tok));
        }
        var known = new Dictionary<string, string>();
        foreach (var (key, tok) in canon)
            if (!key.StartsWith('#'))
                foreach (var w in key.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    if (w.Length >= Rules.SpelledMinWord && w.All(char.IsAsciiLetter)) known.TryAdd(w, tok);
        if (known.Count > 0)
        {
            // spelled letter by letter or in the NATO alphabet, maybe split over sentences or reversed
            var lruns = Spelled.LetterRuns(text);
            foreach (var (i, j, tok) in Spelled.Matches(lruns, acc =>
                         known.FirstOrDefault(w => Spelled.HoldsValue(acc, w.Key)).Value))
                for (int k = i; k <= j; k++) hits.Add((lruns[k].Start, lruns[k].End, tok));
            foreach (var r in Spelled.ReversedWords(text))  // "losiram"
                if (known.TryGetValue(r.Text, out var kt) && !Fuzzy.Common.Contains(r.Text)) hits.Add((r.Start, r.End, kt));
        }
        foreach (var (key, tok) in canon)
        {
            if (key.StartsWith('#')) continue;
            var words = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            var pats = new List<(string P, RegexOptions O)>
                { (string.Join(@"[\W_]+", words.Select(Regex.Escape)), RegexOptions.IgnoreCase) };
            if (labels.GetValueOrDefault(tok) == "NAME")
                foreach (var w in words.Where(w => w.Length >= 4))
                    // an everyday word ("Mark", "Rose") counts as the name only when capitalised
                    pats.Add(Fuzzy.Common.Contains(w)
                        ? (Regex.Escape(char.ToUpperInvariant(w[0]) + w[1..]), RegexOptions.None)
                        : (Regex.Escape(w), RegexOptions.IgnoreCase));
            foreach (var (p, o) in pats)
                foreach (Match m in Regex.Matches(text, $"(?<![A-Za-z0-9]){p}(?![A-Za-z0-9])", o | RegexOptions.CultureInvariant))
                    hits.Add((m.Index, m.Index + m.Length, tok));
        }
        hits.AddRange(Fuzzy.Find(text, LooseWords(entries)));
        return hits;
    }

    static Dictionary<string, string> LooseWords(List<VaultEntry> entries)
    {
        var outp = new Dictionary<string, string>();
        foreach (var e in entries)
            if (LooseLabels.Contains(e.Label))
                foreach (var w in Fuzzy.SecretWords(e.Value))
                    if (!Fuzzy.Common.Contains(w)) outp.TryAdd(w, e.Token);
        return outp;
    }

    // ---- persistence (encrypted only, AES-256-GCM) ----

    public void Save(string path, byte[] key)
    {
        var entries = Entries();
        var count = entries.GroupBy(e => e.Label)
            .ToDictionary(g => g.Key, g => g.Max(e => int.Parse(Token.Match(e.Token).Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)));
        var json = JsonSerializer.Serialize(new
        {
            values = entries.ToDictionary(e => e.Token, e => e.Value),
            labels = entries.ToDictionary(e => e.Token, e => e.Label),
            count,
        });
        File.WriteAllBytes(path, Crypto.Seal(key, Encoding.UTF8.GetBytes(json), Aad));
    }

    public static Vault Load(string path, byte[] key)
    {
        var doc = JsonDocument.Parse(Crypto.Open(key, File.ReadAllBytes(path), Aad)).RootElement;
        var labels = doc.GetProperty("labels").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        var entries = doc.GetProperty("values").EnumerateObject()
            .Select(p => new VaultEntry(p.Name, p.Value.GetString()!, labels[p.Name])).ToList();
        var count = doc.GetProperty("count").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32());
        var store = new InMemoryVaultStore();
        store.Restore("vault", entries, count);
        return new Vault(store, "vault");
    }
}

/// <summary>One vault entry: the token the LLM sees, the real value, its label.</summary>
public sealed record VaultEntry(string Token, string Value, string Label);

/// <summary>
/// Where vault entries live. The default, <see cref="InMemoryVaultStore"/>, keeps them in this
/// process. When several copies of an app serve the same calls (behind a load balancer), give every
/// copy the same shared store (PHIZero.Redis: <c>RedisVaultStore</c>) so a token made by one copy
/// is put back by another.
/// </summary>
public interface IVaultStore
{
    /// <summary>The entry for this value in this session: the one already made for the same
    /// <paramref name="canon"/> form, or a new one with the next number for <paramref name="label"/>.
    /// Must be atomic across every copy that shares the store.</summary>
    VaultEntry TokenFor(string sessionId, string label, string canon, string value);

    /// <summary>Every entry of the session, oldest first.</summary>
    IReadOnlyList<VaultEntry> Entries(string sessionId);

    /// <summary>Forget the session (called by <see cref="PHIGuard.EndSession"/>).</summary>
    void Purge(string sessionId);
}

/// <summary>Vault entries in this process (the default store).</summary>
public sealed class InMemoryVaultStore : IVaultStore
{
    sealed class S
    {
        public readonly Dictionary<string, VaultEntry> ByCanon = new();
        public readonly List<VaultEntry> Entries = new();
        public readonly Dictionary<string, int> Count = new();
    }

    readonly Dictionary<string, S> _sessions = new();
    readonly Lock _lock = new();

    public VaultEntry TokenFor(string sessionId, string label, string canon, string value)
    {
        lock (_lock)
        {
            if (!_sessions.TryGetValue(sessionId, out var s)) _sessions[sessionId] = s = new S();
            if (s.ByCanon.TryGetValue(canon, out var e)) return e;
            int n = s.Count.GetValueOrDefault(label) + 1;
            s.Count[label] = n;
            e = new VaultEntry($"[{label}_{n}]", value, label);
            s.ByCanon[canon] = e;
            s.Entries.Add(e);
            return e;
        }
    }

    public IReadOnlyList<VaultEntry> Entries(string sessionId)
    {
        lock (_lock) return _sessions.TryGetValue(sessionId, out var s) ? s.Entries.ToList() : [];
    }

    public void Purge(string sessionId) { lock (_lock) _sessions.Remove(sessionId); }

    internal void Restore(string sessionId, IEnumerable<VaultEntry> entries, IReadOnlyDictionary<string, int> count)
    {
        lock (_lock)
        {
            var s = _sessions[sessionId] = new S();
            foreach (var e in entries) { s.Entries.Add(e); s.ByCanon[Vault.Canon(e.Value)] = e; }
            foreach (var (k, v) in count) s.Count[k] = v;
        }
    }
}

/// <summary>AES-256-GCM: "PHZ1" + nonce (12) + ciphertext + tag (16). Same layout and key
/// format (urlsafe base64) as the Python package, so either can read the other's files.</summary>
public static class Crypto
{
    static readonly byte[] Magic = "PHZ1"u8.ToArray();

    /// <summary>A new random 256-bit key, urlsafe base64. Store it in your secret manager.</summary>
    public static string GenerateKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_');

    public static byte[] DecodeKey(string raw)
    {
        byte[] k;
        try { k = Convert.FromBase64String(raw.Trim().Replace('-', '+').Replace('_', '/')); }
        catch (FormatException e) { throw new InvalidOperationException("key is not valid base64", e); }
        return k.Length == 32 ? k : throw new InvalidOperationException("key must be 32 bytes (AES-256)");
    }

    public static byte[] KeyFromEnv(string name)
    {
        var v = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(v))
            throw new InvalidOperationException($"environment variable {name} is not set; run `phizero keygen` and store the key safely");
        return DecodeKey(v);
    }

    public static byte[] Seal(byte[] key, byte[] data, byte[] aad)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ct = new byte[data.Length];
        var tag = new byte[16];
        using var g = new AesGcm(key, 16);
        g.Encrypt(nonce, data, ct, tag, aad);
        return [.. Magic, .. nonce, .. ct, .. tag];
    }

    public static byte[] Open(byte[] key, byte[] blob, byte[] aad)
    {
        if (blob.Length < 32 || !blob.AsSpan(0, 4).SequenceEqual(Magic)) throw new InvalidDataException("not a PHIZero sealed blob");
        var nonce = blob[4..16];
        var tag = blob[^16..];
        var ct = blob[16..^16];
        var pt = new byte[ct.Length];
        using var g = new AesGcm(key, 16);
        g.Decrypt(nonce, ct, tag, pt, aad);
        return pt;
    }
}
