namespace Wiaoj.Http.Tests.Unit;

public sealed class RefactorRegressionTests {
    [Fact]
    public void Non_finite_quality_is_rejected() => Assert.Empty(AcceptLanguageHeader.Parse("en;q=NaN"));

    [Theory]
    [InlineData("X Bad")] [InlineData("X:Bad")] [InlineData("X\r\nBad")]
    public void Vary_rejects_invalid_field_tokens(string field) => Assert.Throws<ArgumentException>(() => VaryList.Of(field));

    [Fact]
    public void Query_encoding_distinguishes_values_from_pair_separators() {
        Assert.NotEqual(QueryCanonicalTests.Build(("a", "1&b=2")), QueryCanonicalTests.Build(("a", "1"), ("b", "2")));
        Assert.NotEqual(QueryCanonicalTests.Build(("a=b", "c")), QueryCanonicalTests.Build(("a", "b=c")));
    }

    [Fact]
    public void Cache_formatting_rejects_bypassed_negative_duration() => Assert.Throws<ArgumentOutOfRangeException>(() => new CacheControl { MaxAge = -1 }.ToString());

    [Fact]
    public void Link_relation_cannot_inject_quoted_parameters() => Assert.Throws<ArgumentException>(() => LinkHeader.Format("/x", "next\"; title=\"injected"));

    [Fact]
    public void Invalid_default_entity_tag_is_not_a_validator() => Assert.False(default(EntityTag).StronglyMatches(default));

    [Fact]
    public void Entity_tag_rejects_characters_above_obs_text_range() => Assert.False(EntityTag.TryParse("\"\u0100\"", out _));
}
