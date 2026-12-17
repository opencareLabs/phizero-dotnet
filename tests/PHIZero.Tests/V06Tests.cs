using PHIZero.Detection;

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
