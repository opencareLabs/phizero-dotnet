using System.Text.Json;
using System.Text.RegularExpressions;

namespace PHIZero.Tests;

/// <summary>Port of tools/overmask_count.py in opencareLabs/phizero: words that are not PHI but get masked anyway.
/// Set PHZ_WRITE_DOCS=1 to write docs/overmask-dotnet.json.</summary>
public class OvermaskTests
{
    static readonly string[] ToolLines = ["Booked {name} on Tuesday at ten AM.", "Refill for {name} sent to the pharmacy on Main Street.",
        "Reminder sent to {first} for Friday.", "Called {name} back at noon.", "Booked {name} on Tuesday", "Moved {first} {last} to Monday morning."];
    static readonly Regex Word = new("[A-Za-z0-9']+");

    [Fact]
    public void OvermaskCounts()
    {
        var g = TestPaths.Guard();
        var pats = Evals.FakePatients(10);
        var sc = new[] { "booking", "refill", "intake", "lab_results_guardrail" };
        var ids = Enumerable.Range(0, 3).SelectMany(i => sc.Select((s, j) => $"{s}-p{i}-t0-{1765723400000 + 977 * i + 13 * j}")).ToList();
        var idLines = ids.SelectMany(c => new[] { $"call {c} heard: Hi, I would like to book an appointment.", $"call {c} said: Thank you, goodbye." }).ToList();
        int idsMasked = idLines.Count(l => !g.Scrub(l).Contains(l.Split(' ')[1]));
        var res = new Dictionary<string, object> { ["code"] = "dotnet-v0.1", ["call_id_lines"] = idLines.Count, ["call_id_lines_with_id_masked"] = idsMasked };
        (int, int) knownBad = (-1, -1);
        foreach (var mode in new[] { "known", "fresh" })
        {
            var lost = new Dictionary<string, int>();
            int total = 0, leaks = 0, nameWords = 0;
            var samples = new List<object>();
            for (int i = 0; i < pats.Count; i++)
            {
                var p = pats[i];
                var s = g.Session($"{mode}{i}");
                if (mode == "known") s.Remember("NAME", p.Name);
                var secrets = new List<Secret> { new(p.First, "NAME"), new(p.Last, "NAME") };
                foreach (var tpl in ToolLines)
                {
                    var text = tpl.Replace("{name}", p.Name).Replace("{first}", p.First).Replace("{last}", p.Last);
                    var masked = (string)s.ToolResult("book_appointment", text)!;
                    var have = Word.Matches(masked).GroupBy(m => m.Value).ToDictionary(x => x.Key, x => x.Count());
                    foreach (var w in Word.Matches(text).Select(m => m.Value).Where(w => w != p.First && w != p.Last))
                    {
                        total++;
                        if (have.GetValueOrDefault(w) > 0) have[w]--;
                        else lost[w] = lost.GetValueOrDefault(w) + 1;
                    }
                    nameWords += LeakScan.ScanText(text, secrets).Count;
                    leaks += LeakScan.ScanText(masked, secrets).Count;
                    if (samples.Count < 6) samples.Add(new { @in = text, @out = masked });
                }
            }
            res[mode] = new { tool_result_lines = pats.Count * ToolLines.Length, non_phi_words = total, non_phi_words_lost = lost.Values.Sum(),
                              lost_words = lost, name_words = nameWords, name_words_left = leaks, samples };
            if (mode == "known") knownBad = (lost.Values.Sum(), leaks);
        }
        if (Environment.GetEnvironmentVariable("PHZ_WRITE_DOCS") == "1")
            File.WriteAllText(Path.Combine(TestPaths.Root, "docs", "overmask-dotnet.json"), JsonSerializer.Serialize(res, new JsonSerializerOptions { WriteIndented = true }));
        Assert.Equal(0, idsMasked);
        Assert.Equal((0, 0), knownBad);
    }
}
