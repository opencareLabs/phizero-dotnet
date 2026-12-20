// Shared vault proof: two app copies, one Redis-compatible server, fake values only. Counts only, never values.
// The same steps as tools/vault_proof.py in opencareLabs/phizero.
//
//   docker run -d -p 6390:6379 valkey/valkey:8-alpine
//   PHIZERO_TEST_REDIS=127.0.0.1:6390 PHIZERO_NER_MODEL=<models/bert-base-NER> \
//     dotnet run --project tools/vault-proof -- docs/proof/evidence-v06/shared-vault-dotnet.json
using System.Diagnostics;
using System.Text.Json;
using PHIZero;
using PHIZero.Redis;
using StackExchange.Redis;

const string Prefix = "phzproof";
var ttl = TimeSpan.FromSeconds(300);
var addr = Environment.GetEnvironmentVariable("PHIZERO_TEST_REDIS") ?? throw new InvalidOperationException("set PHIZERO_TEST_REDIS");
var outPath = args.Length > 0 ? args[0] : "shared-vault-dotnet.json";
var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

ThreadPool.GetMinThreads(out var workers, out var io);
ThreadPool.SetMinThreads(Math.Max(workers, 64), io);
using var c1 = ConnectionMultiplexer.Connect(addr + ",allowAdmin=true");
using var c2 = ConnectionMultiplexer.Connect(addr);
var server = c1.GetServer(c1.GetEndPoints()[0]);
var db = c1.GetDatabase();
var key = Crypto.DecodeKey(Crypto.GenerateKey());
RedisVaultStore Store(IConnectionMultiplexer c, byte[] k) => new(c.GetDatabase(), k, ttl, Prefix);
var policy = Policy.Load(Path.Combine(root, "examples", "policy.yaml"));
var detector = new PHIGuard(policy).Detector;
var a = new PHIGuard(policy, detector, vaultStore: Store(c1, key));
var b = new PHIGuard(policy, detector, vaultStore: Store(c2, key));

// a fake call (patient 0 of spec/fake-patients.yaml): copy A masks the caller, copy B puts the values back
string first = "Marisol", last = "Quentaro", mrn = "01815908", phone = "5553016613", member = "ZX860913909";
var call = "call-" + Guid.NewGuid().ToString("N");
var sa = a.Session(call);
var sb = b.Session(call);
(string Q, string Said)[] turns =
[
    ("Who am I speaking with?", $"My name is {first} {last}."),
    ("And your medical record number?", $"It is {string.Join(' ', mrn.ToCharArray())}."),
    ("What is the best phone number for you?", $"{string.Join(' ', phone.ToCharArray())}."),
    ("And your insurance member ID?", $"It is {member}."),
];
var masked = new List<string>();
foreach (var (q, said) in turns)
{
    sa.NoteAgentTurn(q);
    masked.Add(sa.Mask(said));
}
var tokens = masked.SelectMany(m => System.Text.RegularExpressions.Regex.Matches(m, @"\[[A-Z_]+_\d+\]").Select(x => x.Value))
    .Distinct().Order().ToList();
var back = sb.Unmask("Thanks " + string.Join(", ", tokens) + ".");
List<Secret> secrets = [new(first, "NAME"), new(last, "NAME"), new(mrn, "MRN"), new(phone, "PHONE"), new(member, "MEMBER_ID")];
var inMasked = LeakScan.ScanText(string.Join("\n", masked), secrets).Count;
var restored = LeakScan.ScanText(back, secrets).Count;

// 40 fake names, both copies at once, opposite order
var call2 = call + "-x";
var names = Enumerable.Range(0, 40).Select(i => $"Fakename{i:D2} Testperson").ToList();
var ta = new string[names.Count];
var tb = new string[names.Count];
var p = new ParallelOptions { MaxDegreeOfParallelism = 4 };
Parallel.Invoke(
    () => Parallel.For(0, names.Count, p, i => ta[i] = new Vault(a.VaultStore, call2).TokenFor("NAME", names[i])),
    () => Parallel.For(0, names.Count, p, i => tb[i] = new Vault(b.VaultStore, call2).TokenFor("NAME", names[names.Count - 1 - i])));
var matched = ta.Zip(tb.Reverse()).Count(x => x.First == x.Second);

// what the server holds
var keys = server.Keys(pattern: Prefix + ":*").ToList();
var raw = string.Join("\n", keys.SelectMany(k => db.HashGetAll(k)).Select(h => h.Name + "=" + h.Value)) + "\n" + string.Join("\n", keys);
string[] plain = [first + " " + last, first, last, mrn, phone, member, call, names[0], names[1], names[2]];
var plainFound = plain.Count(x => raw.Contains(x));
// sealed bytes are random: a short digit run there is chance, so only whole values (exact, sound-alike) count
var scanFound = LeakScan.ScanTextDetail(raw, [.. secrets, .. names.Select(n => new Secret(n, "NAME"))]).Count(kv => kv.Value != "fragment");
var withTtl = keys.Count(k => db.KeyTimeToLive(k) is { } t && t > TimeSpan.Zero && t <= ttl);

// another key finds nothing; a sealed value moved into another session does not open there
var otherKeyEntries = Store(c1, Crypto.DecodeKey(Crypto.GenerateKey())).Entries(call).Count;
var other = "call-" + Guid.NewGuid().ToString("N");
var before = server.Keys(pattern: Prefix + ":*").Select(k => k.ToString()).ToHashSet();
a.VaultStore.TokenFor(other, "NAME", "zz", "Placeholder Person");
var src = keys.First(k => k.ToString().EndsWith(":v"));
var dst = server.Keys(pattern: Prefix + ":*").Select(k => k.ToString()).First(k => k.EndsWith(":v") && !before.Contains(k));
db.HashSet(dst, "[NAME_9]", db.HashGetAll(src)[0].Value);
var movedOpened = 1;
try { a.VaultStore.Entries(other); } catch (System.Security.Cryptography.CryptographicException) { movedOpened = 0; }
a.VaultStore.Purge(other);

b.EndSession(call);
a.EndSession(call2);
var left = keys.Count(k => db.KeyExists(k));

var info = server.Info("server").SelectMany(g => g).ToDictionary(x => x.Key, x => x.Value);
var commit = Process.Start(new ProcessStartInfo("git", $"-C \"{root}\" rev-parse --short HEAD") { RedirectStandardOutput = true })!
    .StandardOutput.ReadToEnd().Trim();
var res = new
{
    about = "tools/vault-proof: two PHIGuard copies, each with its own connection to one server. Counts only.",
    date_utc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
    phizero = "dotnet",
    commit,
    server = $"{info.GetValueOrDefault("server_name", "redis")} {info.GetValueOrDefault("valkey_version", info.GetValueOrDefault("redis_version", ""))}",
    copies = 2,
    call = new { caller_turns = turns.Length, values = secrets.Count, values_in_masked_text = inMasked, tokens_made_by_a = tokens.Count, values_put_back_by_b = restored },
    concurrent = new { values = names.Count, tokens_matched = matched, distinct_tokens = ta.Distinct().Count() },
    server_content = new { keys = keys.Count, plain_values_found = plainFound, leak_scan_found = scanFound, keys_with_ttl = withTtl, ttl_s = (int)ttl.TotalSeconds },
    other_key_entries = otherKeyEntries,
    moved_value_opened = movedOpened,
    keys_left_after_end_session = left,
};
var json = JsonSerializer.Serialize(res, new JsonSerializerOptions { WriteIndented = true });
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
File.WriteAllText(outPath, json + "\n");
Console.WriteLine(json);
