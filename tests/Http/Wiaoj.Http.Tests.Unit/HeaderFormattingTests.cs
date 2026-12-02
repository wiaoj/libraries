using System.Globalization;

namespace Wiaoj.Http.Tests.Unit;

public sealed class HeaderFormattingTests {
    private delegate bool Formatter(Span<char> destination, out int written);
    [Theory]
    [InlineData("", false, 2)]
    [InlineData("", true, 4)]
    [InlineData("wire", false, 6)]
    [InlineData("wire", true, 8)]
    public void Raw_entity_tag_length_agrees_with_instance_and_exact_span_formatting(string opaque, bool weak, int length) {
        EntityTag tag = weak ? EntityTag.Weak(opaque) : EntityTag.Strong(opaque);
        Assert.Equal(length, EntityTag.GetFormattedLength(opaque.Length, weak));
        Assert.Equal(length, tag.GetFormattedLength());
        Span<char> output = stackalloc char[length];
        Assert.True(EntityTag.TryFormat(opaque, weak, output, out int written));
        Assert.Equal(length, written);
        Assert.Equal(tag.ToString(), output.ToString());
    }

    [Fact]
    public void Raw_entity_tag_formatting_is_atomic_and_supports_overlapping_spans() {
        Span<char> buffer = stackalloc char[9];
        "opaque!!!".AsSpan().CopyTo(buffer);

        Assert.False(EntityTag.TryFormat("bad value", isWeak: false, buffer, out int invalid));
        Assert.Equal(0, invalid);
        Assert.Equal("opaque!!!", buffer.ToString());

        Assert.False(EntityTag.TryFormat(buffer[..6], isWeak: true, buffer, out int shortBuffer));
        Assert.Equal(0, shortBuffer);
        Assert.Equal("opaque!!!", buffer.ToString());

        Assert.True(EntityTag.TryFormat(buffer[..6], isWeak: false, buffer, out int written));
        Assert.Equal(8, written);
        Assert.Equal("\"opaque\"!", buffer.ToString());
    }

