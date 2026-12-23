// Text head-to-head on the shared spec cases (spec/cases/*.yaml): the Azure de-identification service used alone, the
// plain way (each text sent on its own, Redact or Surrogate, output used as is), against PHIZero (local finder, and local
// finder + Azure de-id as an extra finder). Every engine is scored the same way on the same steps:
//   leak      a fake value of the case is still in the text that goes on (LeakScan: exact, spelled, split or sound-alike)
//   overmask  everyday text the case says must stay (present / expect without tokens) was changed, or "absent" text stayed
// Steps that only exist in PHIZero (remember, watch, agent_turn) give Azure nothing; their values still count as PHI.
//   PHIZero.AzureLive --compare-text OUT.json --deid-endpoint URL [--spec DIR]
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Azure.Health.Deidentification;
using Azure.Identity;
using PHIZero;
using PHIZero.Azure;
using PHIZero.Detection;
using YamlDotNet.Serialization;

static class CompareText
{
    static readonly Regex Tok = new(@"\[([A-Z][A-Z_]*)(?:_\d+)?\]");
    static string S(object? o) => o?.ToString() ?? "";
    static List<string> L(Dictionary<object, object> step, string k) =>
        step.TryGetValue(k, out var v) && v is List<object> l ? l.Select(S).ToList() : [];

    sealed class Engine(string name)
    {
        public string Name = name;
        public long Calls, Bytes;
        public List<double> Ms = [];
    }

