using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace PHIZero;

/// <summary>A fake patient from spec/fake-patients.yaml. Every name and number is invented.</summary>
public sealed class FakePatient
{
    public string First { get; set; } = "";
    public string Last { get; set; } = "";
    public string Name { get; set; } = "";
    public string DobSpoken { get; set; } = "";
    public string Mrn { get; set; } = "";
    public string Phone { get; set; } = "";
    public int StreetNo { get; set; }
    public string Street { get; set; } = "";
    public string Town { get; set; } = "";
    public string Address { get; set; } = "";
    public string MemberId { get; set; } = "";
    public List<SecretItem> Secrets { get; set; } = [];

    public sealed class SecretItem { public string Value { get; set; } = ""; public string Label { get; set; } = ""; }

    /// <summary>Values a leak scan must never find outside the boundary.</summary>
    public List<Secret> SecretList() => Secrets.Select(s => new Secret(s.Value, s.Label)).ToList();
}

public static class Evals
{
    sealed class Doc { public string About { get; set; } = ""; public List<FakePatient> Patients { get; set; } = []; }

    static readonly List<FakePatient> All = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).Build()
        .Deserialize<Doc>(Rules.ReadResource("PHIZero.fake-patients.yaml")).Patients;

    /// <summary>The first n fake patients (the same ones as Python's phizero.evals.fake_patients(n)).</summary>
    public static IReadOnlyList<FakePatient> FakePatients(int n) => All.Take(n).ToList();

    /// <summary>Counts from one run of the read-back scripts (no text).</summary>
    public sealed record ReadBackResult(bool Gate, int Scripts, int Replies, int Leaks, int OverBlocks, int Held, int Partial,
                                        int Passed, IReadOnlyList<string> Wrong);

    static readonly System.Text.RegularExpressions.Regex Slot = new(@"\{([A-Za-z_.]+)\}");

    /// <summary>v0.8 (N1): run the fake-caller read-back scripts (spec/readback-evals.yaml, parsed) and count, per
    /// reply, leaks (the gate should hold or shorten a value and the full value was spoken) and over-blocks (the
    /// reply should pass and something was held). Same rules as Python's phizero.evals.readback_evals.</summary>
    public static ReadBackResult ReadBack(Func<PHIGuard> guardFactory, Dictionary<object, object> doc, bool gate = true, string? engine = null)
    {
        static string S(object? o) => o?.ToString() ?? "";
        engine ??= S(doc["engine"]);
        int scripts = 0, replies = 0, leaks = 0, over = 0, held = 0, partial = 0, passed = 0;
        var wrong = new List<string>();
        foreach (Dictionary<object, object> sc in (List<object>)doc["scripts"])
        {
            var g = guardFactory();
            g.Policy.ReadBack.Enabled = gate;
            var id = S(sc["id"]);
            var s = g.Session(id);
            var record = new Dictionary<string, string>();
            var said = new Dictionary<string, string>();
            scripts++;
            foreach (Dictionary<object, object> st in (List<object>)sc["steps"])
            {
                if (st.TryGetValue("remember", out var r))
                {
                    var m = (Dictionary<object, object>)r;
                    record[S(m["label"])] = s.Remember(S(m["label"]), S(m["value"]));
                }
                else if (st.TryGetValue("record", out var rc))
                {
                    var m = (Dictionary<object, object>)rc;
                    var res = ((Dictionary<object, object>)m["result"]).ToDictionary(kv => S(kv.Key), kv => (object?)S(kv.Value));
                    var masked = (IDictionary<string, object?>)s.ToolResult(S(m["tool"]), res)!;
                    foreach (var v in masked.Values)
                        foreach (System.Text.RegularExpressions.Match t in Vault.Token.Matches(S(v))) record[t.Groups[1].Value] = t.Value;
                }
                else if (st.TryGetValue("verify", out var vf)) s.SetVerified(bool.Parse(S(vf)));
                else if (st.TryGetValue("agent_turn", out var at)) s.NoteAgentTurn(S(at));
                else if (st.TryGetValue("caller", out var c))
                    foreach (System.Text.RegularExpressions.Match t in Vault.Token.Matches(s.Mask(S(c)))) said[t.Groups[1].Value] = t.Value;
                else if (st.TryGetValue("agent", out var a))
                {
                    var reply = Slot.Replace(S(a), m =>
                    {
                        var key = m.Groups[1].Value;
                        var (src, lab) = key.StartsWith("caller.", StringComparison.Ordinal) ? (said, key[7..]) : (record, key);
                        return src.TryGetValue(lab, out var tok) ? tok : throw new KeyNotFoundException($"{id}: no {key} token (the detector did not find it)");
                    });
                    var before = g.Ledger.Events.Count;
                    var route = s.ForTts(reply, engine);
                    var acts = g.Ledger.Events.Skip(before).Select(e => e.Action).ToHashSet();
                    var got = acts.Contains("held") ? "hold" : acts.Contains("partial") ? "partial" : "pass";
                    var want = S(st["expect"]);
                    var full = Vault.Token.Matches(reply).Select(m => s.Vault.ValueOf(m.Value)).Where(v => !string.IsNullOrEmpty(v));
                    var spokenFull = full.Any(v => route.Text.Contains(v!, StringComparison.Ordinal));
                    replies++;
                    if (got == "hold") held++; else if (got == "partial") partial++; else passed++;
                    if (want is "hold" or "partial" && spokenFull && got == "pass") leaks++;
                    if (want == "pass" && got != "pass") over++;
                    if (got != want) wrong.Add(id);
                }
            }
            g.EndSession(id);
        }
        return new ReadBackResult(gate, scripts, replies, leaks, over, held, partial, passed, wrong);
    }
}
