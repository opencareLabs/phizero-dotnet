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
    static readonly HashSet<string> LooseLabels = ["NAME", "ADDRESS", "LOCATION"];
    static readonly byte[] Aad = "phizero-vault-v1"u8.ToArray();

    readonly Dictionary<string, string> _byCanon = new();
    readonly Dictionary<string, string> _values = new();
    readonly Dictionary<string, string> _labels = new();
    readonly Dictionary<string, int> _count = new();
    readonly Lock _lock = new();

    public int Count { get { lock (_lock) return _values.Count; } }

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
        lock (_lock)
        {
            if (_byCanon.TryGetValue(key, out var tok)) return tok;
            int n = _count.GetValueOrDefault(label) + 1;
            _count[label] = n;
            tok = $"[{label}_{n}]";
            _byCanon[key] = tok;
            _values[tok] = value.Trim();
            _labels[tok] = label;
            return tok;
        }
    }

    public string? LabelOf(string token) { lock (_lock) return _labels.GetValueOrDefault(token); }
    public string? ValueOf(string token) { lock (_lock) return _values.GetValueOrDefault(token); }
    public List<string> Values() { lock (_lock) return _values.Values.ToList(); }

    /// <summary>(token, value, label) for every entry.</summary>
    public List<(string Token, string Value, string Label)> Items()
    {
        lock (_lock) return _values.Select(kv => (kv.Key, kv.Value, _labels[kv.Key])).ToList();
    }

    /// <summary>Put real values back. With allowLabels, only those labels come back.</summary>
    public string Rehydrate(string text, IReadOnlySet<string>? allowLabels = null) => Token.Replace(text, m =>
    {
        lock (_lock)
        {
            if (!_values.TryGetValue(m.Value, out var v)) return m.Value;
            if (allowLabels is not null && !allowLabels.Contains(_labels[m.Value])) return m.Value;
            return v;
        }
    });

    /// <summary>Spans of values this vault already holds: (start, end, token). Catches a value said
    /// again later, written differently, first or last names alone, and sound-alike names.</summary>
    public List<(int Start, int End, string Token)> FindKnown(string text)
    {
        var hits = new List<(int, int, string)>();
        List<KeyValuePair<string, string>> canon;
        Dictionary<string, string> labels;
        lock (_lock) { canon = _byCanon.ToList(); labels = new(_labels); }
        var digitKeys = canon.Where(kv => kv.Key.StartsWith('#')).Select(kv => (D: kv.Key[1..], Tok: kv.Value)).ToList();
        if (digitKeys.Count > 0)
        {
            foreach (Match m in NumRun.Matches(text))
            {
                var d = SpokenToDigits(m.Value);
                foreach (var (kd, tok) in digitKeys)
                {
                    if (d.Length >= 4 && (d.Contains(kd) || (d.Length >= 6 && kd.Contains(d))))
                    {
                        hits.Add((m.Index, m.Index + m.Value.TrimEnd(' ', ',', '.', '-', '/', '(', ')', '+').Length, tok));
                        break;
                    }
                }
            }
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
        hits.AddRange(Fuzzy.Find(text, LooseWords()));
        return hits;
    }

    Dictionary<string, string> LooseWords()
    {
        var outp = new Dictionary<string, string>();
        lock (_lock)
            foreach (var (tok, val) in _values)
                if (LooseLabels.Contains(_labels[tok]))
                    foreach (var w in Fuzzy.SecretWords(val))
                        if (!Fuzzy.Common.Contains(w)) outp.TryAdd(w, tok);
        return outp;
    }

    // ---- persistence (encrypted only, AES-256-GCM) ----

    public void Save(string path, byte[] key)
    {
        string json;
        lock (_lock) json = JsonSerializer.Serialize(new { values = _values, labels = _labels, count = _count });
        File.WriteAllBytes(path, Crypto.Seal(key, Encoding.UTF8.GetBytes(json), Aad));
    }

    public static Vault Load(string path, byte[] key)
    {
        var doc = JsonDocument.Parse(Crypto.Open(key, File.ReadAllBytes(path), Aad)).RootElement;
        var v = new Vault();
        foreach (var p in doc.GetProperty("values").EnumerateObject()) v._values[p.Name] = p.Value.GetString()!;
        foreach (var p in doc.GetProperty("labels").EnumerateObject()) v._labels[p.Name] = p.Value.GetString()!;
        foreach (var p in doc.GetProperty("count").EnumerateObject()) v._count[p.Name] = p.Value.GetInt32();
        foreach (var (tok, val) in v._values) v._byCanon[Canon(val)] = tok;
        return v;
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
