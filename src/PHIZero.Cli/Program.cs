using System.Text.Json;
using System.Text.Json.Nodes;
using PHIZero;

// phizero check | report | keygen   (same commands and flags as the Python CLI)
return Cli.Run(args);

static class Cli
{
    static readonly JsonSerializerOptions Indent = new() { WriteIndented = true };

    public static int Run(string[] argv)
    {
        if (argv.Length == 0 || argv[0] is "-h" or "--help") return Usage(0);
        var cmd = argv[0];
        var a = Args.Parse(argv[1..]);
        try
        {
            return cmd switch
            {
                "check" => Check(a),
                "report" => ReportCmd(a),
                "map" => MapCmd(a),
                "keygen" => Keygen(),
                _ => Usage(2),
            };
        }
        catch (Exception e) when (e is FormatException or FileNotFoundException or ArgumentException or KeyNotFoundException
                                  or YamlDotNet.Core.YamlException)
        {
            Console.Error.WriteLine($"phizero: {e.Message}");
            return 2;
        }
    }

    static int Usage(int code)
    {
        Console.WriteLine("""
            usage: phizero check POLICY [--probe] [--json FILE]
                   phizero report --policy POLICY [--ledger events.jsonl] [--scan PATH ...] [--secrets secrets.json]
                                  [--vault FILE] [--extra extra.json] [--probe] [--hops check.json] [--out DIR]
                   phizero map --policy POLICY [--ledger events.jsonl] [--scan ENGINE=PATH ...] [--secrets secrets.json]
                               [--vault FILE] [--json FILE]
                   phizero keygen
            Keep PHI out of every hop, with proof. Not a compliance guarantee.
            """);
        return code;
    }

    static int Keygen() { Console.WriteLine(Crypto.GenerateKey()); return 0; }

    static int Check(Args a)
    {
        var path = a.Positional.FirstOrDefault() ?? throw new ArgumentException("check needs a policy file");
        var pol = Policy.Load(path);
        var problems = pol.CheckConsistency();
        var hops = Transit.CheckAll(pol.Engines, pol.Transit, a.Has("--probe"));
        var findings = Vendors.CheckAll(pol.Engines);
        foreach (var p in problems) Console.WriteLine($"FAIL policy: {p}");
        foreach (var h in hops)
            Console.WriteLine($"{(h.Ok ? "ok  " : "FAIL")} hop {h.Engine} ({h.Kind}) {h.Endpoint} -> {h.Lock}{(h.Problem is null ? "" : ": " + h.Problem)}");
        foreach (var f in findings)
            Console.WriteLine($"{f.Severity.ToUpperInvariant(),-4} vendor {f.Engine} {f.Setting}={f.Value}: {f.Message} [{f.Source}]");
        if (a.Get("--json") is { } j)
            File.WriteAllText(j, JsonSerializer.Serialize(new { problems, hops, vendor_findings = findings }, Indent));
        bool failed = problems.Count > 0 || hops.Any(h => !h.Ok) || findings.Any(f => f.Severity == "fail");
        Console.WriteLine($"RESULT: {(failed ? "FAIL" : "PASS")}");
        return failed ? 1 : 0;
    }

    static List<Secret> Secrets(Args a, Policy pol)
    {
        var outp = new List<Secret>();
        if (a.Get("--secrets") is { } sf)
            foreach (var item in JsonNode.Parse(File.ReadAllText(sf))!.AsArray())
                outp.Add(item is JsonObject o ? new Secret((string)o["value"]!, (string?)o["label"] ?? "PHI") : new Secret(item!.ToString()));
        if (a.Get("--vault") is { } vf)
            outp.AddRange(Vault.Load(vf, Crypto.KeyFromEnv(pol.Vault.KeyEnv)).Items().Select(i => new Secret(i.Value, i.Label)));
        return outp;
    }

    static int ReportCmd(Args a)
    {
        var pol = Policy.Load(a.Get("--policy") ?? throw new ArgumentException("report needs --policy"));
        var ledger = a.Get("--ledger") is { } lf ? Ledger.ReadJsonl(lf) : new Ledger();
        List<HopLock> hops = a.Get("--hops") is { } hf
            ? JsonNode.Parse(File.ReadAllText(hf))!["hops"]!.Deserialize<List<HopLock>>()!
            : Transit.CheckAll(pol.Engines, pol.Transit, a.Has("--probe"));
        var findings = Vendors.CheckAll(pol.Engines);
        var scan = a.GetAll("--scan") is { Count: > 0 } paths ? LeakScan.ScanFiles(paths, Secrets(a, pol)) : null;
        JsonObject? extra = a.Get("--extra") is { } ef ? new JsonObject { ["demo"] = JsonNode.Parse(File.ReadAllText(ef)) } : null;
        var rep = Report.Build(pol, ledger, hops, findings, scan, extra);
        var (j, m) = Report.Write(rep, a.Get("--out") ?? "phizero-report");
        Console.WriteLine($"verdict {rep["verdict"]}; wrote {j} and {m}");
        return (string)rep["verdict"]! == "PASS" ? 0 : 1;
    }

    /// <summary>v0.8: vendor, hop, BAA/DPA flag and PHI count per engine from a run (same JSON as Python's phizero map).</summary>
    static int MapCmd(Args a)
    {
        var pol = Policy.Load(a.Get("--policy") ?? throw new ArgumentException("map needs --policy"));
        var ledger = a.Get("--ledger") is { } lf ? Ledger.ReadJsonl(lf) : new Ledger();
        var scans = a.GetAll("--scan");
        return VendorMap.Run(pol, ledger, scans, scans.Count > 0 ? Secrets(a, pol) : [], a.Get("--json"));
    }
}

/// <summary>Tiny flag parser: --flag, --flag value, --scan a b c (until the next --flag).</summary>
sealed class Args
{
    readonly Dictionary<string, List<string>> _flags = new();
    public List<string> Positional { get; } = [];

    public static Args Parse(string[] argv)
    {
        var a = new Args();
        string? cur = null;
        foreach (var x in argv)
        {
            if (x.StartsWith("--")) { cur = x; a._flags.TryAdd(x, []); continue; }
            if (cur is null) a.Positional.Add(x);
            else
            {
                a._flags[cur].Add(x);
                if (cur != "--scan") cur = null;
            }
        }
        return a;
    }

    public bool Has(string f) => _flags.ContainsKey(f);
    public string? Get(string f) => _flags.TryGetValue(f, out var v) && v.Count > 0 ? v[0] : null;
    public List<string> GetAll(string f) => _flags.TryGetValue(f, out var v) ? v : [];
}
