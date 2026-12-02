namespace Wiaoj.Http.Tests.Unit;

public sealed class LanguageTagTests {
    [Theory]
    [InlineData("TR", "tr")]
    [InlineData("TR-tr", "tr-TR")]
    [InlineData("sr-latn-rs", "sr-Latn-RS")]
    [InlineData("zh-hant-tw", "zh-Hant-TW")]
    [InlineData("es-419", "es-419")]
    [InlineData("ca-ES-VALENCIA", "ca-ES-valencia")]
    [InlineData("zh-yue-HK", "zh-yue-HK")]
    [InlineData("abc-def-ghi-jkl", "abc-def-ghi-jkl")]
    [InlineData("en-US-u-ca-gregory", "en-US-u-ca-gregory")]
    [InlineData("ja-u-ca-japanese-nu-jpan", "ja-u-ca-japanese-nu-jpan")]
    [InlineData("EN-T-JA", "en-t-ja")]
    [InlineData("en-0-ABC", "en-0-abc")]
    [InlineData("en-a-ABC-b-DEF", "en-a-abc-b-def")]
    [InlineData("de-1996", "de-1996")]
    [InlineData("de-CH-1901", "de-CH-1901")]
    [InlineData("sl-rozaj-biske", "sl-rozaj-biske")]
    [InlineData("en-x-A-Private", "en-x-a-private")]
    [InlineData("und-latn", "und-Latn")]
    public void Parse_normalizes_case_and_round_trips(string input, string expected) {
        Assert.True(LanguageTag.TryParse(input, out var tag));
        Assert.Equal(expected, tag.Value);
        Assert.Equal(expected, tag.ToString());
        Assert.Equal(expected.Split('-'), tag.Subtags);
        Assert.Equal(expected.Split('-')[0], tag.PrimarySubtag);
        Assert.Equal(tag, LanguageTag.Parse(expected));
        Assert.Equal(tag.GetHashCode(), LanguageTag.Parse(input.ToUpperInvariant()).GetHashCode());
        Assert.False(tag.IsEmpty);
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData(" ")]
    [InlineData("e")] [InlineData("english")] [InlineData("abcd")]
    [InlineData("tr_TR")] [InlineData("tr-")] [InlineData("-tr")]
    [InlineData("en--US")] [InlineData("en-US-Latn")]
    [InlineData("en-Latn-Latn")] [InlineData("en-US-US")]
    [InlineData("en-u")] [InlineData("en-x")] [InlineData("en-u-x")]
    [InlineData("en-a-bbb-a-ccc")] [InlineData("en-a-bbb-A-ccc")]
    [InlineData("de-1996-1996")] [InlineData("sl-rozaj-ROZAJ")]
    [InlineData("en-123456789")] [InlineData("en-ü")]
    [InlineData("en-abc-def-ghi-jkl")] [InlineData("en-US-abc")]
    [InlineData("en-abcd-efgh")] [InlineData("en-1234-xy")]
    [InlineData(" en")] [InlineData("en ")] [InlineData("en\r\nX")]
    [InlineData("en-!abc")] [InlineData("12-US")]
    [InlineData("en-ab12")] [InlineData("en-a1b")] [InlineData("en-1a")]
    public void Invalid_input_returns_false_resets_out_and_parse_throws(string? input) {
        var tag = LanguageTag.Parse("tr");
        Assert.False(LanguageTag.TryParse(input, out tag));
        Assert.True(tag.IsEmpty);
        Assert.Throws<FormatException>(() => LanguageTag.Parse(input!));
    }

    [Fact]
    public void Default_is_safe_for_all_observers() {
        var tag = default(LanguageTag);
        Assert.True(tag.IsEmpty);
        Assert.False(tag.IsUndetermined);
        Assert.Equal("", tag.Value);
        Assert.Equal("", tag.PrimarySubtag);
        Assert.Equal("", tag.ToString());
        Assert.Empty(tag.Subtags);
        Assert.Empty(tag.FallbackChain());
        Assert.True(tag.Equals((object)default(LanguageTag)));
        Assert.False(tag.Equals(null));
        Assert.False(tag.Equals(""));
        Assert.True(tag == default);
        Assert.True(tag != LanguageTag.Parse("en"));
        Assert.Equal(default(LanguageTag).GetHashCode(), tag.GetHashCode());
    }

    [Theory]
    [InlineData("und", true)] [InlineData("und-Latn", true)] [InlineData("en", false)]
    public void Undetermined_depends_only_on_primary_subtag(string input, bool expected)
        => Assert.Equal(expected, LanguageTag.Parse(input).IsUndetermined);

    [Theory]
    [InlineData("tr", "tr")]
    [InlineData("tr-TR", "tr-TR|tr")]
    [InlineData("zh-Hant-HK", "zh-Hant-HK|zh-Hant|zh")]
    [InlineData("de-CH-1996", "de-CH-1996|de-CH|de")]
    [InlineData("en-u-ca-gregory", "en-u-ca-gregory|en-u-ca|en")]
    [InlineData("en-x-private", "en-x-private|en")]
    [InlineData("en-a-abc-b-def", "en-a-abc-b-def|en-a-abc|en")]
    [InlineData("en-x-a-b", "en-x-a-b|en")]
    public void Fallback_chain_is_ordered_and_never_ends_with_singleton(string input, string expected) {
        var tag = LanguageTag.Parse(input);
        Assert.Equal(expected.Split('|'), tag.FallbackChain().Select(x => x.Value));
        Assert.Equal(expected.Split('|'), tag.FallbackChain().Select(x => x.Value));
    }

    [Fact]
    public void Current_length_boundary_is_35_characters() {
        const string atLimit = "en-x-abcdefgh-abcdefgh-abcdefgh-abc";
        Assert.Equal(35, atLimit.Length);
        Assert.True(LanguageTag.TryParse(atLimit, out _));
        Assert.False(LanguageTag.TryParse(atLimit + "d", out _));
    }
}
