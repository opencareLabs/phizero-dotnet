using System.Text.RegularExpressions;
using YamlDotNet.Serialization;

namespace PHIZero.Tests;

/// <summary>Runs every shared case in spec/cases/ (tests/test_spec.py in opencareLabs/phizero runs the same files in Python).</summary>
public class SpecCaseTests
{
    static readonly Regex Tok = new(@"\[([A-Z][A-Z_]*)(?:_\d+)?\]");

    static readonly Dictionary<string, Dictionary<object, object>> Cases = Directory
        .GetFiles(Path.Combine(TestPaths.Spec, "cases"), "*.yaml").Order(StringComparer.Ordinal)
        .SelectMany(f => ((List<object>)((Dictionary<object, object>)new DeserializerBuilder().Build()
            .Deserialize<object>(File.ReadAllText(f))!)["cases"]).Cast<Dictionary<object, object>>())
        .ToDictionary(c => (string)c["id"], c => c);

    public static TheoryData<string> CaseIds() => new(Cases.Keys);

    [Fact]
    public void SpecHasCases() => Assert.True(Cases.Count >= 30, $"{Cases.Count} cases");

    static string S(object o) => o?.ToString() ?? "";
    static List<string> L(Dictionary<object, object> step, string k) =>
        step.TryGetValue(k, out var v) && v is List<object> l ? l.Select(S).ToList() : [];

    static void Check(Dictionary<object, object> step, string outp)
    {
        if (step.TryGetValue("expect", out var e)) Assert.Equal(S(e), outp);
        if (step.ContainsKey("labels"))
            Assert.Equal(L(step, "labels"), Tok.Matches(outp).Select(m => m.Groups[1].Value).ToList());
        foreach (var p in L(step, "present")) Assert.True(outp.Contains(p), $"'{p}' missing in: {outp}");
        foreach (var a in L(step, "absent")) Assert.False(outp.Contains(a), $"'{a}' left in: {outp}");
        if (step.TryGetValue("starts_with", out var sw)) Assert.StartsWith(S(sw), outp);
        if (step.ContainsKey("no_leak"))
            Assert.True(LeakScan.ScanTextDetail(outp, L(step, "no_leak").Select(v => new Secret(v)).ToList()).Count == 0, $"leak in: {outp}");
    }

    [Theory]
    [MemberData(nameof(CaseIds))]
    public void SpecCase(string id)
    {
        var guard = TestPaths.Guard();
        var s = guard.Session("s");
        var patients = Evals.FakePatients(10);
        string last = "";
        foreach (Dictionary<object, object> step in (List<object>)Cases[id]["steps"])
        {
            string? prev = step.TryGetValue("previous_turn", out var pt) ? S(pt) : null;
            if (step.TryGetValue("agent_turn", out var at)) s.NoteAgentTurn(S(at));
            else if (step.TryGetValue("remember", out var r))
            {
                var m = (Dictionary<object, object>)r;
                s.Remember(S(m["label"]), S(m["value"]));
            }
            else if (step.TryGetValue("remember_patients", out var rp))
                foreach (var p in patients.Take(int.Parse(S(rp)))) { s.Remember("NAME", p.Name); s.Remember("ADDRESS", p.Address); }
            else if (step.TryGetValue("watch", out var w))
            {
                var m = (Dictionary<object, object>)w;
                s.Watch(S(m["label"]), ((List<object>)m["values"]).Select(S));
            }
            else if (step.TryGetValue("guard_watch_patients", out var gw))
                guard.Watch("NAME", patients.Take(int.Parse(S(gw))).Select(p => p.Name));
            else if (step.ContainsKey("unsure")) s.NoteUnsure(L(step, "unsure"));
            else if (step.TryGetValue("mask", out var mk)) { last = s.Mask(S(mk), prev); Check(step, last); }
            else if (step.TryGetValue("scrub", out var sc)) Check(step, guard.Scrub(S(sc)));
            else if (step.TryGetValue("tool_result", out var tr)) Check(step, (string)s.ToolResult(S(step["tool"]), S(tr))!);
            else if (step.TryGetValue("unmask", out var um)) Check(step, s.Unmask(S(um)));
            else if (step.ContainsKey("unmask_last"))
            {
                var back = s.Unmask(last);
                foreach (var (value, n) in (Dictionary<object, object>)step["count"])
                    Assert.Equal(int.Parse(S(n)), Regex.Matches(back, Regex.Escape(S(value))).Count);
            }
            else if (step.TryGetValue("for_tts", out var ft))
            {
                var route = s.ForTts(S(ft), S(step["engine"]));
                var want = (Dictionary<object, object>)step["route"];
                Assert.Equal((S(want["engine"]), S(want["action"])), (route.Engine, route.Action));
                Check(step, route.Text);
            }
            else if (step.TryGetValue("tts_stream", out var ts))
            {
                var st = s.TtsStream(S(step["engine"]));
                var routes = ((List<object>)ts).SelectMany(c => st.Push(S(c))).Concat(st.End()).ToList();
                Check(step, string.Concat(routes.Where(r => r.Engine == S(step["sent_to"])).Select(r => r.Text)));
            }
            else throw new InvalidOperationException($"unknown step in {id}");
        }
    }

    [Fact]
    public void SpecPatientsLoad()
    {
        var p = Evals.FakePatients(10);
        Assert.Equal(10, p.Count);
        Assert.Equal("Marisol Quentaro", p[0].Name);
        Assert.Equal(6, p[0].SecretList().Count);
    }
}
