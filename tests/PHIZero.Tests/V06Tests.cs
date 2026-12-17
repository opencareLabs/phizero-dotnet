using OpenTelemetry;
using OpenTelemetry.Trace;
using PHIZero.Detection;
using PHIZero.Telemetry;

namespace PHIZero.Tests;

/// <summary>v0.6: ages over 89, employers, vehicle plates (the shared cases are in spec/cases/details.yaml).</summary>
public class V06DetailTests
{
    [Theory]
    [InlineData("Quillon Freight", true)]
    [InlineData("quillon freight", true)]
    [InlineData("Home Depot", true)]
    [InlineData("kwillon frate", true)]
    [InlineData("home", false)]
    [InlineData("kids", false)]
    [InlineData("myself", false)]
    [InlineData("the school", false)]
    [InlineData("9", false)]
    [InlineData("", false)]
    public void NotEveryday(string value, bool ok) => Assert.Equal(ok, RulesFinder.Validate("not_everyday", value));

    [Theory]
    [InlineData("KJ51 ZRW", true)]
    [InlineData("kj51 zrw", true)]
    [InlineData("K J five one, Z R W", true)]
    [InlineData("7ABC123", true)]
    [InlineData("8-XYZ-42", true)]
    [InlineData("seven A B C one two three", true)]
    [InlineData("are", false)]
    [InlineData("3", false)]
    [InlineData("complete", false)]
    [InlineData("ABCDEF", false)]
    [InlineData("123456", false)]
    [InlineData("A1 B2 C3 D4 E5 F6 G7", false)]  // 14 letters and digits: longer than any plate
    public void PlateLike(string value, bool ok) => Assert.Equal(ok, RulesFinder.Validate("plate_like", value));

    [Fact]
    public void OldValidatorsStillIgnoreSpacesAndDashes()
    {
        Assert.True(RulesFinder.Validate("nhs_mod11", "485 777 3457"));
        Assert.True(RulesFinder.Validate("nhs_mod11", "721-004-9835"));
        Assert.False(RulesFinder.Validate("nhs_mod11", "485 777 3458"));
        Assert.True(RulesFinder.Validate("dea_luhn", "BQ3141594"));
    }

    [Theory]
    [InlineData("My mother is ninety-three years old.", "AGE", "ninety-three")]
    [InlineData("I work at Quillon Freight as a forklift driver.", "EMPLOYER", "Quillon Freight")]
    [InlineData("My car plate is KJ51 ZRW, I parked outside.", "PLATE", "KJ51 ZRW")]
    public void OnlyTheValueIsMaskedNotTheCueWords(string text, string label, string value)
    {
        var spans = TestPaths.Detector.Find(text).Where(s => s.Label == label).Select(s => text[s.Start..s.End]).ToList();
        Assert.Equal([value], spans);
    }
}

/// <summary>v0.6: span event names off the allow-list are renamed (default) or dropped.</summary>
public class V06TraceEventTests
{
    static System.Diagnostics.Activity Run(PHIGuard guard, string source, UnknownEventNames mode, params string[] names)
    {
        var exported = new List<System.Diagnostics.Activity>();
        var src = new System.Diagnostics.ActivitySource(source);
        using (var tp = OpenTelemetry.Sdk.CreateTracerProviderBuilder().AddSource(source)
                   .SetSampler(new OpenTelemetry.Trace.AlwaysOnSampler())
                   .AddProcessor(new PHIZero.Telemetry.PHIScrubProcessor(guard, ["tts.routed"], mode))
                   .AddInMemoryExporter(exported).Build())
        {
            using var a = src.StartActivity("turn")!;
            foreach (var n in names)
                a.AddEvent(new System.Diagnostics.ActivityEvent(n,
                    tags: new System.Diagnostics.ActivityTagsCollection { ["text"] = "Caller: Marisol Quentaro" }));
        }
        return Assert.Single(exported);
    }

    [Fact]
    public void DropLeavesOutEventsOffTheAllowListAndKeepsOrder()
    {
        var guard = TestPaths.Guard();
        guard.Session("t").Remember("NAME", "Marisol Quentaro");
        var span = Run(guard, "phz-v06-drop", UnknownEventNames.Drop,
                       "caller Marisol Quentaro said hi", "tts.routed", "Quentaro", "exception", "tts.routed");
        Assert.Equal(["tts.routed", "exception", "tts.routed"], span.Events.Select(e => e.Name));
        var tags = string.Join(" ", span.Events.SelectMany(e => e.Tags).Select(t => t.Value));
        Assert.Empty(LeakScan.ScanText(tags, [new("Marisol Quentaro", "NAME")]));
        Assert.Contains("Caller:", tags);
        Assert.Equal(2, guard.Ledger.Count("trace", "blocked"));
    }

    [Fact]
    public void RenameIsStillTheDefault()
    {
        var guard = TestPaths.Guard();
        var span = Run(guard, "phz-v06-rename", UnknownEventNames.Rename, "caller Marisol said hi", "tts.routed");
        Assert.Equal(["phizero.event", "tts.routed"], span.Events.Select(e => e.Name));
        Assert.Equal(UnknownEventNames.Rename, default);
    }

    [Theory]
    [InlineData("")]
    [InlineData("exception ")]
    [InlineData("EXCEPTION")]
    [InlineData("tts.routed\n")]
    [InlineData("phizero.event2")]
    public void AllowListIsExact(string name)
    {
        var span = Run(TestPaths.Guard(), "phz-v06-exact-" + name.GetHashCode(), UnknownEventNames.Drop, name);
        Assert.Empty(span.Events);
    }

    [Fact]
    public void AllEventsKeptWhenAllAreAllowed()
    {
        var span = Run(TestPaths.Guard(), "phz-v06-all", UnknownEventNames.Drop, "tts.routed", "exception");
        Assert.Equal(["tts.routed", "exception"], span.Events.Select(e => e.Name));
    }
}
