using PHIZero.Detection;

namespace PHIZero.Tests;

/// <summary>v0.8.1: the keep-dates-and-places setting (expert determination). The spoken-email and SSN rules are
/// shared cases in spec/cases/spoken-email-ssn.yaml (SpecCaseTests runs them); tests/test_v081.py in
/// opencareLabs/phizero is the Python side of these.</summary>
public class V081Tests
{
    static PHIGuard KeepGuard()
    {
        var p = TestPaths.TestPolicy();
        p.Detection.KeepDatesPlaces = true;
        return new PHIGuard(p, new Detector(p.Detection, TestPaths.NerDir));
    }

    [Fact]
    public void KeepDatesPlacesIsOffByDefault()
    {
        Assert.False(new Policy().Detection.KeepDatesPlaces);
        Assert.True(Policy.Parse("detection: {keep_dates_places: true}").Detection.KeepDatesPlaces);
    }

    [Fact]
    public void SafeHarborDefaultMasksDatesAndPlaces()
    {
        var o = TestPaths.Guard().Session("v081-sh").Mask("I flew back from Chicago on the 21st of May.", "");
        Assert.DoesNotContain("Chicago", o);
        Assert.DoesNotContain("21st of May", o);
    }

    [Fact]
    public void KeepDatesPlacesKeepsThem()
    {
        const string text = "I flew back from Chicago on the 21st of May.";
        Assert.Equal(text, KeepGuard().Session("v081-k1").Mask(text, ""));
    }

    [Theory]
    [InlineData("What is your date of birth?", "March 3rd, 1958.", "1958")]
    [InlineData("", "I was born on May 9, 1960.", "1960")]
    [InlineData("", "I live at 42 Larkspur Lane.", "Larkspur")]
    [InlineData("", "My name is Marisol Quentaro.", "Quentaro")]
    [InlineData("", "My mother is ninety-three years old.", "ninety-three")]
    [InlineData("", "My record number is MRN 448812.", "448812")]
    public void KeepDatesPlacesStillMasksTheRest(string prev, string text, string gone)
    {
        var o = KeepGuard().Session("v081-k2").Mask(text, prev);
        Assert.DoesNotContain(gone, o);
    }

    // ---- the read-back set (spec/readback-set.yaml, 200 replies, made by tools/make_readback_set.py in phizero) ----

    [V081SpecFact]
    public void ReadBackSetGateOnAndOff()
    {
        var doc = (Dictionary<object, object>)new YamlDotNet.Serialization.DeserializerBuilder().Build()
            .Deserialize<object>(File.ReadAllText(Path.Combine(TestPaths.Spec, "readback-set.yaml")))!;
        var on = Evals.ReadBack(() => new PHIGuard(TestPaths.TestPolicy(), TestPaths.Detector), doc, gate: true);
        var off = Evals.ReadBack(() => new PHIGuard(TestPaths.TestPolicy(), TestPaths.Detector), doc, gate: false);
        Assert.Equal(200, on.Replies);
        Assert.Equal(0, on.Leaks);
        // The only over-blocks: a visit date with a year, which the shared date-of-birth rule labels DOB.
        Assert.All(on.Wrong, w => Assert.StartsWith("visit-date-with-year-", w));
        Assert.True(on.OverBlocks <= 5, $"{on.OverBlocks} over-blocks");
        Assert.Equal((100, 0), (off.Leaks, off.OverBlocks));  // without the gate every record value is read out
        // proof run: PHIZERO_EVIDENCE_OUT=docs/proof/evidence-v081/readback-set-dotnet.json dotnet test --filter ReadBackSetGateOnAndOff
        if (Environment.GetEnvironmentVariable("PHIZERO_EVIDENCE_OUT") is { Length: > 0 } outFile)
            File.WriteAllText(outFile, System.Text.Json.JsonSerializer.Serialize(new
            {
                about = "Read-back gate eval (v0.8.1): spec/readback-set.yaml (200 replies) with the gate on and off. Counts only.",
                date_utc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), phizero = "dotnet", spec = File.ReadAllText(Path.Combine(TestPaths.Spec, ".ref")).Trim(),
                runs = new[] { on, off },
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower }) + "\n");
    }
}

sealed class V081SpecFactAttribute : FactAttribute
{
    public V081SpecFactAttribute() => Skip = File.Exists(Path.Combine(TestPaths.Spec, "readback-set.yaml"))
        ? null : "needs the v0.8.1 shared spec (PHIZeroSpecRef is older)";
}
