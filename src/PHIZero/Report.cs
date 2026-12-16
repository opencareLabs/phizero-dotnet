using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PHIZero;

/// <summary>
/// Proof report: every hop, its lock, engines used, blocked events, and a leak scan. The JSON has
/// the same keys and shapes as the Python report (phizero.report), checked by spec/report-schema.json.
/// It holds labels and counts only, never PHI values.
/// </summary>
public static class Report
{
    public static readonly string Version = typeof(Report).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.1.0";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static JsonObject Build(Policy policy, Ledger ledger, IReadOnlyList<HopLock> hops, IReadOnlyList<VendorFinding> findings,
                                   JsonObject? leakScan = null, JsonObject? extra = null)
    {
        var blocked = ledger.Events.Where(e => e.Action == "blocked").ToList();
        var rep = new JsonObject
        {
            ["phizero_version"] = Version,
            ["phizero_impl"] = "dotnet",
            ["generated_at"] = DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:sszzz").Replace(":", "", StringComparison.Ordinal)
                .Insert(13, ":").Insert(16, ":"),
            ["engines"] = new JsonArray(policy.Engines.Select(e => (JsonNode)new JsonObject
            {
                ["name"] = e.Name, ["kind"] = e.Kind, ["phi_allowed"] = e.PhiAllowed, ["endpoint"] = e.Endpoint, ["vendor"] = e.Vendor,
            }).ToArray()),
            ["hops"] = JsonSerializer.SerializeToNode(hops),
            ["vendor_findings"] = JsonSerializer.SerializeToNode(findings),
            ["totals"] = JsonSerializer.SerializeToNode(ledger.Totals()),
            ["masked_before_llm"] = JsonSerializer.SerializeToNode(ledger.Labels("llm", "masked")),
            ["tts"] = new JsonObject
            {
                ["allowed"] = ledger.Count("tts", "allowed"), ["rehydrated"] = ledger.Count("tts", "rehydrated"),
                ["routed"] = ledger.Count("tts", "routed"), ["blocked"] = ledger.Count("tts", "blocked"),
            },
            ["blocked_events"] = new JsonArray(blocked.Select(e => (JsonNode)new JsonObject
            {
                ["hop"] = e.Hop, ["engine"] = e.Engine, ["labels"] = JsonSerializer.SerializeToNode(e.Labels), ["reason"] = e.Reason,
            }).ToArray()),
            ["leak_scan"] = leakScan,
        };
        if (extra is not null)
            foreach (var (k, v) in extra) rep[k] = v?.DeepClone();
        bool fails = hops.Any(h => !h.Ok) || findings.Any(f => f.Severity == "fail");
        int leaks = leakScan?["secrets_found"]?.GetValue<int>() ?? 0;
        rep["verdict"] = !fails && leaks == 0 ? "PASS" : "FAIL";
        return rep;
    }

    public static string ToMarkdown(JsonObject rep)
    {
        var L = new StringBuilder();
        L.AppendLine("# PHIZero proof report").AppendLine();
        L.AppendLine($"Verdict: **{rep["verdict"]}**  ");
        L.AppendLine($"Generated: {rep["generated_at"]}, PHIZero {rep["phizero_version"]} (.NET)").AppendLine();
        if (rep["leak_scan"] is JsonObject ls)
            L.AppendLine($"Leak scan: **{ls["secrets_found"]} of {ls["secrets_checked"]}** PHI values found in {ls["files"]!.AsArray().Count} exported file(s)" +
                         $" (exact {ls["secrets_found_exact"]}, sound-alike {ls["secrets_found_fuzzy"]}).").AppendLine();
        if (rep["demo"] is JsonObject demo)
        {
            foreach (var (k, v) in demo) L.AppendLine($"- {k}: {v?.ToJsonString(Json).Replace("\n", " ")}");
            L.AppendLine();
        }
        L.AppendLine("## Hops").AppendLine().AppendLine("| Engine | Kind | Endpoint | Lock | OK | Problem |").AppendLine("|---|---|---|---|---|---|");
        foreach (var h in rep["hops"]!.AsArray())
            L.AppendLine($"| {h!["engine"]} | {h["kind"]} | {h["endpoint"]} | {h["lock"]} | {((bool)h["ok"]! ? "yes" : "NO")} | {h["problem"]} |");
        L.AppendLine().AppendLine("## Engines").AppendLine().AppendLine("| Engine | Kind | May get PHI | Vendor |").AppendLine("|---|---|---|---|");
        foreach (var e in rep["engines"]!.AsArray())
            L.AppendLine($"| {e!["name"]} | {e["kind"]} | {((bool)e["phi_allowed"]! ? "yes" : "no")} | {(e["vendor"]?.ToString() ?? "self-hosted")} |");
        L.AppendLine().AppendLine("## Vendor settings").AppendLine();
        var vf = rep["vendor_findings"]!.AsArray();
        if (vf.Count > 0)
        {
            L.AppendLine("| Engine | Setting | Severity | What it means |").AppendLine("|---|---|---|---|");
            foreach (var f in vf) L.AppendLine($"| {f!["engine"]} | {f["setting"]} = {f["value"]} | {f["severity"]} | {f["message"]} |");
        }
        else L.AppendLine("No known traps found in the configured settings.");
        L.AppendLine().AppendLine("## What the guard did (counts only)").AppendLine();
        var masked = rep["masked_before_llm"]!.AsObject();
        L.AppendLine($"- Masked before the LLM: {(masked.Count > 0 ? masked.ToJsonString() : "nothing")}");
        L.AppendLine($"- TTS decisions: {rep["tts"]!.ToJsonString()}");
        foreach (var (k, v) in rep["totals"]!.AsObject()) L.AppendLine($"- {k}: {v}");
        L.AppendLine().AppendLine("## Blocked events").AppendLine();
        var be = rep["blocked_events"]!.AsArray();
        if (be.Count > 0)
        {
            L.AppendLine("| Hop | Engine | Labels | Reason |").AppendLine("|---|---|---|---|");
            foreach (var b in be.Take(200)) L.AppendLine($"| {b!["hop"]} | {b["engine"]} | {b["labels"]!.ToJsonString()} | {b["reason"]} |");
        }
        else L.AppendLine("None.");
        if (rep["leak_scan"] is JsonObject ls2)
        {
            L.AppendLine().AppendLine("## Leak scan by file").AppendLine().AppendLine("| File | Bytes | PHI values found |").AppendLine("|---|---|---|");
            foreach (var f in ls2["files"]!.AsArray()) L.AppendLine($"| {f!["file"]} | {f["bytes"]} | {f["found"]!.AsArray().Count} |");
        }
        L.AppendLine().AppendLine("This report holds labels and counts only. It holds no PHI values.");
        return L.ToString();
    }

    public static (string Json, string Markdown) Write(JsonObject rep, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var j = Path.Combine(outDir, "phizero-report.json");
        var m = Path.Combine(outDir, "phizero-report.md");
        File.WriteAllText(j, rep.ToJsonString(Json));
        File.WriteAllText(m, ToMarkdown(rep));
        return (j, m);
    }
}
