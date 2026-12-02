namespace Wiaoj.Http.Tests.Unit;

public sealed class NativeSplitRegressionTests {
    [Theory]
    [InlineData(",en", 2)]
    [InlineData("en,", 2)]
    [InlineData("en,,tr", 3)]
    [InlineData(",,", 3)]
    [InlineData("bad_tag,,en,", 4)]
    [InlineData("en; ;q=.5,,tr;q=0", 3)]
    public void Empty_and_invalid_entries_consume_input_budget(string input, int items) {
        Assert.Equal(HttpParseStatus.Success, AcceptLanguageHeader.TryParse(input, out _, new(input.Length, items)));
        Assert.Equal(HttpParseStatus.LimitExceeded, AcceptLanguageHeader.TryParse(input, out var rejected, new(input.Length, items - 1)));
        Assert.Empty(rejected);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \t")]
    public void Empty_or_whitespace_language_input_needs_no_items(string input) {
        Assert.Equal(HttpParseStatus.Success, AcceptLanguageHeader.TryParse(input, out var result, new(input.Length, 0)));
        Assert.Empty(result);
    }

    [Theory]
    [InlineData("", "", false)]
    [InlineData("", "Accept-Language", false)]
    [InlineData(",", "", true)]
    [InlineData(" , Accept-Language,", "accept-language", true)]
    [InlineData("*", "anything", true)]
    [InlineData("Accept", "Accept-Language", false)]
    public void Vary_membership_preserves_empty_input_and_token_semantics(string header, string field, bool expected) =>
        Assert.Equal(expected, VaryList.HeaderContains(header, field));

    [Fact]
    public void Empty_parameters_and_duplicate_quality_preserve_tolerant_parser() {
        var result = Assert.Single(AcceptLanguageHeader.Parse(",en;;q=.1;;Q=.8;,bad_tag,"));
        Assert.Equal(new AcceptLanguageRange("en", .8), result);
        Assert.Equal("Accept-Encoding, Accept-Language", VaryList.Merge(",Accept-Encoding,,", "Accept-Language").ToString());
    }
}
