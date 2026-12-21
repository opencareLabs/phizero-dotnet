using System.Text.Json.Nodes;

namespace PHIZero.Observability.Tests;

/// <summary><c>phizero map</c>: the same cases as the Python tests/test_vendor_map.py.</summary>
public class VendorMapTests
{
    const string Yaml = """
        engines:
          - {name: local-whisper, kind: stt, phi_allowed: true}
          - {name: cloud-llm, kind: llm, endpoint: "https://llm.example.com/v1", vendor: openai, settings: {zero_data_retention: true}}
          - {name: local-kokoro, kind: tts, phi_allowed: true}
          - {name: sentry, kind: observability, endpoint: "https://o1.ingest.sentry.io", vendor: sentry}
          - {name: langfuse, kind: observability, endpoint: "https://us.cloud.langfuse.com", vendor: langfuse, settings: {baa_or_dpa: true}}
          - {name: self-tts, kind: tts, phi_allowed: true, endpoint: "http://10.0.0.5:8880", settings: {self_hosted: true}}
        local_tts: local-kokoro
        """;

    static Dictionary<string, JsonNode> Rows(JsonObject m) =>
        m["rows"]!.AsArray().ToDictionary(r => (string)r!["engine"]!, r => r!);

    [Fact]
    public void CountsAndFlags()
    {
        var g = new PHIGuard(Policy.Parse(Yaml), Setup.SeededGuard().Detector);
        var s = g.Session("c1");
        s.NoteAgentTurn("Who am I speaking with?");
        s.Mask("This is Marisol Quentaro.", engine: "cloud-llm");
        g.Ledger.Add("tts", "routed", engine: "local-kokoro", labels: ["NAME"]);
        g.Ledger.Add("sentry:event", "scrubbed", engine: "sentry", labels: ["NAME", "PHONE"]);
        g.Ledger.Add("trace", "rehydrated", engine: "sentry", labels: ["NAME"]);
        g.Ledger.Add("log", "scrubbed");
        var m = VendorMap.Build(g.Policy, g.Ledger);
        var r = Rows(m);
        Assert.True((int)r["cloud-llm"]["phi_masked"]! >= 1);
        Assert.Equal(0, (int)r["cloud-llm"]["phi_sent"]!);
        Assert.Equal("ok", (string)r["local-kokoro"]["status"]!);
        Assert.False((bool)r["local-kokoro"]["remote"]!);
        Assert.Equal("FAIL", (string)r["sentry"]["status"]!);
        Assert.Equal(1, (int)r["sentry"]["phi_sent_labels"]!["NAME"]!);
        Assert.Equal(2, (int)r["sentry"]["phi_masked"]!);
        Assert.Equal("not watched", (string)r["langfuse"]["status"]!);
        Assert.False((bool)r["self-tts"]["remote"]!);
        Assert.Equal("""[{"hop":"log","action":"scrubbed","events":1}]""", m["unattributed"]!.ToJsonString());
        Assert.Equal("FAIL", (string)m["result"]!);
        Assert.Equal(1, (int)m["map_version"]!);
    }

    [Fact]
    public void BaaCoversAVendorAndUnknownEnginesFail()
    {
        var led = new Ledger();
        led.Add("tts", "rehydrated", engine: "langfuse", labels: ["NAME"]);
        led.Add("stt", "rehydrated", engine: "ghost-engine", labels: ["DOB"]);
        var r = Rows(VendorMap.Build(Policy.Parse(Yaml), led));
        Assert.Equal("ok", (string)r["langfuse"]["status"]!);
        Assert.Equal("FAIL", (string)r["ghost-engine"]["status"]!);
        Assert.Equal("?", (string)r["ghost-engine"]["vendor"]!);
    }

    [Fact]
    public void LeakScanCountsAsPhiSentAndTheJsonHasCountsOnly()
    {
        var dir = Directory.CreateTempSubdirectory("phizero-map-");
        try
        {
            var export = Path.Combine(dir.FullName, "sentry-export.json");
            File.WriteAllText(export, """{"message": "caller Marisol Quentaro"}""");
            var json = Path.Combine(dir.FullName, "map.json");
            var code = VendorMap.Run(Policy.Parse(Yaml), new Ledger(), [$"sentry={export}"], [new Secret("Marisol Quentaro", "NAME")], json);
            Assert.Equal(1, code);
            var text = File.ReadAllText(json);
            var r = Rows(JsonNode.Parse(text)!.AsObject());
            Assert.Equal(1, (int)r["sentry"]["leaks_found"]!);
            Assert.True((bool)r["sentry"]["watched"]!);
            Assert.DoesNotContain("Quentaro", text);
            Assert.Throws<ArgumentException>(() => VendorMap.Run(Policy.Parse(Yaml), new Ledger(), ["sentry"], [], null));
        }
        finally { dir.Delete(true); }
    }
}
