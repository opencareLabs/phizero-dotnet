using System.Text.Json.Nodes;
using YamlDotNet.Serialization;

namespace PHIZero.Tests;

/// <summary>The .NET proof report has the shape in spec/report-shape.yaml, the same as Python's.</summary>
public class ReportTests
{
    static readonly object Shape = new DeserializerBuilder().Build().Deserialize<object>(File.ReadAllText(Path.Combine(TestPaths.Spec, "report-shape.yaml")))!;

    static bool TypeOk(JsonNode? v, string t) => t switch
    {
        "null" => v is null,
        "string" => v is JsonValue s && s.TryGetValue<string>(out _),
        "bool" => v is JsonValue b && b.TryGetValue<bool>(out _),
        "int" => v is JsonValue i && (i.TryGetValue<int>(out _) || i.TryGetValue<long>(out _)),
        "number" => v is JsonValue n && (n.TryGetValue<double>(out _) || n.TryGetValue<int>(out _) || n.TryGetValue<long>(out _)),
        "object" or "map" => v is JsonObject,
        "array" => v is JsonArray,
        _ => false,
    };

    internal static List<string> ShapeErrors(JsonNode? v, object shape, string path = "$", bool top = false)
    {
        if (shape is string st)
            return st.Split('|').Any(t => TypeOk(v, t)) ? [] : [$"{path}: {v?.GetValueKind()} is not {st}"];
        var m = (Dictionary<object, object>)shape;
        var types = ((string)m["type"]).Split('|');
        if (v is null && types.Contains("null")) return [];
        if (!types.Any(t => TypeOk(v, t))) return [$"{path}: {v?.GetValueKind()} is not {m["type"]}"];
        var errs = new List<string>();
        if (types.Contains("object"))
        {
            var o = v!.AsObject();
            var keys = m.TryGetValue("keys", out var k) ? (Dictionary<object, object>)k : [];
            var optional = m.TryGetValue("optional", out var op) ? ((List<object>)op).Select(x => (string)x).ToHashSet() : [];
            errs.AddRange(keys.Keys.Cast<string>().Where(x => !o.ContainsKey(x)).Select(x => $"{path}.{x}: missing"));
            if (!top) errs.AddRange(o.Select(kv => kv.Key).Where(x => !keys.ContainsKey(x) && !optional.Contains(x)).Select(x => $"{path}.{x}: not in the shape"));
            foreach (var (key, s) in keys)
                if (o.TryGetPropertyValue((string)key, out var child)) errs.AddRange(ShapeErrors(child, s, $"{path}.{key}"));
        }
        else if (types.Contains("array"))
        {
            int i = 0;
            foreach (var x in v!.AsArray()) errs.AddRange(ShapeErrors(x, m["items"], $"{path}[{i++}]"));
        }
        else if (types.Contains("map"))
            foreach (var (key, x) in v!.AsObject()) errs.AddRange(ShapeErrors(x, m["values"], $"{path}.{key}"));
        return errs;
    }

    [Fact]
    public void ReportHasTheSharedShape()
    {
        var policy = TestPaths.TestPolicy();
        var led = new Ledger();
        led.Add("llm", "masked", labels: ["NAME", "PHONE"], session: "c1");
        led.Add("tts", "routed", "local-piper", ["NAME"], session: "c1");
        led.Add("tool:send_sms", "blocked", labels: ["PHONE"], reason: "PHI label not in tool allowlist", session: "c1");
        var dir = Directory.CreateTempSubdirectory("phz-rep").FullName;
        var f = Path.Combine(dir, "out.txt");
        File.WriteAllText(f, "heard: Marisol called");
        var scan = LeakScan.ScanFiles([f, Path.Combine(dir, "missing.txt")], [new("Marisol", "NAME"), new("5552104491", "PHONE")]);
        policy.Engines[1].Endpoint = "http://llm.example.com";
        policy.Engines[1].Settings = new();
        var rep = Report.Build(policy, led, Transit.CheckAll(policy.Engines, policy.Transit), Vendors.CheckAll(policy.Engines), scan,
                               new JsonObject { ["demo"] = new JsonObject { ["run"] = "x" } });
        Assert.Equal("FAIL", (string)rep["verdict"]!);
        Assert.NotEmpty(rep["vendor_findings"]!.AsArray());
        Assert.NotEmpty(rep["blocked_events"]!.AsArray());
        var errs = ShapeErrors(rep, Shape, top: true);
        Assert.True(errs.Count == 0, string.Join("\n", errs));
        var (j, md) = Report.Write(rep, dir);
        Assert.True(File.Exists(j) && File.ReadAllText(md).Contains("Verdict: **FAIL**"));
    }
}
