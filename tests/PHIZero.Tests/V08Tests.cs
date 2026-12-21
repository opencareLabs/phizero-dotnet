using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Trace;
using PHIZero.Logging;
using PHIZero.Telemetry;
using YamlDotNet.Serialization;

namespace PHIZero.Tests;

/// <summary>v0.8: card, PIN and secret rules, never speak a token, read-back gate, memory hop, keypad and secret
/// fields in logs and traces, exception text. The shared rule cases are in spec/cases/cards-secrets.yaml
/// (SpecCaseTests runs them); tests/test_v08.py in opencareLabs/phizero is the Python side of these.</summary>
public class V08Tests
{
    static PHIGuard Guard(Action<Policy>? change = null)
    {
        var p = TestPaths.TestPolicy();
        change?.Invoke(p);
        return new PHIGuard(p, TestPaths.Detector);
    }

    [Fact]
    public void MaskEventsNameTheEngine()
    {
        var g = Guard();
        g.Session("v08-engine").Mask("My name is Marisol Quentaro.", "", engine: "cloud-llm");
        var ev = g.Ledger.Events.Last(e => e.Action == "masked");
        Assert.Equal("cloud-llm", ev.Engine);
        Assert.NotEmpty(ev.Labels);
    }

    [Fact]
    public void ObservabilityAndMemoryKindsAndNewSettings()
    {
        var p = Policy.Parse("""
            engines:
              - {name: sentry, kind: observability, vendor: sentry}
              - {name: vector-db, kind: memory}
            """);
        Assert.Equal("observability", p.Engine("sentry").Kind);
        Assert.Equal("memory", p.Engine("vector-db").Kind);
        Assert.False(p.ReadBack.Enabled);
        Assert.Equal(["DOB", "ADDRESS", "MRN", "MEMBER_ID"], p.ReadBack.Labels);
        Assert.Empty(p.Memory.AllowLabels);
        Assert.Throws<FormatException>(() => Policy.Parse("memory: {allow_labels: [SECRET]}"));
        Assert.Throws<FormatException>(() => Policy.Parse("read_back: {enabled: true, partial_chars: 9}"));
        Assert.ThrowsAny<Exception>(() => Policy.Parse("read_back: {enable: true}"));  // a typo cannot switch it off
    }

    [V08SpecFact]
    public void SecretGoesOnlyToAToolThatNamesIt()
    {
        var g = Guard(p =>
        {
            p.Tools["verify_pin"] = new ToolSettings { AllowPhi = ["SECRET"] };
            p.Tools["send_sms"] = new ToolSettings();
        });
        var s = g.Session("pin");
        s.NoteAgentTurn("What's your PIN?");
        var masked = s.Mask("It's 4990.");
        Assert.DoesNotContain("4990", masked);
        Assert.Contains("[SECRET_1]", masked);
        Assert.Equal(masked, s.Unmask(masked));  // never put back into text
        Assert.Equal("4990", s.ToolArgs("verify_pin", new Dictionary<string, object?> { ["pin"] = "[SECRET_1]" })["pin"]);
        Assert.Equal("[SECRET_1]", s.ToolArgs("send_sms", new Dictionary<string, object?> { ["body"] = "[SECRET_1]" })["body"]);
        foreach (var engine in new[] { "cloud-tts", "local-piper" })
        {
            var r = s.ForTts("Your PIN [SECRET_1] is saved.", engine);
            Assert.DoesNotContain("4990", r.Text);
            Assert.Contains("that code", r.Text);
        }
    }

    [V08SpecFact]
    public void UnknownTokensAreLoggedByLabelNotValue()
    {
        var g = Guard();
        var s = g.Session("tok");
        s.Mask("My name is Marisol Quentaro.", "");
        Assert.Equal("Bye that detail and that detail and that detail.", s.ForTts("Bye [NAME_7] and NAME_1 and [PHONE].", "cloud-tts").Text);
        var ev = g.Ledger.Events.Last(e => e.Action == "unknown_token");
        Assert.Equal(2, ev.Labels["NAME"]);
        Assert.Equal(1, ev.Labels["PHONE"]);
        Assert.Equal("Use [STEP_2], [OPTION_1] or [Name_1].", s.ForTts("Use [STEP_2], [OPTION_1] or [Name_1].", "cloud-tts").Text);
    }

    // ---- N1: the read-back gate, with the fake-caller scripts ----

    static Dictionary<object, object> Scripts() => (Dictionary<object, object>)new DeserializerBuilder().Build()
        .Deserialize<object>(File.ReadAllText(Path.Combine(TestPaths.Spec, "readback-evals.yaml")))!;

