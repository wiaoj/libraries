namespace Wiaoj.Http.Tests.Unit;

/// <summary>Remaining, deliberate compatibility restrictions; passing tests do not establish full RFC conformance.</summary>
[Trait("Category", "KnownLimitation")]
public sealed class KnownLimitationsTests {
    [Fact]
    public void Language_parser_currently_accepts_only_subset_of_tag_forms() {
        Assert.False(LanguageTag.TryParse("x-private", out _));
        Assert.False(LanguageTag.TryParse("i-klingon", out _));
        Assert.False(LanguageTag.TryParse("abcd", out _));
    }
    [Fact]
    public void Header_parser_currently_ignores_unknown_parameters_and_last_duplicate_quality_wins() {
        Assert.Equal(1, Assert.Single(AcceptLanguageParser.Parse("en;unknown=yes")).Quality);
        Assert.Equal(.5, Assert.Single(AcceptLanguageParser.Parse("en;q=0;q=.5")).Quality);
        Assert.Equal(.1234, Assert.Single(AcceptLanguageParser.Parse("en;q=.1234")).Quality);
    }
}
