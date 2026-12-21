using System.Text;
using System.Text.Json.Nodes;

namespace PHIZero;

/// <summary>
/// <c>phizero map</c>: which vendor saw what in a run, and does each one that got PHI have a BAA/DPA. Joins the
/// policy's engines (vendor, endpoint, <c>baa_or_dpa</c>) with the run's ledger (counts only) and, optionally, a leak
/// scan of what each vendor kept. Same JSON shape as the Python <c>phizero.vendor_map</c>:
/// <list type="bullet">
/// <item><c>phi_sent</c>: values that reached the engine as real values (<c>rehydrated</c> / <c>routed</c> ledger
/// events with that engine) plus secrets the leak scan found in that engine's files.</item>
/// <item><c>phi_masked</c>: values kept back before the engine (<c>masked</c> and <c>scrubbed</c> events).</item>
/// <item><c>status</c>: <c>FAIL</c> when a remote engine with no BAA/DPA got PHI; <c>not watched</c> when PHIZero saw
/// no event for the engine and no scan was given; else <c>ok</c>.</item>
/// </list>
/// The map is only as good as the wiring: an engine PHIZero does not sit in front of shows <c>not watched</c>.
/// </summary>
public static class VendorMap
{
    public const int MapVersion = 1;
    static readonly string[] Sent = ["rehydrated", "routed"];
    static readonly string[] KeptBack = ["masked", "scrubbed"];

    static bool True(object? v) => v is true || (v is string s && s.Equals("true", StringComparison.OrdinalIgnoreCase));

    static bool Remote(Engine e) => e.Endpoint is not ("inproc" or "local") && !True(e.Settings.GetValueOrDefault("self_hosted"));

    static JsonObject Row(string name, Engine? e, List<LedgerEvent> events, int? leaks)
    {
        var sent = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int kept = 0, blocked = 0;
        foreach (var ev in events)
        {
            if (Sent.Contains(ev.Action)) foreach (var (l, n) in ev.Labels) sent[l] = sent.GetValueOrDefault(l) + n;
            else if (KeptBack.Contains(ev.Action)) kept += ev.Labels.Values.Sum();
            else if (ev.Action == "blocked") blocked++;
        }
        int phiSent = sent.Values.Sum() + (leaks ?? 0);
        bool covered = e is not null && True(e.Settings.GetValueOrDefault("baa_or_dpa"));
        bool remote = e is null || Remote(e);
        bool watched = events.Count > 0 || leaks is not null;
        string status = e is null ? (phiSent > 0 ? "FAIL" : "not in policy")
            : remote && !covered && phiSent > 0 ? "FAIL"
            : !watched ? "not watched" : "ok";
        var labels = new JsonObject();
        foreach (var (l, n) in sent) labels[l] = n;
        return new JsonObject
        {
            ["engine"] = name, ["vendor"] = e?.Vendor ?? "?", ["kind"] = e?.Kind ?? "?",
            ["hops"] = new JsonArray(events.Select(x => x.Hop).Distinct().Order(StringComparer.Ordinal).Select(h => (JsonNode)h).ToArray()),
            ["remote"] = remote, ["baa_or_dpa"] = covered, ["phi_allowed"] = e?.PhiAllowed ?? false,
            ["phi_sent"] = phiSent, ["phi_sent_labels"] = labels, ["phi_masked"] = kept, ["blocked"] = blocked,
            ["events"] = events.Count, ["leaks_found"] = leaks, ["watched"] = watched, ["status"] = status,
        };
    }

