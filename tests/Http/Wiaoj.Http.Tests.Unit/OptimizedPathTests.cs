using System.Collections.Frozen;

namespace Wiaoj.Http.Tests.Unit;

public sealed class OptimizedPathTests {
    private sealed class CustomComparer : IEqualityComparer<string> {
        public bool Equals(string? x, string? y) => StringComparer.OrdinalIgnoreCase.Equals(x,y);
        public int GetHashCode(string value) => StringComparer.OrdinalIgnoreCase.GetHashCode(value);
    }

    [Fact]
    public void Custom_and_sorted_sets_preserve_caller_comparers_without_alternate_lookup() {
        IReadOnlySet<string>[] sets = [new SortedSet<string>(["tr"], StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(["tr"], new CustomComparer()), new[] { "tr" }.ToFrozenSet(new CustomComparer())];
        foreach(var set in sets) {
            Assert.True(LanguageMatcher.TryLookup(LanguageTag.Parse("tr-TR"), set, out var fallback));
            Assert.Equal("tr", fallback);
            Assert.True(LanguageMatcher.TryLookup(LanguageTag.Parse("tr"), set, out var exact));
            Assert.Equal("tr", exact);
            Assert.False(LanguageMatcher.TryLookup(LanguageTag.Parse("xx"), set, out _));
        }
        IReadOnlyCollection<string> queue = new Queue<string>(["tr"]);
        Assert.True(LanguageMatcher.TryLookup(LanguageTag.Parse("tr"), queue, out _));
        Assert.False(LanguageMatcher.TryLookup(LanguageTag.Parse("xx"), queue, out _));
        Assert.False(LanguageMatcher.TryLookup(default, queue, out _));
    }

    [Fact]
    public void Formatting_guards_and_trimmed_fields_remain_explicit() {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CacheControl { Visibility = (CacheVisibility)99 }.ToString());
        Assert.Empty(default(EntityTag).OpaqueTag);
        Assert.False(EntityTag.MatchesAnyCondition("\"tag\"", default));
        Assert.ThrowsAny<ArgumentNullException>(() => EntityTag.Strong(null!));
        Assert.ThrowsAny<ArgumentNullException>(() => EntityTag.Weak(null!));
        Assert.Throws<ArgumentNullException>(() => LinkHeader.Format(null!, "next"));
        Assert.Equal("Accept-Language", VaryList.Of(" Accept-Language ").ToString());
        Assert.Equal("Accept-Language", VaryList.Empty.With(" Accept-Language ").ToString());
    }

    [Theory]
    [InlineData("\"a,b\", W/\"target\"", true)]
    [InlineData("garbage, \"target\"", true)]
    [InlineData("\"TARGET\"", false)]
    [InlineData("*", false)]
    [InlineData("\"unterminated, target", false)]
    [InlineData("", false)]
    public void Direct_condition_scanner_preserves_materialized_comparison(string condition, bool expected) {
        var tag = EntityTag.Strong("target");
        Assert.Equal(expected, EntityTag.MatchesAnyCondition(condition, tag));
        Assert.Equal(EntityTag.AnyWeaklyMatches(EntityTag.ParseList(condition), tag), EntityTag.MatchesAnyCondition(condition, tag));
    }

    [Fact]
    public void Catalog_canonicalizes_deduplicates_and_is_independent_of_input_mutation() {
        string[] values = ["TR", "tr", "EN"];
        var catalog = new LanguageCatalog(values);
        values[0] = "de";
        Assert.Equal(2, catalog.Count);
        Assert.True(catalog.TryLookup(LanguageTag.Parse("tr-TR"), out var match));
        Assert.Equal("tr", match);
        Assert.False(catalog.TryLookup(default, out match));
        Assert.Equal("", match);
        Assert.False(catalog.TryLookup(LanguageTag.Parse("de"), out _));
    }

