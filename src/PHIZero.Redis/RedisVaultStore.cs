using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StackExchange.Redis;

namespace PHIZero.Redis;

/// <summary>
/// A shared vault store on any Redis-compatible server, for an app that runs as several copies:
/// <code>
/// var redis = ConnectionMultiplexer.Connect(Environment.GetEnvironmentVariable("REDIS")!);
/// var store = new RedisVaultStore(redis.GetDatabase(), Crypto.KeyFromEnv("PHIZERO_VAULT_KEY"), TimeSpan.FromHours(2));
/// var guard = new PHIGuard(policy, vaultStore: store);
/// </code>
/// What the server holds, per session: three hashes under one hash slot
/// (<c>phz:{s}:c</c>, <c>:v</c>, <c>:n</c>, where s is a keyed hash of the session id).
/// <list type="bullet">
/// <item><c>:c</c> keyed hash (HMAC-SHA-256) of the value's canonical form -> token. The plain form is never stored.</item>
/// <item><c>:v</c> token -> order number and the value and label, sealed with AES-256-GCM; the session is the
/// associated data, so a sealed value copied into another session does not open.</item>
/// <item><c>:n</c> label -> last token number, and the order counter.</item>
/// </list>
/// The sealing key and the hashing key are derived (HKDF-SHA-256) from your 32-byte key; keep that
/// key in a secret manager, not next to the server. A new token is made by one server-side script, so
/// two copies asking at once get the same token. Every write sets the session's time to live
/// (<paramref name="ttl"/>); <see cref="Purge"/> (from PHIGuard.EndSession) deletes it at once.
/// </summary>
public sealed class RedisVaultStore : IVaultStore
{
    const string Script = """
        local t = redis.call('HGET', KEYS[1], ARGV[1])
        if not t then
          local n = redis.call('HINCRBY', KEYS[3], ARGV[2], 1)
          local seq = redis.call('HINCRBY', KEYS[3], '_seq', 1)
          t = '[' .. ARGV[2] .. '_' .. n .. ']'
          redis.call('HSET', KEYS[1], ARGV[1], t)
          redis.call('HSET', KEYS[2], t, seq .. '|' .. ARGV[3])
        end
        for i = 1, 3 do redis.call('PEXPIRE', KEYS[i], ARGV[4]) end
        return {t, redis.call('HGET', KEYS[2], t)}
        """;

    readonly IDatabase _db;
    readonly byte[] _seal;
    readonly byte[] _mac;
    readonly long _ttlMs;
    readonly string _prefix;

    /// <param name="db">The database (any Redis-compatible server that runs Lua scripts).</param>
    /// <param name="key">32 bytes (AES-256), e.g. <c>Crypto.KeyFromEnv("PHIZERO_VAULT_KEY")</c>.</param>
    /// <param name="ttl">How long a session's entries live after its last new value.</param>
    /// <param name="prefix">Key prefix, for a server shared with other data.</param>
    public RedisVaultStore(IDatabase db, byte[] key, TimeSpan ttl, string prefix = "phz")
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        if (key is not { Length: 32 }) throw new ArgumentException("key must be 32 bytes (AES-256)", nameof(key));
        if (ttl <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(ttl), "a session must expire");
        _seal = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, info: "phizero-redis-vault-seal-v1"u8.ToArray());
        _mac = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, info: "phizero-redis-vault-mac-v1"u8.ToArray());
        _ttlMs = (long)ttl.TotalMilliseconds;
        _prefix = prefix;
    }

    string Hash(string s) => Convert.ToHexStringLower(HMACSHA256.HashData(_mac, Encoding.UTF8.GetBytes(s)));

    RedisKey[] Keys(string sessionId)
    {
        var s = $"{_prefix}:{{{Hash("session:" + sessionId)[..32]}}}";
        return [s + ":c", s + ":v", s + ":n"];
    }

    static byte[] Aad(RedisKey[] keys) => Encoding.UTF8.GetBytes("phizero-redis-vault-v1|" + keys[1]);

    public VaultEntry TokenFor(string sessionId, string label, string canon, string value)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(label, "^[A-Z][A-Z_]*$"))
            throw new ArgumentException("label must be upper-case letters and _", nameof(label));
        var keys = Keys(sessionId);
        var sealedValue = Convert.ToBase64String(Crypto.Seal(_seal,
            JsonSerializer.SerializeToUtf8Bytes(new Sealed(value, label)), Aad(keys)));
        var r = (RedisResult[])_db.ScriptEvaluate(Script, keys,
            [Hash("canon:" + canon), label, sealedValue, _ttlMs])!;
        return Open((string)r[0]!, (string)r[1]!, keys).Entry;
    }

    public IReadOnlyList<VaultEntry> Entries(string sessionId)
    {
        var keys = Keys(sessionId);
        return _db.HashGetAll(keys[1]).Select(h => Open(h.Name!, h.Value!, keys))
            .OrderBy(x => x.Seq).Select(x => x.Entry).ToList();
    }

    public void Purge(string sessionId) => _db.KeyDelete(Keys(sessionId));

    (long Seq, VaultEntry Entry) Open(string token, string stored, RedisKey[] keys)
    {
        var bar = stored.IndexOf('|');
        var s = JsonSerializer.Deserialize<Sealed>(Crypto.Open(_seal, Convert.FromBase64String(stored[(bar + 1)..]), Aad(keys)))!;
        if (!token.StartsWith("[" + s.L + "_", StringComparison.Ordinal))
            throw new CryptographicException("vault entry does not match its token");
        return (long.Parse(stored[..bar], System.Globalization.CultureInfo.InvariantCulture), new VaultEntry(token, s.V, s.L));
    }

    sealed record Sealed(string V, string L);
}
