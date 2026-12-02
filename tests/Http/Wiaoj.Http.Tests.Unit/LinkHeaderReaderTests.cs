namespace Wiaoj.Http.Tests.Unit;

public sealed class LinkHeaderReaderTests {
    [Fact]
    public void Quoted_commas_semicolons_targets_and_extensions_round_trip() {
        const string input = "</items?q=a,b>; rel=\"next alternate\"; title=\"a,b; \\\"quoted\\\" \\\\ value\"; x-flag; x-extra=token; hreflang=en; hreflang=tr, </prev>; rel=prev";
        Assert.Equal(HttpValueParseStatus.Success, LinkHeaderReader.TryParse(input, out var result));
        Assert.Equal(2, result.Count); Assert.Equal("/items?q=a,b", result[0].Target);
        Assert.True(result[0].ContainsRelation("NEXT")); Assert.True(result[0].ContainsRelation("alternate")); Assert.False(result[0].ContainsRelation(""));
        Assert.Equal("a,b; \"quoted\" \\ value", result[0].Title);
        Assert.Equal(2, result[0].Count(p => p.Name == "hreflang"));
        Assert.Contains(result[0], p => p.Name == "x-flag" && p.Value is null);
        Assert.Equal(HttpValueParseStatus.Success, LinkHeaderReader.TryParse(string.Join(", ", result.Select(l => l.ToString())), out var again));
        Assert.Equal(result.Select(l => l.ToString()), again.Select(l => l.ToString()));
        Assert.Equal(2, ((System.Collections.IEnumerable)result).Cast<object>().Count());
    }
    [Fact]
    public void Typed_attributes_are_copied_formatted_and_resolved_with_explicit_anchor() {
        LinkParameter[] parameters = [LinkParameter.Relation("next alternate"), LinkParameter.Anchor("#part"), LinkParameter.Title("a \"quoted\" title"), LinkParameter.MediaType("application/json"), LinkParameter.HrefLanguage(LanguageTag.Parse("tr-TR"))];
        var link = HttpLink.Create("../items", parameters); parameters[0] = default;
        Assert.Equal("<../items>; rel=\"next alternate\"; anchor=\"#part\"; title=\"a \\\"quoted\\\" title\"; type=\"application/json\"; hreflang=\"tr-TR\"", link.ToString());
        Assert.Equal("application/json", link.MediaType);
        var resolved = link.Resolve(new Uri("https://example.com/a/current"));
        Assert.Equal("https://example.com/items", resolved.Target.AbsoluteUri);
        Assert.Equal("https://example.com/a/current#part", resolved.Context.AbsoluteUri);
        Assert.Throws<ArgumentException>(() => link.Resolve(new Uri("relative", UriKind.Relative)));
        for(int size = 0; size <= link.GetFormattedLength() + 1; size++) {
            char[] output = Enumerable.Repeat('!', size).ToArray();
            bool success = link.TryFormat(output, out int written);
            Assert.Equal(size >= link.GetFormattedLength(), success); Assert.Equal(success ? link.GetFormattedLength() : 0, written);
            Assert.Equal(success ? link.ToString() + new string('!', size - written) : new string('!', size), new(output));
        }
    }
    [Fact]
    public void Duplicate_singletons_use_first_value_per_rfc_and_report_ignored_parameters() {
        Assert.Equal(HttpValueParseStatus.Success, LinkHeaderReader.TryParse("</>; rel=next; REL=prev; title=one; title=two", out var result));
        Assert.Equal("next", result[0].Relation); Assert.Equal("one", result[0].Title); Assert.Equal(2, result.IgnoredParameters);
        Assert.Throws<ArgumentException>(() => HttpLink.Create("/", LinkParameter.Relation("next"), LinkParameter.Relation("prev")));
    }
    [Theory]
    [InlineData("/missing-brackets; rel=next")]
    [InlineData("</missing-close; rel=next")]
    [InlineData("</>; title=missing-rel")]
    [InlineData("</>; rel=\"\"")]
    [InlineData("</>; rel=\"bad_relation\"")]
    [InlineData("</>; rel=next; title=\"unclosed")]
    [InlineData("</>; rel=next; title=\"a\"junk")]
    [InlineData("</>; rel=next; title=\"a\r\nb\"")]
    [InlineData("</bad uri>; rel=next")]
    public void Invalid_input_does_not_return_partial_links(string value) {
        Assert.Equal(HttpValueParseStatus.Invalid, LinkHeaderReader.TryParse("</ok>; rel=next," + value, out var result)); Assert.Empty(result);
    }
    [Fact]
    public void Unsupported_attributes_are_observable_and_tolerance_skips_whole_links() {
        const string input = "</a>; rel=next, </b>; rel=next; title*=UTF-8'en'title, invalid, </c>; rel=prev";
        Assert.Equal(HttpValueParseStatus.Unsupported, LinkHeaderReader.TryParse(input, out var strict)); Assert.Empty(strict);
        Assert.Equal(HttpValueParseStatus.Success, LinkHeaderReader.TryParse(input, out var tolerant, new(1000, 10), HttpParseMode.Tolerant));
        Assert.Equal(new[] { "/a", "/c" }, tolerant.Select(l => l.Target)); Assert.Equal(1, tolerant.UnsupportedItems); Assert.Equal(1, tolerant.InvalidItems);
        Assert.Throws<NotSupportedException>(() => new LinkParameter("title*", "UTF-8'en'value"));
    }
    [Fact]
    public void Aggregate_limits_include_empty_elements_all_lines_and_later_invalid_input() {
        Assert.Equal(HttpValueParseStatus.LimitExceeded, LinkHeaderReader.TryParseLines(Lines(), out var result, new(100, 2), HttpParseMode.Tolerant)); Assert.Empty(result);
        Assert.Equal(HttpValueParseStatus.LimitExceeded, LinkHeaderReader.TryParse(",,", out _, new(100, 2), HttpParseMode.Strict));
        Assert.Equal(HttpValueParseStatus.LimitExceeded, LinkHeaderReader.TryParse("</>; rel=next", out _, new(5, 100), HttpParseMode.Strict));
        Assert.Equal(HttpValueParseStatus.Success, LinkHeaderReader.TryParseLines(["</>; rel=next", "</p>; rel=prev"], out var two, new(100, 2), HttpParseMode.Strict)); Assert.Equal(2, two.Count);
        static IEnumerable<string> Lines() { yield return "</>; rel=next"; yield return ","; throw new InvalidOperationException("Stop at limit."); }
    }
    [Fact]
    public void Default_empty_boundary_attributes_and_extended_relations_are_explicit() {
        Assert.Equal(HttpValueParseStatus.Invalid, LinkHeaderReader.TryParse("< >; rel=next", out _));
        Assert.Equal("<>; rel=\"next\"", HttpLink.Create("", LinkParameter.Relation("next")).ToString());
        var link = HttpLink.Create("/", LinkParameter.Relation("https://example.com/Relation"));
        Assert.True(link.ContainsRelation("https://example.com/Relation")); Assert.False(link.ContainsRelation("https://example.com/relation"));
        Assert.Throws<ArgumentException>(() => HttpLink.Create("/", default(LinkParameter)));
        Assert.Throws<ArgumentException>(() => HttpLink.Create("/", LinkParameter.Title("only")));
        Assert.Throws<ArgumentException>(() => LinkParameter.MediaType("not-a-media-type"));
        Assert.Throws<ArgumentException>(() => LinkParameter.HrefLanguage(default));
        Assert.Throws<ArgumentException>(() => new LinkParameter("bad name", "x"));
        Assert.Throws<ArgumentException>(() => LinkParameter.Title("x\nInjected"));
    }
    [Fact]
    public void Prepared_link_buffer_formatting_does_not_allocate() {
        var link = HttpLink.Create("/", LinkParameter.Relation("next"), LinkParameter.Title("a,b")); Span<char> output = stackalloc char[128];
        for(int i = 0; i < 1000; i++) link.TryFormat(output, out _);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i = 0; i < 1000; i++) link.TryFormat(output, out _);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