    public static int Run(Dictionary<string, string> o, string root)
    {
        string spec = o.GetValueOrDefault("spec", Path.Combine(root, "spec"));
        var cases = Directory.GetFiles(Path.Combine(spec, "cases"), "*.yaml").Order(StringComparer.Ordinal)
            .SelectMany(f => ((List<object>)((Dictionary<object, object>)new DeserializerBuilder().Build()
                .Deserialize<object>(File.ReadAllText(f))!)["cases"]).Cast<Dictionary<object, object>>()
                .Select(c => (file: Path.GetFileName(f), c))).ToList();
        var client = new DeidentificationClient(new Uri(o["deid-endpoint"]), new AzureCliCredential());
        var eng = new Dictionary<string, Engine>();
        Engine E(string n) => eng.TryGetValue(n, out var e) ? e : eng[n] = new Engine(n);

        string Deid(string engine, string text, DeidentificationOperationType op)
        {
            var e = E(engine);
            e.Calls++;
            e.Bytes += Encoding.UTF8.GetByteCount(text);
            var sw = Stopwatch.StartNew();
            var r = client.DeidentifyText(new DeidentificationContent(text) { OperationType = op }).Value;
            e.Ms.Add(sw.Elapsed.TotalMilliseconds);
            return r.OutputText ?? "";
        }
        var tagBytes = E("phizero-local+azure (Azure part)");
        var azureFinder = new AzureDeidFinder(text =>
        {
            tagBytes.Calls++;
            tagBytes.Bytes += Encoding.UTF8.GetByteCount(text);
            return client.DeidentifyText(new DeidentificationContent(text) { OperationType = DeidentificationOperationType.Tag })
                .Value.TaggerResult?.Entities ?? [];
        });
        string ner = Path.Combine(root, "models", "bert-base-NER");
        var policy = Policy.Load(Path.Combine(spec, "test-policy.yaml"));
        var localDetector = new Detector(null, ner);
        var addDetector = new Detector(null, ner, [azureFinder]);
        localDetector.Find("warm up Marisol", null);  // load the NER model before timing

        var results = new JsonArray();
        var patients = Evals.FakePatients(10);
        foreach (var (file, c) in cases)
        {
            string id = (string)c["id"];
            var phiz = new Dictionary<string, (PHIGuard g, PHISession s)>
            {
                ["phizero-local"] = Make(policy, localDetector),
                ["phizero-local+azure"] = Make(policy, addDetector),
            };
            var secrets = new List<string>();
            string context = "", last = "";
            var lastMasked = new Dictionary<string, string>();
            var steps = new JsonArray();
            foreach (Dictionary<object, object> step in (List<object>)c["steps"])
            {
                string? prev = step.TryGetValue("previous_turn", out var pt) ? S(pt) : null;
                if (step.TryGetValue("agent_turn", out var at)) { context = S(at); foreach (var (_, p) in phiz) p.s.NoteAgentTurn(S(at)); continue; }
                if (step.TryGetValue("remember", out var r))
                {
                    var m = (Dictionary<object, object>)r;
                    secrets.Add(S(m["value"]));
                    foreach (var (_, p) in phiz) p.s.Remember(S(m["label"]), S(m["value"]));
                    continue;
                }
                if (step.TryGetValue("remember_patients", out var rp))
                {
                    foreach (var pa in patients.Take(int.Parse(S(rp))))
                    {
                        secrets.AddRange([pa.Name, pa.Address]);
                        foreach (var (_, p) in phiz) { p.s.Remember("NAME", pa.Name); p.s.Remember("ADDRESS", pa.Address); }
                    }
                    continue;
                }
                if (step.TryGetValue("watch", out var w))
                {
                    var m = (Dictionary<object, object>)w;
                    var vals = ((List<object>)m["values"]).Select(S).ToList();
                    secrets.AddRange(vals);
                    foreach (var (_, p) in phiz) p.s.Watch(S(m["label"]), vals);
                    continue;
                }
                if (step.TryGetValue("guard_watch_patients", out var gw))
                {
                    var names = patients.Take(int.Parse(S(gw))).Select(p => p.Name).ToList();
                    secrets.AddRange(names);
                    foreach (var (_, p) in phiz) p.g.Watch("NAME", names);
                    continue;
                }
                if (step.ContainsKey("unsure")) { foreach (var (_, p) in phiz) p.s.NoteUnsure(L(step, "unsure")); continue; }

                string kind = new[] { "mask", "scrub", "tool_result", "unmask", "unmask_last", "for_tts", "tts_stream" }.First(step.ContainsKey);
                var row = new JsonObject { ["kind"] = kind };
                if (kind is "unmask" or "unmask_last")
                {   // putting values back after the AI: PHIZero only; Azure de-id returns no map back
                    foreach (var (n, p) in phiz)
                    {
                        string back = kind == "unmask" ? p.s.Unmask(S(step["unmask"])) : p.s.Unmask(lastMasked[n]);
                        bool ok = kind == "unmask" ? L(step, "present").All(back.Contains)
                            : ((Dictionary<object, object>)step["count"]).All(kv => Regex.Matches(back, Regex.Escape(S(kv.Key))).Count == int.Parse(S(kv.Value)));
                        row[n] = new JsonObject { ["restored"] = ok };
                    }
                    row["azure-redact"] = new JsonObject { ["restored"] = false, ["note"] = "no way back from [tags]" };
                    row["azure-surrogate"] = new JsonObject { ["restored"] = false, ["note"] = "no way back from surrogates" };
                    steps.Add(row);
                    continue;
                }
                var stepSecrets = secrets.Concat(L(step, "no_leak")).ToList();
                string input = kind switch
                {
                    "mask" => S(step["mask"]), "scrub" => S(step["scrub"]), "tool_result" => S(step["tool_result"]),
                    "for_tts" => S(step["for_tts"]), _ => string.Concat(((List<object>)step["tts_stream"]).Select(S)),
                };
                if (step.TryGetValue("expect", out var ex) && kind != "for_tts")  // a for_tts expect is the exact voice text, not masks
                {
                    stepSecrets.AddRange(Spans(S(ex), input));
                    // a word the expect line keeps as an everyday word ("mark it down" vs the name Mark) is not scanned for
                    var kept = Regex.Matches(Tok.Replace(S(ex), " ").ToLowerInvariant(), "[a-z]+").Select(x => x.Value).ToHashSet();
                    stepSecrets = stepSecrets.Select(v => v.Any(char.IsDigit) ? v
                        : string.Join(" ", v.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !kept.Contains(w.ToLowerInvariant()))))
                        .Where(v => v.Length > 0).ToList();
                }
                row["input"] = input;
                bool onTts = kind is "for_tts" or "tts_stream";
                // Azure alone: each text on its own (a stream: each chunk as it comes), output used as is
                foreach (var (n, op) in new[] { ("azure-redact", DeidentificationOperationType.Redact), ("azure-surrogate", DeidentificationOperationType.Surrogate) })
                {
                    string outp = kind == "tts_stream"
                        ? string.Concat(((List<object>)step["tts_stream"]).Select(ch => Deid(n, S(ch), op)))
                        : Deid(n, input, op);
                    row[n] = Tok.IsMatch(input) || input.Contains("[PHO")  // input already holds a PHIZero token: not a fair Azure test
                        ? new JsonObject { ["skipped"] = "input holds a PHIZero token" }
                        : Score(step, outp, outp, stepSecrets, onTts);
                }
                if (kind is "mask" or "scrub")  // Azure alone, with the question before it sent along (the context PHIZero uses)
                {
                    string ctx = prev ?? context;
                    string outp = ctx.Length > 0 ? Deid("azure-redact+question", ctx + "\n" + input, DeidentificationOperationType.Redact)
                        : Deid("azure-redact+question", input, DeidentificationOperationType.Redact);
                    int cut = ctx.Length > 0 ? outp.IndexOf('\n') : -1;
                    var answer = cut >= 0 ? outp[(cut + 1)..] : outp;
                    row["azure-redact+question"] = Score(step, answer, answer, stepSecrets, false);
                }
                foreach (var (n, p) in phiz)
                {
                    var e = E(n);
                    var sw = Stopwatch.StartNew();
                    string outp, cloud;
                    if (kind == "mask") { outp = cloud = p.s.Mask(input, prev); lastMasked[n] = outp; }
                    else if (kind == "scrub") outp = cloud = p.g.Scrub(input);
                    else if (kind == "tool_result") outp = cloud = (string)p.s.ToolResult(S(step["tool"]), input)!;
                    else if (kind == "for_tts")
                    {
                        var route = p.s.ForTts(input, S(step["engine"]));
                        outp = route.Text;
                        cloud = route.Engine == S(step["engine"]) ? route.Text : "";  // routed to the local voice: the cloud TTS gets nothing
                    }
                    else
                    {
                        var st = p.s.TtsStream(S(step["engine"]));
                        var routes = ((List<object>)step["tts_stream"]).SelectMany(ch => st.Push(S(ch))).Concat(st.End()).ToList();
                        outp = string.Concat(routes.Select(x => x.Text));
                        cloud = string.Concat(routes.Where(x => x.Engine == S(step["sent_to"])).Select(x => x.Text));
                    }
                    e.Ms.Add(sw.Elapsed.TotalMilliseconds);
                    e.Calls++;
                    row[n] = Score(step, outp, cloud, stepSecrets, onTts);
                }
                last = input;
                steps.Add(row);
            }
            results.Add(new JsonObject { ["file"] = file, ["id"] = id, ["steps"] = steps });
        }

