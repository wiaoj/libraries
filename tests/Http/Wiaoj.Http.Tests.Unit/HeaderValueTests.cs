using System.Collections;

namespace Wiaoj.Http.Tests.Unit;

public sealed class HeaderValueTests {
    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData(" , , ", "")]
    [InlineData(" Accept-Language , accept-language, Accept-Encoding ", "Accept-Language, Accept-Encoding")]
    [InlineData("*, Accept-Language", "*")]
    [InlineData("Accept-Encoding, *", "*")]
    public void Vary_parse_merges_case_insensitively_preserving_first_spelling(string? input, string expected) {
        if(input is null) { Assert.Throws<FormatException>(() => VaryList.Parse(input)); return; }
        var vary = VaryList.Parse(input);
        Assert.Equal(expected, vary.ToString());
        Assert.Equal(expected == "*", vary.IsAny);
        Assert.Equal(expected.Length == 0 ? 0 : expected.Split(", ").Length, vary.Count);
        Assert.Equal(vary.ToArray(), ((IEnumerable)vary).Cast<string>());
        Assert.Equal(expected, VaryList.Parse(vary.ToString()).ToString());
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData(" ")]
    [InlineData("a,b")] [InlineData("a;b")] [InlineData("a\"b")]
    public void Vary_rejects_currently_validated_invalid_field_names(string? field) {
        Assert.Throws<ArgumentException>(() => VaryList.Of(field!));
        Assert.Throws<ArgumentException>(() => VaryList.Any.With(field!));
    }

    [Fact]
    public void Vary_extension_is_immutable_and_duplicate_is_same_instance() {
        var original = VaryList.Of("Accept-Encoding");
        var extended = original.With("Accept-Language");
        Assert.Equal("Accept-Encoding", original.ToString());
        Assert.Equal("Accept-Encoding, Accept-Language", extended.ToString());
        Assert.Same(original, original.With("accept-encoding"));
        Assert.Same(VaryList.Any, extended.With("*"));
        Assert.Same(VaryList.Any, VaryList.Any.With("X"));
    }

    [Fact]
    public void Vary_supports_non_generic_enumeration() {
        var enumerator = ((IEnumerable)VaryList.Of("Accept-Encoding", "Accept-Language")).GetEnumerator();
        try {
            Assert.True(enumerator.MoveNext());
            Assert.Equal("Accept-Encoding", enumerator.Current);
            Assert.True(enumerator.MoveNext());
            Assert.Equal("Accept-Language", enumerator.Current);
            Assert.False(enumerator.MoveNext());
        } finally {
            (enumerator as IDisposable)?.Dispose();
        }
    }

    [Theory]
    [InlineData(0, "public, max-age=0")]
    [InlineData(3600, "public, max-age=3600")]
    [InlineData(int.MaxValue, "public, max-age=2147483647")]
    public void Public_cache_formats_boundaries(int seconds, string expected)
        => Assert.Equal(expected, CacheControl.Public(seconds).ToString());

    [Fact]
    public void Cache_directives_have_stable_order_and_no_store_takes_precedence() {
        var cache = new CacheControl(CacheVisibility.Public, 1, 2, 3, 4, true, true, false, true);
        Assert.Equal("public, no-cache, max-age=1, s-maxage=2, stale-while-revalidate=3, stale-if-error=4, must-revalidate, immutable", cache.ToString());
        Assert.Equal("no-store", (cache with { NoStore = true }).ToString());
        Assert.Equal("no-store", CacheControl.NeverStore.ToString());
        Assert.Equal("", default(CacheControl).ToString());
        Assert.Equal("private", CacheControl.Private().ToString());
        Assert.Equal("private, max-age=0", CacheControl.Private(0).ToString());
        Assert.Equal("public, max-age=60, stale-while-revalidate=30, stale-if-error=300", CacheControl.Public(60, 30, 300).ToString());
        Assert.Equal("public, max-age=1, stale-if-error=0", (CacheControl.Public(1) with { StaleIfError=0 }).ToString());
        Assert.Equal(CacheControl.Public(60), CacheControl.Public(60));
    }

    [Theory]
    [InlineData(-1)] [InlineData(int.MinValue)]
    public void Cache_factories_reject_each_negative_duration(int seconds) {
        Assert.Throws<ArgumentOutOfRangeException>(() => CacheControl.Public(seconds));
        Assert.Throws<ArgumentOutOfRangeException>(() => CacheControl.Public(1, seconds));
        Assert.Throws<ArgumentOutOfRangeException>(() => (CacheControl.Public(1) with { StaleIfError=seconds }));
        Assert.Throws<ArgumentOutOfRangeException>(() => CacheControl.Private(seconds));
    }

    [Theory]
    [InlineData(null, null, null, null, null)]
    [InlineData("", "", "", "", null)]
    [InlineData("/1", null, null, null, "</1>; rel=\"first\"")]
    [InlineData(null, "/2", null, null, "</2>; rel=\"prev\"")]
    [InlineData(null, null, "/3", null, "</3>; rel=\"next\"")]
    [InlineData(null, null, null, "/4", "</4>; rel=\"last\"")]
    [InlineData("/1", "/2", "/3", "/4", "</1>; rel=\"first\", </2>; rel=\"prev\", </3>; rel=\"next\", </4>; rel=\"last\"")]
    public void Paging_links_omit_missing_relations_in_fixed_order(string? first, string? prev, string? next, string? last, string? expected)
        => Assert.Equal(expected, LinkHeader.BuildPaging(first, prev, next, last));

    [Fact]
    public void Two_parameter_paging_signature_is_next_then_previous() {
        Assert.Equal("</1>; rel=\"prev\", </3>; rel=\"next\"", LinkHeader.BuildPaging("/3", "/1"));
        Assert.Null(LinkHeader.BuildPaging(null, null));
        Assert.Equal("first", LinkHeader.RelFirst);
        Assert.Equal("prev", LinkHeader.RelPrev);
        Assert.Equal("next", LinkHeader.RelNext);
        Assert.Equal("last", LinkHeader.RelLast);
    }

    [Theory]
    [InlineData("")] [InlineData("/a b")] [InlineData("/a<b")]
    [InlineData("/a>b")] [InlineData("/a\"b")] [InlineData("/a\\b")]
    [InlineData("/a\tb")] [InlineData("/a\r\nb")] [InlineData("/a\0b")]
    [InlineData("/a\u007fb")]
    public void Link_targets_reject_syntax_breaking_characters(string uri) {
        Assert.Throws<ArgumentException>(() => LinkHeader.Format(uri, "next"));
        if(uri.Length > 0) Assert.Throws<ArgumentException>(() => LinkHeader.BuildPaging(uri, null));
    }

    [Theory]
    [InlineData("/items?q=a%20b&size=2")]
    [InlineData("https://example.test/items?page=2#part")]
    [InlineData("?page=2")]
    public void Link_targets_preserve_already_encoded_uri_references(string uri)
        => Assert.Equal($"<{uri}>; rel=\"next\"", LinkHeader.Format(uri, "next"));
}