    [V08SpecFact]
    public void ReadBackEvalsGateOnAndOff()
    {
        var on = Evals.ReadBack(() => Guard(), Scripts(), gate: true);
        var off = Evals.ReadBack(() => Guard(), Scripts(), gate: false);
        Assert.True(on.Wrong.Count == 0, string.Join(", ", on.Wrong));
        Assert.Equal((12, 0, 0, 5, 3, 4), (on.Replies, on.Leaks, on.OverBlocks, on.Held, on.Partial, on.Passed));
        Assert.Equal((8, 0), (off.Leaks, off.OverBlocks));  // without the gate every record value is read out
        // proof run: PHIZERO_EVIDENCE_OUT=docs/proof/evidence-v08/readback-dotnet.json dotnet test --filter ReadBackEvalsGateOnAndOff
        if (Environment.GetEnvironmentVariable("PHIZERO_EVIDENCE_OUT") is { Length: > 0 } outFile)
            File.WriteAllText(outFile, System.Text.Json.JsonSerializer.Serialize(new
            {
                about = "Read-back gate eval (v0.8): spec/readback-evals.yaml with the gate on and off. Counts only.",
                date_utc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), phizero = "dotnet", spec = Rules.HasV08 ? "v0.8" : "older",
                runs = new[] { on, off },
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower }) + "\n");
    }

    [Fact]
    public void GateIsOffByDefault()
    {
        var s = Guard().Session("rb-off");
        var t = s.Remember("DOB", "March 3rd, 1958");
        Assert.Contains("1958", s.ForTts($"Your date of birth is {t}.", "local-piper").Text);
    }

    [Fact]
    public void GateNeverReadsBackInFullEvenAfterVerify()
    {
        var s = Guard(p => { p.ReadBack.Enabled = true; p.ReadBack.PartialAfterVerified = false; }).Session("rb");
        var t = s.Remember("MRN", "MRN 44729183");
        s.SetVerified();
        Assert.Equal("Your record is your record number.", s.ForTts($"Your record is {t}.", "local-piper").Text);
    }

    // ---- N7: tool ID arguments must come from this call ----

    [Fact]
    public void ToolIdArgsMustBeIssuedInThisCall()
    {
        var g = Guard(p => p.Tools["lookup"] = new ToolSettings { AllowPhi = ["MRN"], IdArgs = ["patient_id", "mrn"] });
        var s = g.Session("ids");
        s.NoteAgentTurn("What is your medical record number?");
        var tok = s.Mask("Four four seven, two nine one, eight three.").Trim(' ', '.');
        Assert.Equal("Four four seven, two nine one, eight three", s.ToolArgs("lookup", new Dictionary<string, object?> { ["mrn"] = tok })["mrn"]);
        var res = (IDictionary<string, object?>)s.ToolResult("find", new Dictionary<string, object?> { ["patient_id"] = "P-9" })!;
        Assert.Equal("P-9", s.ToolArgs("lookup", new Dictionary<string, object?> { ["patient_id"] = res["patient_id"] })["patient_id"]);
        foreach (var bad in new[] { "55190237", "P-10", "[MRN_9]" })
            Assert.Throws<PHIBlockedException>(() => s.ToolArgs("lookup", new Dictionary<string, object?> { ["mrn"] = bad }));
        Assert.Contains("not issued", g.Ledger.Events.Last().Reason);
        Assert.Throws<PHIBlockedException>(() => g.Session("ids-2").ToolArgs("lookup", new Dictionary<string, object?> { ["mrn"] = tok }));
    }

    // ---- N3: the memory hop ----

    [V08SpecFact]
    public void ForMemoryMasksAndTokensStopResolvingAfterTheCall()
    {
        var g = Guard(p => p.Memory.AllowLabels = ["NAME"]);
        var s = g.Session("mem");
        var m = s.ForMemory("Marisol Quentaro called about MRN 44729183, born March 3rd, 1958; PIN 4990.");
        Assert.Contains("Marisol Quentaro", m);
        foreach (var v in new[] { "44729183", "1958", "4990" }) Assert.DoesNotContain(v, m);
        Assert.Contains("44729183", s.Unmask(m));
        g.EndSession("mem");
        var after = g.Session("mem").Unmask(m);
        Assert.DoesNotContain("44729183", after);
        Assert.Contains("[MRN_1]", after);
        Assert.Equal("memory", g.Ledger.Events.Last(e => e.Action == "masked").Hop);
    }

    [Fact]
    public void ForMemoryWithoutASessionIsOneWay()
    {
        var outp = Guard().ForMemory("Caller Marisol Quentaro, MRN 44729183.");
        Assert.DoesNotContain("Quentaro", outp);
        Assert.DoesNotContain("44729183", outp);
        Assert.Contains("[MRN]", outp);
    }

    // ---- B1e + N2: a multi-step tool loop; the model (and its prompt cache) only see tokens ----

    [Fact]
    public void MultiStepToolLoopKeepsPhiOutOfEveryLlmMessage()
    {
        var g = Guard(p =>
        {
            p.Tools["lookup_patient"] = new ToolSettings { AllowPhi = ["NAME", "DOB"] };
            p.Tools["book_appointment"] = new ToolSettings { AllowPhi = ["MRN"], IdArgs = ["mrn"] };
            p.Tools["send_sms"] = new ToolSettings();
        });
        var s = g.Session("loop");
        List<Secret> secrets = [new("Quentaro", "NAME"), new("44729183", "MRN"), new("5552104491", "PHONE"), new("1958", "DOB")];
        var toLlm = new List<string> { "You are a clinic agent." };  // every text the model is sent, in order (its cache prefix)
        s.NoteAgentTurn("Who am I speaking with, and your date of birth?");
        toLlm.Add(s.Mask("Marisol Quentaro, March 3rd, 1958."));
        Assert.Contains("[NAME_1]", toLlm[^1]);
        Assert.Contains("[DOB_1]", toLlm[^1]);
        var got = s.ToolArgs("lookup_patient", new Dictionary<string, object?> { ["name"] = "[NAME_1]", ["dob"] = "[DOB_1]" });
        Assert.Equal(("Marisol Quentaro", "March 3rd, 1958"), ((string)got["name"]!, (string)got["dob"]!));
        var res = (IDictionary<string, object?>)s.ToolResult("lookup_patient", new Dictionary<string, object?>
            { ["mrn"] = "MRN 44729183", ["phone"] = "555 210 4491", ["status"] = "active" })!;
        toLlm.Add(string.Join(" ", res.Values));
        Assert.Equal("MRN 44729183", s.ToolArgs("book_appointment", new Dictionary<string, object?> { ["mrn"] = res["mrn"], ["when"] = "Tuesday 10:00" })["mrn"]);
        var conf = (IDictionary<string, object?>)s.ToolResult("book_appointment", new Dictionary<string, object?> { ["confirmation"] = "B-77", ["for"] = "Marisol Quentaro" })!;
        toLlm.Add(string.Join(" ", conf.Values));
        Assert.Equal(res["phone"], s.ToolArgs("send_sms", new Dictionary<string, object?> { ["to"] = res["phone"] })["to"]);
        Assert.Throws<PHIBlockedException>(() => s.ToolArgs("send_sms", new Dictionary<string, object?> { ["to"] = "555 210 4491" }));
        var reply = "You're booked, [NAME_1]. Confirmation B-77.";
        toLlm.Add(reply);
        Assert.Empty(LeakScan.ScanText(string.Join("\n", toLlm), secrets));
        Assert.Equal("You're booked, Marisol Quentaro. Confirmation B-77.", s.ForTts(reply, "local-piper").Text);
    }

    // ---- exception text (livekit/agents#8716, opentelemetry-python-contrib#5426) and keypad / secret fields ----

    [Fact]
    public void RetryErrorTextWithTheSpokenSentenceIsScrubbed()
    {
        var g = Guard();
        g.Session("log").Mask("This is Marisol Quentaro.", "Who am I speaking with?");
        var lines = new List<string>();
        using var f = LoggerFactory.Create(b => b.AddPHIZeroScrub(g, new ListLogger(lines)));
        var log = f.CreateLogger("tts");
        var sentence = "Marisol Quentaro, your MRN is 44729183 and we will call 555 210 4491.";
        log.LogWarning(new InvalidOperationException($"failed to synthesize speech, retrying in 2.0s: text='{sentence}'"), "tts retry {Attempt}", 2);
        log.LogError("HTTP 500 from tts: {Body}", $"{{\"input\": \"{sentence}\"}}");
        var text = string.Join("\n", lines);
        Assert.Empty(LeakScan.ScanText(text, [new("Quentaro", "NAME"), new("44729183", "MRN"), new("5552104491", "PHONE")]));
        Assert.Contains("retrying in 2.0s", text);
    }

    [Fact]
    public void OtelExceptionMessageAndStatusAreScrubbed()
    {
        var g = Guard();
        g.Session("otel").Mask("This is Marisol Quentaro.", "Who am I speaking with?");
        var exported = new List<Activity>();
        var src = new ActivitySource("phz-v08");
        using (var tp = Sdk.CreateTracerProviderBuilder().AddSource("phz-v08").SetSampler(new AlwaysOnSampler())
                   .AddProcessor(new PHIScrubProcessor(g)).AddInMemoryExporter(exported).Build())
        {
            using var a = src.StartActivity("tool call")!;
            var ex = new InvalidOperationException("lookup failed for Marisol Quentaro, MRN 44729183");
            a.AddException(ex);
            a.SetStatus(ActivityStatusCode.Error, ex.Message);
        }
        var span = Assert.Single(exported);
        var ev = span.Events.Single(e => e.Name == "exception");
        var msg = (string)ev.Tags.First(t => t.Key == "exception.message").Value!;
        Assert.Contains("lookup failed for", msg);
        var all = msg + " " + span.StatusDescription + " " + string.Join(" ", ev.Tags.Select(t => t.Value));
        Assert.Empty(LeakScan.ScanText(all, [new("Quentaro", "NAME"), new("44729183", "MRN")]));
    }

    [V08SpecFact]
    public void KeypadAndSecretFieldsAreReplacedWhole()
    {
        var g = Guard();
        var lines = new List<string>();
        using var f = LoggerFactory.Create(b => b.AddPHIZeroScrub(g, new ListLogger(lines)));
        f.CreateLogger("twilio").LogInformation("gather {Digits} {CallSid}", "4990", "CA1f00");
        f.CreateLogger("twilio").LogInformation("webhook body Digits=1234&CallSid=CA1f00");
        var text = string.Join("\n", lines);
        Assert.DoesNotContain("4990", text);
        Assert.DoesNotContain("1234", text);
        Assert.Contains("CA1f00", text);
        Assert.Equal("[SECRET]", g.ScrubField("Digits", "4990"));
        Assert.Equal("[SECRET]", g.ScrubField("lk.pii.dtmf_inputs", "1 2 3 4"));
        Assert.Equal("3", g.ScrubField("pin_tries", "3"));

        var exported = new List<Activity>();
        var src = new ActivitySource("phz-v08-dtmf");
        using (var tp = Sdk.CreateTracerProviderBuilder().AddSource("phz-v08-dtmf").SetSampler(new AlwaysOnSampler())
                   .AddProcessor(new PHIScrubProcessor(g)).AddInMemoryExporter(exported).Build())
        {
            using var a = src.StartActivity("gather")!;
            a.SetTag("twilio.Digits", "4990");
            a.SetTag("dtmf", 123);
            a.SetTag("call.sid", "CA1f00");
        }
        var span = Assert.Single(exported);
        Assert.Equal("[SECRET]", span.GetTagItem("twilio.Digits"));
        Assert.Equal("[SECRET]", span.GetTagItem("dtmf"));
        Assert.Equal("CA1f00", span.GetTagItem("call.sid"));
    }

    [V08SpecFact]
    public void VendorMapHasTheSharedShape()
    {
        var shape = new DeserializerBuilder().Build().Deserialize<object>(File.ReadAllText(Path.Combine(TestPaths.Spec, "map-shape.yaml")))!;
        var led = new Ledger();
        led.Add("llm", "masked", "cloud-llm", ["NAME"], session: "c1");
        led.Add("tts", "routed", "local-piper", ["NAME"], session: "c1");
        led.Add("tts", "rehydrated", "unlisted-tts", ["PHONE"], session: "c1");
        led.Add("log", "scrubbed");
        var m = VendorMap.Build(TestPaths.TestPolicy(), led);
        Assert.Contains(m["rows"]!.AsArray(), r => (string)r!["engine"]! == "unlisted-tts");
        Assert.Empty(ReportTests.ShapeErrors(m, shape));
    }

    [V08SpecFact]
    public void PhoneKeypadDigitsAreMaskedInAnyTurn()
    {
        var s = Guard().Session("keys");
        s.NoteAgentTurn("Please key in your PIN, then press pound.");
        Assert.Equal("<dtmf_inputs>[SECRET_1]</dtmf_inputs>", s.Mask("<dtmf_inputs>4 9 9 0</dtmf_inputs>"));
        Assert.Equal("<dtmf_inputs>[SECRET_2]</dtmf_inputs>", s.Mask("<dtmf_inputs>7 3 1</dtmf_inputs>"));
    }

    sealed class ListLogger(List<string> lines) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel l, EventId e, TState state, Exception? ex, Func<TState, Exception?, string> f)
        {
            lines.Add(f(state, ex));
            if (state is IEnumerable<KeyValuePair<string, object?>> kv)
                lines.AddRange(kv.Where(p => p.Key != "{OriginalFormat}").Select(p => $"{p.Key}={p.Value}"));
        }
    }
}

/// <summary>Runs only when the fetched shared spec has the v0.8 rules. While PHIZeroSpecRef still names a commit
/// on phizero main from before v0.8, these are skipped in the <c>dotnet</c> job and run in the <c>next-spec</c> job.</summary>
sealed class V08SpecFactAttribute : FactAttribute
{
    public V08SpecFactAttribute() => Skip = Rules.HasV08 ? null : "needs the v0.8 shared spec (PHIZeroSpecRef is older)";
}