    [Fact]
    public void All_collection_paths_have_identical_fallback_semantics() {
        var requested = LanguageTag.Parse("zh-Hant-HK");
        string[] values = ["en", "zh-Hant", "zh"];
        IReadOnlyCollection<string>[] collections = [values, values.ToList(), new Queue<string>(values)];
        foreach(var collection in collections) {
            Assert.True(LanguageMatcher.TryLookup(requested, collection, out var match));
            Assert.Equal("zh-Hant", match);
        }
        Assert.True(LanguageMatcher.TryLookup(requested, (IReadOnlySet<string>)values.ToFrozenSet(StringComparer.OrdinalIgnoreCase), out var frozen));
        Assert.Equal("zh-Hant", frozen);
    }

    [Fact]
    public void Large_headers_exercise_pooled_overflow_and_return_independent_results() {
        string header = string.Join(',', Enumerable.Repeat("tr-TR;q=.5", 50));
        var first = AcceptLanguageParser.Parse(header);
        var second = AcceptLanguageParser.Parse("en");
        Assert.Equal(50, first.Count);
        Assert.All(first, x => Assert.Equal(new AcceptLanguageRange("tr-TR", .5), x));
        Assert.Equal("en", Assert.Single(second).Range);
        string[] fields = Enumerable.Range(0, 50).Select(i => $"X-{i}").ToArray();
        Assert.Equal(fields, VaryList.Of(fields));
        Assert.Equal(50, EntityTag.ParseList(string.Join(',', Enumerable.Repeat("\"tag\"", 50))).Count);
    }

    [Fact]
    public void Large_query_and_link_use_pooled_output_without_truncation() {
        string value = new('a', 2048);
        Assert.Equal("q=" + value, QueryCanonicalTests.Build(("q", value)));
        var pairs = Enumerable.Range(0, 50).Select(i => new KeyValuePair<string,string?>($"x{i:D2}", "v")).ToArray();
        Assert.Equal(string.Join('&', pairs.Select(x => $"{x.Key}=v")), QueryCanonical.Build(pairs));
        string uri = "/" + value;
        Assert.Equal($"<{uri}>; rel=\"next\"", LinkHeader.BuildPaging(uri, null));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Entity_tag_formats_into_exact_storage_and_leaves_short_storage_untouched(bool weak) {
        var tag = weak ? EntityTag.Weak("abc") : EntityTag.Strong("abc");
        Span<char> buffer = stackalloc char[tag.ToString().Length];
        Assert.True(tag.TryFormat(buffer, out int written));
        Assert.Equal(tag.ToString(), new string(buffer[..written]));
        buffer.Fill('!');
        Assert.False(tag.TryFormat(buffer[..^1], out written));
        Assert.Equal(0, written);
        Assert.Equal(new string('!', buffer.Length), new string(buffer));
    }

    [Fact]
    public void Scanner_and_prepared_catalog_allocate_no_managed_memory_after_warmup() {
        var tag = EntityTag.Strong("revision");
        var catalog = new LanguageCatalog(["en", "tr"]);
        var requested = LanguageTag.Parse("tr-TR");
        for(int i = 0; i < 100; i++) { EntityTag.MatchesAnyCondition("W/\"revision\"", tag); catalog.TryLookup(requested, out _); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool matched = true;
        for(int i = 0; i < 1000; i++) matched &= EntityTag.MatchesAnyCondition("W/\"revision\"", tag) && catalog.TryLookup(requested, out _);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(matched);
        Assert.Equal(0, allocated);
    }

    [Theory]
    [InlineData("a&b", "a%26b")]
    [InlineData("a=b", "a%3Db")]
    [InlineData("a b", "a%20b")]
    [InlineData("a+b", "a%2Bb")]
    [InlineData("%", "%25")]
    [InlineData("ü", "%C3%BC")]
    public void Query_values_are_unambiguous_uri_components(string value, string expected)
        => Assert.Equal("q=" + expected, QueryCanonicalTests.Build(("q", value)));
}