    /// <summary>The map. <paramref name="scans"/>: engine name -> <see cref="LeakScan.ScanFiles"/> result.</summary>
    public static JsonObject Build(Policy pol, Ledger ledger, IReadOnlyDictionary<string, JsonObject>? scans = null)
    {
        var byEngine = new Dictionary<string, List<LedgerEvent>>();
        var loose = new SortedDictionary<(string, string), int>(Comparer<(string, string)>.Create((a, b) =>
            string.CompareOrdinal(a.Item1, b.Item1) is var c and not 0 ? c : string.CompareOrdinal(a.Item2, b.Item2)));
        foreach (var ev in ledger.Events)
        {
            if (!string.IsNullOrEmpty(ev.Engine))
            {
                if (!byEngine.TryGetValue(ev.Engine, out var l)) byEngine[ev.Engine] = l = [];
                l.Add(ev);
            }
            else loose[(ev.Hop, ev.Action)] = loose.GetValueOrDefault((ev.Hop, ev.Action)) + 1;
        }
        var rows = new JsonArray();
        foreach (var e in pol.Engines)
        {
            var evs = byEngine.Remove(e.Name, out var l) ? l : [];
            int? leaks = scans is not null && scans.TryGetValue(e.Name, out var s) ? (int)s["secrets_found"]! : null;
            rows.Add(Row(e.Name, e, evs, leaks));
        }
        foreach (var (n, evs) in byEngine.OrderBy(kv => kv.Key, StringComparer.Ordinal)) rows.Add(Row(n, null, evs, null));
        var un = new JsonArray(loose.Select(kv => (JsonNode)new JsonObject
            { ["hop"] = kv.Key.Item1, ["action"] = kv.Key.Item2, ["events"] = kv.Value }).ToArray());
        bool fail = rows.Any(r => (string)r!["status"]! == "FAIL");
        return new JsonObject { ["map_version"] = MapVersion, ["rows"] = rows, ["unattributed"] = un, ["result"] = fail ? "FAIL" : "PASS" };
    }

    /// <summary>The map as the text table the CLI prints (same columns as Python).</summary>
    public static string Render(JsonObject m)
    {
        var sb = new StringBuilder();
        sb.Append($"{"engine",-18} {"vendor",-14} {"hops",-22} {"BAA/DPA",-8} {"PHI sent",8} {"masked",7}  status\n");
        foreach (var r in m["rows"]!.AsArray())
        {
            var baa = (bool)r!["baa_or_dpa"]! ? "yes" : !(bool)r["remote"]! ? "local" : "no";
            var hops = string.Join(",", r["hops"]!.AsArray().Select(h => (string)h!));
            sb.Append($"{(string)r["engine"]!,-18} {(string)r["vendor"]!,-14} {(hops.Length > 0 ? hops : "-"),-22} {baa,-8} " +
                      $"{(int)r["phi_sent"]!,8} {(int)r["phi_masked"]!,7}  {(string)r["status"]!}\n");
        }
        foreach (var u in m["unattributed"]!.AsArray())
            sb.Append($"(no engine) hop {(string)u!["hop"]!} {(string)u["action"]!}: {(int)u["events"]!} events\n");
        sb.Append($"RESULT: {(string)m["result"]!}");
        return sb.ToString();
    }

    /// <summary>The <c>phizero map</c> command: <paramref name="scans"/> are <c>ENGINE=PATH</c> items. Prints the table,
    /// writes the JSON when asked, returns 1 on FAIL.</summary>
    public static int Run(Policy pol, Ledger ledger, IEnumerable<string> scans, IReadOnlyList<Secret> secrets, string? jsonOut)
    {
        var res = new Dictionary<string, JsonObject>();
        foreach (var item in scans)
        {
            var i = item.IndexOf('=');
            if (i <= 0 || i == item.Length - 1) throw new ArgumentException($"--scan wants ENGINE=PATH, got '{item}'");
            var engine = item[..i];
            pol.Engine(engine);  // KeyNotFoundException for an engine not in the policy
            res[engine] = LeakScan.ScanFiles([item[(i + 1)..]], secrets);
        }
        var m = Build(pol, ledger, res);
        Console.WriteLine(Render(m));
        if (jsonOut is not null) File.WriteAllText(jsonOut, m.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        return (string)m["result"]! == "FAIL" ? 1 : 0;
    }
}
