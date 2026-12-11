namespace Wiaoj.Http.Tests.Unit;

public sealed class LanguageNegotiationTests {
    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData(" , , ", "")]
    [InlineData("de, fr, en", "de|fr|en")]
    [InlineData("en;q=.8, tr;q=1.000", "tr|en")]
    [InlineData("en;q=0, tr;q=0.001", "tr|en")]
    [InlineData("en;q=1.1, tr;q=-1, de;q=abc", "")]
    [InlineData("en;q=Infinity", "")]
    [InlineData("en;q=1e0, tr;q=+1", "")]
    [InlineData("tr_TR, en--US, tr-TR", "tr-TR")]
    [InlineData("xx-INVALIDLONGTAG, tr-tr;q=0.8, en;q=0.5, *;q=0.1, de;q=0, fr;q=1.5, tr", "tr|tr-TR|en|*|de")]
    [InlineData("*;q=0.5, en;q=0.5", "*|en")]
    [InlineData("en, en;q=.5", "en|en")]
    [InlineData(" ;q=1, ;, tr", "tr")]
    [InlineData(" en ; Q=0.5 , tr;q=1 ", "tr|en")]
    public void Header_parsing_filters_and_stably_sorts(string? input, string expected) {
        var ranges = AcceptLanguageParser.Parse(input);
        Assert.Equal(expected.Length == 0 ? [] : expected.Split('|'), ranges.Select(x => x.Range));
        Assert.All(ranges, range => Assert.InRange(range.Quality, 0d, 1d));
    }

    [Fact]
    public void Quality_values_are_preserved_and_wildcard_is_explicit() {
        var ranges = AcceptLanguageParser.Parse("tr;q=.7, *;q=.2");
        Assert.Equal(new AcceptLanguageRange("tr", .7), ranges[0]);
        Assert.False(ranges[0].IsWildcard);
        Assert.True(ranges[1].IsWildcard);
        Assert.Equal(.2, ranges[1].Quality);
    }

    [Theory]
    [InlineData("tr-TR", "tr")]
    [InlineData("zh-Hant-HK", "zh-Hant")]
    [InlineData("zh-TW", "zh")]
    [InlineData("pt-BR", "pt")]
    [InlineData("en-u-ca-gregory", "en")]
    [InlineData("xx", "")]
    public void Both_lookup_overloads_follow_prefix_fallback(string input, string expected) {
        string[] available = ["en", "tr", "zh", "zh-Hant", "pt"];
        IReadOnlySet<string> set = new HashSet<string>(available, StringComparer.OrdinalIgnoreCase);
        var tag = LanguageTag.Parse(input);
        Assert.Equal(expected.Length > 0, LanguageMatcher.TryLookup(tag, (IReadOnlyCollection<string>)available, out var collectionMatch));
        Assert.Equal(expected, collectionMatch);
        Assert.Equal(expected.Length > 0, LanguageMatcher.TryLookup(tag, set, out var setMatch));
        Assert.Equal(expected, setMatch);
    }

    [Fact]
    public void Lookup_uses_exact_match_before_parent_and_collection_ignores_case() {
        Assert.True(LanguageMatcher.TryLookup(LanguageTag.Parse("tr-TR"), (IReadOnlyCollection<string>)new[] { "TR", "TR-tr" }, out var match));
        Assert.Equal("tr-TR", match);
    }

    [Fact]
    public void Set_comparer_is_owned_by_caller() {
        IReadOnlySet<string> sensitive = new HashSet<string>(["TR"], StringComparer.Ordinal);
        Assert.False(LanguageMatcher.TryLookup(LanguageTag.Parse("tr"), sensitive, out var match));
        Assert.Equal("", match);
    }

    [Fact]
    public void Empty_tag_and_empty_available_set_do_not_match() {
        Assert.False(LanguageMatcher.TryLookup(default, (IReadOnlyCollection<string>)new[] { "en" }, out var a));
        Assert.False(LanguageMatcher.TryLookup(LanguageTag.Parse("en"), (IReadOnlyCollection<string>)Array.Empty<string>(), out var b));
        Assert.Equal("", a);
        Assert.Equal("", b);
    }

    [Theory]
    [InlineData("xx, *;q=.9, pt-BR;q=.5, en;q=.4", "pt")]
    [InlineData("*", "")]
    [InlineData("en;q=0, tr;q=.5", "tr")]
    [InlineData("xx, yy", "")]
    [InlineData("", "")]
    [InlineData("tr;q=.2, en;q=.9", "en")]
    public void Best_lookup_respects_order_and_skips_wildcard(string header, string expected) {
        string[] available = ["en", "tr", "pt"];
        var ranges = AcceptLanguageParser.Parse(header);
        Assert.Equal(expected.Length > 0, LanguageMatcher.TryLookupBest(ranges, (IReadOnlyCollection<string>)available, out var a));
        Assert.Equal(expected.Length > 0, LanguageMatcher.TryLookupBest(ranges, (IReadOnlySet<string>)new HashSet<string>(available), out var b));
        Assert.Equal(expected, a);
        Assert.Equal(a, b);
    }

    [Fact]
    public void Best_lookup_skips_invalid_manually_constructed_range() {
        AcceptLanguageRange[] ranges = [new("???", 1), new("*", .9), new("tr-TR", .8)];
        Assert.True(LanguageMatcher.TryLookupBest(ranges, (IReadOnlyCollection<string>)new[] { "tr" }, out var match));
        Assert.Equal("tr", match);
    }
}