    [Fact]
    public void All_formatters_have_the_same_exact_short_oversized_and_no_partial_write_contract() {
        var old = CultureInfo.CurrentCulture;
        try {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            var language = AcceptLanguageValue.Create(new AcceptLanguagePreference(LanguageTag.Parse("tr"), new(5)), AcceptLanguagePreference.Wildcard(HttpQuality.Zero));
            Verify("tr;q=0.005, *;q=0", language.GetFormattedLength(), language.TryFormat);
            var condition = EntityTagCondition.Of(EntityTag.Strong(""), EntityTag.Weak("a,b"), EntityTag.Strong("*"));
            Verify("\"\", W/\"a,b\", \"*\"", condition.GetFormattedLength(), condition.TryFormat);
            Verify("*", EntityTagCondition.Any.GetFormattedLength(), EntityTagCondition.Any.TryFormat);
            var vary = VaryList.Of("Accept-Encoding", "Accept-Language");
            Verify("Accept-Encoding, Accept-Language", vary.GetFormattedLength(), vary.TryFormat);
            Verify("", VaryList.Empty.GetFormattedLength(), VaryList.Empty.TryFormat);
            Verify("*", VaryList.Any.GetFormattedLength(), VaryList.Any.TryFormat);
            Assert.Equal("Accept-Encoding", vary.AsSpan()[0]);
            var link = new LinkValue("/items?tag=a&tag=b", "next");
            Verify("</items?tag=a&tag=b>; rel=\"next\"", link.GetFormattedLength(), link.TryFormat);
            var links = LinkHeaderValue.Create(link, new LinkValue("/items?page=1", "first"));
            Verify("</items?tag=a&tag=b>; rel=\"next\", </items?page=1>; rel=\"first\"", links.GetFormattedLength(), links.TryFormat);
            Assert.Equal(links.ToString(), string.Join(", ", links.Select(l => l.ToString())));
            Assert.Equal(2, ((System.Collections.IEnumerable)links).Cast<object>().Count());
            var tag = EntityTag.Weak(new string('x', 128));
            Verify("W/\"" + new string('x', 128) + "\"", tag.GetFormattedLength(), tag.TryFormat);
            var cache = new CacheControl { Visibility = CacheVisibility.Public, NoCache = true, MaxAge = int.MaxValue, SharedMaxAge = int.MaxValue, StaleWhileRevalidate = int.MaxValue, StaleIfError = int.MaxValue, MustRevalidate = true, Immutable = true };
            Verify("public, no-cache, max-age=2147483647, s-maxage=2147483647, stale-while-revalidate=2147483647, stale-if-error=2147483647, must-revalidate, immutable", cache.GetFormattedLength(), cache.TryFormat);
            Assert.Equal("no-store", (cache with { NoStore = true }).ToString());
            Verify("no-store", (cache with { NoStore = true }).GetFormattedLength(), (cache with { NoStore = true }).TryFormat);
            Verify("", default(CacheControl).GetFormattedLength(), default(CacheControl).TryFormat);
        } finally { CultureInfo.CurrentCulture = old; }
    }
    [Fact]
    public void Link_construction_is_validated_copied_and_limited() {
        foreach(string uri in new[] { "", "/x y", "/x\r\nY:z", "/x<y", "/x>y", "/x\"y", "/x\\y", "/ü" })
            Assert.Throws<ArgumentException>(() => new LinkValue(uri, "next"));
        foreach(string relation in new[] { "", " ", "next\r\nX:y", "\"next", "next\\", "ü" })
            Assert.Throws<ArgumentException>(() => new LinkValue("/", relation));
        Assert.Throws<ArgumentNullException>(() => new LinkValue(null!, "next"));
        Assert.Throws<ArgumentNullException>(() => new LinkValue("/", null!));
        Assert.Throws<InvalidOperationException>(() => default(LinkValue).ToString());
        Assert.False(default(LinkValue).TryFormat([], out int written)); Assert.Equal(0, written);
        Assert.Throws<ArgumentException>(() => LinkHeaderValue.Create());
        Assert.Throws<ArgumentException>(() => LinkHeaderValue.Create(default(LinkValue)));
        LinkValue[] input = [new("/", "next")];
        var header = LinkHeaderValue.Create(input); input[0] = default;
        Assert.Equal("</>; rel=\"next\"", header.ToString());
        Assert.Equal(header.ToString(), LinkHeaderValue.Create(new HttpInputLimits(header.GetFormattedLength(), 1), header[0]).ToString());
        Assert.Throws<ArgumentException>(() => LinkHeaderValue.Create(new HttpInputLimits(header.GetFormattedLength() - 1, 1), header[0]));
        Assert.Throws<ArgumentException>(() => LinkHeaderValue.Create(new HttpInputLimits(100, 0), header[0]));
        Assert.Throws<ArgumentNullException>(() => LinkHeaderValue.Create(null!, header[0]));
    }
    [Fact]
    public void Link_validation_preserves_every_single_byte_character_boundary() {
        for(int i = 0; i <= 255; i++) {
            char c = (char)i;
            string uri = "/" + c, relation = "next" + c;
            if(c >= '!' && c <= '~' && c is not ('<' or '>' or '"' or '\\'))
                Assert.Equal("<" + uri + ">; rel=\"next\"", LinkHeader.Format(uri, "next"));
            else Assert.Throws<ArgumentException>(() => LinkHeader.Format(uri, "next"));
            if(c >= ' ' && c <= '~' && c is not ('"' or '\\'))
                Assert.Equal("</>; rel=\"" + relation + "\"", LinkHeader.Format("/", relation));
            else Assert.Throws<ArgumentException>(() => LinkHeader.Format("/", relation));
        }
    }
    [Fact]
    public void Paging_writes_all_or_nothing_including_validation_of_later_links() {
        const string expected = "</first>; rel=\"first\", </prev>; rel=\"prev\", </next>; rel=\"next\", </last>; rel=\"last\"";
        Verify(expected, expected.Length, (Span<char> destination, out int written) => LinkHeader.TryFormatPaging("/first", "/prev", "/next", "/last", destination, out written));
        Verify("", 0, (Span<char> destination, out int written) => LinkHeader.TryFormatPaging(null, "", null, "", destination, out written));
        Verify("</>; rel=\"next\"", 15, (Span<char> destination, out int written) => LinkHeader.TryFormat("/", "next", destination, out written));
        char[] output = Enumerable.Repeat('!', 256).ToArray();
        Assert.Throws<ArgumentException>(() => LinkHeader.TryFormatPaging("/valid", null, null, "/bad\r\n", output, out _));
        Assert.All(output, c => Assert.Equal('!', c));
    }
    [Fact]
    public void Caller_buffer_paths_allocate_no_managed_memory_after_warmup() {
        var links = LinkHeaderValue.Create(new LinkValue("/", "next"));
        var cache = CacheControl.Public(60, 30, 10);
        var vary = VaryList.Of("Accept-Encoding");
        var tag = EntityTag.Weak("abc");
        VerifyAllocation("links", links.TryFormat);
        VerifyAllocation("cache", cache.TryFormat);
        VerifyAllocation("vary", vary.TryFormat);
        VerifyAllocation("tag", tag.TryFormat);
        VerifyAllocation("link", (Span<char> output, out int written) => LinkHeader.TryFormat("/", "next", output, out written));
        VerifyAllocation("paging", (Span<char> output, out int written) => LinkHeader.TryFormatPaging("/", null, "/?p=2", null, output, out written));
    }
    private static void VerifyAllocation(string name, Formatter formatter) {
        Span<char> output = stackalloc char[256];
        for(int i = 0; i < 1000; i++) formatter(output, out _);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i = 0; i < 1000; i++) formatter(output, out _);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(bytes == 0, $"{name}: {bytes} bytes");
    }
    private static void Verify(string expected, int length, Formatter formatter) {
        Assert.Equal(expected.Length, length);
        foreach(int size in Enumerable.Range(0, expected.Length + 2)) {
            char[] buffer = Enumerable.Repeat('!', size).ToArray();
            bool success = formatter(buffer, out int written);
            Assert.Equal(size >= expected.Length, success);
            Assert.Equal(success ? expected.Length : 0, written);
            Assert.Equal(success ? expected + new string('!', size - expected.Length) : new string('!', size), new(buffer));
        }
    }
}