        // entity types outside the spec (tools/azure-live/extra-types.json): where Azure may find more
        var extra = new JsonArray();
        var extraFile = Path.Combine(root, "tools", "azure-live", "extra-types.json");
        foreach (var x in JsonNode.Parse(File.ReadAllText(extraFile))!["cases"]!.AsArray())
        {
            string text = (string)x!["text"]!;
            var vals = x["values"]!.AsArray().Select(v => (string)v!).ToList();
            bool Hid(string outp) => vals.All(v => !outp.Contains(v, StringComparison.OrdinalIgnoreCase));
            string az = Deid("azure-redact", text, DeidentificationOperationType.Redact);
            string loc = Make(policy, localDetector).Item2.Mask(text, "");
            string add = Make(policy, addDetector).Item2.Mask(text, "");
            extra.Add(new JsonObject
            {
                ["type"] = (string)x["type"]!, ["input"] = text,
                ["azure-redact"] = new JsonObject { ["out"] = az, ["hidden"] = Hid(az) },
                ["phizero-local"] = new JsonObject { ["out"] = loc, ["hidden"] = Hid(loc) },
                ["phizero-local+azure"] = new JsonObject { ["out"] = add, ["hidden"] = Hid(add) },
            });
        }

        var totals = new JsonObject();
        foreach (var n in new[] { "azure-redact", "azure-redact+question", "azure-surrogate", "phizero-local", "phizero-local+azure" })
        {
            var rows = results.SelectMany(cs => cs!["steps"]!.AsArray().Select(st => (cs: cs!, st: st!))).Where(x => x.st[n] is JsonObject).ToList();
            var scored = rows.Where(x => x.st[n]!["leaks"] is not null).ToList();
            var restores = rows.Where(x => x.st[n]!["restored"] is not null).ToList();
            int CaseCount(Func<JsonNode, bool> bad) => scored.GroupBy(x => (string)x.cs["id"]!).Count(g => g.Any(x => bad(x.st[n]!)));
            totals[n] = new JsonObject
            {
                ["steps_scored"] = scored.Count,
                ["steps_with_leak"] = scored.Count(x => (int)x.st[n]!["leaks"]! > 0),
                ["cases_with_leak"] = CaseCount(s => (int)s["leaks"]! > 0),
                ["steps_with_overmask"] = scored.Count(x => x.st[n]!["overmask"]!.AsArray().Count > 0),
                ["cases_with_overmask"] = CaseCount(s => s["overmask"]!.AsArray().Count > 0),
                ["cases_clean"] = scored.GroupBy(x => (string)x.cs["id"]!).Count(g => g.All(x => (int)x.st[n]!["leaks"]! == 0 && x.st[n]!["overmask"]!.AsArray().Count == 0)),
                ["cases"] = scored.Select(x => (string)x.cs["id"]!).Distinct().Count(),
                ["tts_steps_with_value_to_cloud_tts"] = scored.Count(x => (string)x.st["kind"]! is "for_tts" or "tts_stream" && (int)x.st[n]!["leaks"]! > 0),
                ["tts_steps"] = scored.Count(x => (string)x.st["kind"]! is "for_tts" or "tts_stream"),
                ["restore_steps_ok"] = restores.Count(x => (bool)x.st[n]!["restored"]!),
                ["restore_steps"] = restores.Count,
            };
        }
        var engines = new JsonObject();
        foreach (var e in eng.Values)
        {
            e.Ms.Sort();
            engines[e.Name] = new JsonObject
            {
                ["calls"] = e.Calls, ["utf8_bytes_sent_to_azure"] = e.Name.StartsWith("azure") || e.Name.Contains("Azure part") ? e.Bytes : 0,
                ["median_ms_per_text"] = e.Ms.Count > 0 ? Math.Round(e.Ms[e.Ms.Count / 2], 1) : null,
                ["p90_ms_per_text"] = e.Ms.Count > 0 ? Math.Round(e.Ms[(int)(e.Ms.Count * 0.9)], 1) : null,
            };
        }
        var doc = new JsonObject
        {
            ["spec_ref"] = File.Exists(Path.Combine(spec, ".ref")) ? File.ReadAllText(Path.Combine(spec, ".ref")).Trim() : "",
            ["when_utc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            ["totals"] = totals, ["engines"] = engines,
            ["extra_types"] = extra, ["extra_types_hidden"] = new JsonObject
            {
                ["of"] = extra.Count,
                ["azure-redact"] = extra.Count(x => (bool)x!["azure-redact"]!["hidden"]!),
                ["phizero-local"] = extra.Count(x => (bool)x!["phizero-local"]!["hidden"]!),
                ["phizero-local+azure"] = extra.Count(x => (bool)x!["phizero-local+azure"]!["hidden"]!),
            },
            ["cases"] = results,
        };
        File.WriteAllText(o["compare-text"], doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(new JsonObject { ["totals"] = totals.DeepClone(), ["engines"] = engines.DeepClone() }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    static (PHIGuard, PHISession) Make(Policy policy, Detector d)
    {
        var g = new PHIGuard(policy, d);
        return (g, g.Session("s"));
    }

    /// <summary>The values an "expect" line masks: the input text where the expect line has a [TOKEN].</summary>
    static IEnumerable<string> Spans(string expect, string input)
    {
        if (!Tok.IsMatch(expect)) return [];
        var pattern = "^" + string.Join("(.+?)", Tok.Split(expect).Where((_, i) => i % 2 == 0).Select(Regex.Escape)) + "$";
        var m = Regex.Match(input, pattern, RegexOptions.Singleline);
        // a value that the expect line itself keeps as an everyday word ("mark it down for Mark") cannot be scanned for
        var kept = Regex.Matches(Tok.Replace(expect, " ").ToLowerInvariant(), "[a-z]+").Select(x => x.Value).ToHashSet();
        return m.Success ? m.Groups.Values.Skip(1).Select(g => g.Value.Trim(' ', ',', '.'))
            .Where(v => v.Length > 0 && !kept.Contains(v.ToLowerInvariant())) : [];
    }

    /// <summary>Same score for every engine. outp: the text as changed; sent: what goes on (for TTS: to the cloud voice).</summary>
    static JsonObject Score(Dictionary<object, object> step, string outp, string sent, List<string> secrets, bool tts)
    {
        var leaks = LeakScan.ScanTextDetail(sent, secrets.Distinct().Select(v => new Secret(v)).ToList());
        var over = new JsonArray();
        foreach (var p in L(step, "present").Where(p => !Tok.IsMatch(p))) if (!outp.Contains(p)) over.Add($"lost: {p}");
        int left = L(step, "absent").Count(a => sent.Contains(a));  // a part of a value left in: a leak, not an over-mask
        bool ttsExpect = tts && step.ContainsKey("for_tts") && step.ContainsKey("expect");
        if (step.TryGetValue("expect", out var ex) && !ttsExpect && !Tok.IsMatch(S(ex)) && outp != S(ex)) over.Add("changed text that must stay");
        // v0.8: a for_tts step with expect names the exact voice text (an unknown token becomes "that detail"); else a clean sentence must not change
        if (ttsExpect && outp != S(step["expect"])) over.Add("voice text not as the spec expects");
        if (!ttsExpect && tts && step.TryGetValue("route", out var rt) && S(((Dictionary<object, object>)rt)["action"]) == "clean" && outp != S(step["for_tts"]))
            over.Add("changed a clean sentence");
        var kinds = leaks.Values.Concat(Enumerable.Repeat("part left", left)).Select(v => (JsonNode)v).ToArray();
        return new JsonObject { ["out"] = outp, ["leaks"] = leaks.Count + left, ["leak_kinds"] = new JsonArray(kinds), ["overmask"] = over };
    }
}
