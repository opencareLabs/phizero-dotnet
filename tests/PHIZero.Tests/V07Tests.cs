using PHIZero.Detection;

namespace PHIZero.Tests;

/// <summary>v0.7: <c>not_if_before</c> / <c>not_if_after</c> on a rule, and everyday-word employer names
/// (the shared cases are in spec/cases/details.yaml).</summary>
public class V07DetailTests
{
    static RecognizerRule Rule(string entity) => Rules.Recognizers.Single(r => r.Entity == entity);

    [V07SpecTheory]
    [InlineData("The building is 100 years old.", "100", true)]
    [InlineData("We live in a 100-year-old house.", "100", true)]
    [InlineData("It's 95 years old, that piano.", "95", true)]
    [InlineData("My mother is 93 years old.", "93", false)]
    [InlineData("Ninety-three years old.", "Ninety-three", false)]
    [InlineData("The patient at the care home is 97 years old.", "97", false)]
    [InlineData("He's a 94-year-old retired teacher.", "94", false)]
    [InlineData("My house-proud aunt is 96 years old.", "96", false)]
    public void AgeOfAThingIsRuledOut(string text, string value, bool ruledOut)
    {
        int a = text.IndexOf(value, StringComparison.Ordinal);
        Assert.Equal(ruledOut, RulesFinder.RuledOut(Rule("PHZ_AGE_OVER_89"), text, a, a + value.Length));
    }

    [Fact]
    public void RulesWithoutTheFieldsRuleNothingOut() =>
        Assert.False(RulesFinder.RuledOut(Rule("PHZ_PLATE"), "The building is KJ51 ZRW", 16, 24));

    [V07SpecTheory]
    [InlineData("i work at home depot on mondays", "home depot")]
    [InlineData("my employer is dollar general", "dollar general")]
    [InlineData("I work at the local bank.", null)]
    [InlineData("I drive for home depot.", null)]
    public void EverydayEmployerNameMasksOnlyTheName(string text, string? name)
    {
        var finds = new RulesFinder().Find(text, null).Where(f => f.Entity == "PHZ_EMPLOYER_NAME")
            .Select(f => text[f.Start..f.End]).ToList();
        Assert.Equal(name is null ? [] : [name], finds);
    }
}

/// <summary>Runs only when the fetched shared spec has the v0.7 rules. While PHIZeroSpecRef still names a commit
/// on phizero main from before v0.7, these are skipped in the <c>dotnet</c> job and run in the <c>next-spec</c> job.</summary>
static class V07Spec
{
    public static readonly string? Skip = Rules.Recognizers.Any(r => r.Entity == "PHZ_EMPLOYER_NAME")
        ? null : "needs the v0.7 shared spec (PHIZeroSpecRef is older)";
}

sealed class V07SpecTheoryAttribute : TheoryAttribute
{
    public V07SpecTheoryAttribute() => Skip = V07Spec.Skip;
}