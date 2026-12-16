using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PHIZero;

/// <summary>
/// Transcripts at rest: masked, sealed with the user's key (AES-256-GCM, the call id as associated
/// data), deleted after N days. Same file format as the Python TranscriptStore.
/// </summary>
public sealed class TranscriptStore
{
    static readonly Regex Safe = new(@"^[A-Za-z0-9_.\-]{1,96}$", RegexOptions.CultureInvariant);
    readonly string _dir;
    readonly byte[]? _key;
    readonly bool _encrypt;
    readonly TimeSpan _retention;
    readonly Lock _lock = new();

    public TranscriptStore(string directory, byte[]? key, int retentionDays, bool encrypt = true)
    {
        if (encrypt && key is null) throw new ArgumentException("encrypt is on but no key was given");
        _dir = directory;
        Directory.CreateDirectory(_dir);
        (_key, _encrypt, _retention) = (key, encrypt, TimeSpan.FromDays(retentionDays));
    }

    string PathOf(string callId) => Safe.IsMatch(callId)
        ? Path.Combine(_dir, callId + ".phz") : throw new ArgumentException("call_id must be a plain ID (letters, digits, _ . -)");

    /// <summary>Mask, then seal one turn. Only a caller's answer reads the agent's last question as context.</summary>
    public string Append(PHISession session, string role, string text)
    {
        var masked = session.Mask(text, role == "caller" ? null : "", "transcript");
        var rec = JsonSerializer.SerializeToUtf8Bytes(new { t = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0, role, text = masked });
        var blob = _encrypt ? Crypto.Seal(_key!, rec, Encoding.UTF8.GetBytes(session.Id)) : rec;
        lock (_lock) File.AppendAllText(PathOf(session.Id), Convert.ToBase64String(blob) + "\n");
        return masked;
    }

    public List<JsonElement> Read(string callId) => File.ReadAllLines(PathOf(callId)).Where(l => l.Length > 0).Select(l =>
    {
        var blob = Convert.FromBase64String(l);
        var raw = _encrypt ? Crypto.Open(_key!, blob, Encoding.UTF8.GetBytes(callId)) : blob;
        return JsonDocument.Parse(raw).RootElement.Clone();
    }).ToList();

    /// <summary>Delete transcripts older than the retention rule. Returns how many.</summary>
    public int Purge(DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        int n = 0;
        foreach (var p in Directory.EnumerateFiles(_dir, "*.phz"))
            if (now - File.GetLastWriteTimeUtc(p) > _retention) { File.Delete(p); n++; }
        return n;
    }
}
