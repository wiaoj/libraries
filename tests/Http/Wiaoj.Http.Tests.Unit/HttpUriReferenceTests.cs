namespace Wiaoj.Http.Tests.Unit;

public sealed class HttpUriReferenceTests {
    [Theory]
    [InlineData("")]
    [InlineData("?")]
    [InlineData("#")]
    [InlineData("/items?a=%7e&tag=a&tag=b#section")]
    [InlineData("https://example.com/a%2fb?x=%2b#part")]
    [InlineData("//example.com/items?x=1")]
    [InlineData("../items?q=a/b?c")]
    [InlineData("mailto:user@example.com")]
    public void Parsing_preserves_wire_spelling_until_explicit_edit(string text) {
        var uri = HttpUriReference.ParseEncoded(text);
        Assert.Equal(text, uri.ToString());
        for(int size = 0; size <= text.Length + 1; size++) {
            char[] output = Enumerable.Repeat('!', size).ToArray();
            bool success = uri.TryFormat(output, out int written);
            Assert.Equal(size >= text.Length, success); Assert.Equal(success ? text.Length : 0, written);
            Assert.Equal(success ? text + new string('!', size - written) : new string('!', size), new(output));
        }
    }
    [Fact]
    public void Query_edits_preserve_fragment_order_duplicates_and_explicit_empty_markers() {
        var uri = HttpUriReference.ParseEncoded("https://example.com/items?tag=a&x=%7e&tag=b#old");
        Assert.Equal("https://example.com/items?tag=a&x=~&tag=b&page=2#old", uri.AppendQuery("page", "2").ToString());
        Assert.Equal("https://example.com/items?tag=c&x=~#old", uri.SetQueryParameter("tag", "c").ToString());
        Assert.Equal("https://example.com/items?x=~#old", uri.WithoutQueryParameter("tag").ToString());
        Assert.Equal("https://example.com/items?#old", uri.WithQuery(HttpQuery.Empty).ToString());
        Assert.Equal("https://example.com/items#old", uri.WithoutQuery().ToString());
        Assert.Equal("https://example.com/items?tag=a&x=%7e&tag=b", uri.WithoutFragment().ToString());
        Assert.Equal("/x?", HttpUriReference.ParseEncoded("/x?a=1").WithoutQueryParameter("a").ToString());
        Assert.Equal("/x#", HttpUriReference.ParseEncoded("/x").WithFragment("").ToString());
        Assert.Equal("/x#x%20%23%F0%9F%98%80", HttpUriReference.ParseEncoded("/x").WithFragment("x #😀").ToString());
        Assert.Equal("old", uri.EncodedFragment); Assert.True(uri.HasFragment); Assert.True(uri.HasQuery);
    }
    [Fact]
    public void Complete_paths_and_raw_segments_have_different_slash_contracts() {
        Assert.Equal("/items/T%C3%BCrk%C3%A7e%20%2B%2520/", HttpUriReference.FromPath("/items/Türkçe +%20/").ToString());
        Assert.Equal("/items/a%2Fb/%3F%23", HttpUriReference.FromPathSegments("", "items", "a/b", "?#").ToString());
        Assert.Equal("a%3Ab", HttpUriReference.FromPath("a:b").ToString());
        Assert.Equal("../a/./b", HttpUriReference.FromPath("../a/./b").ToString());
        Assert.Throws<ArgumentException>(() => HttpUriReference.FromPath("//host/path"));
        Assert.Throws<ArgumentException>(() => HttpUriReference.FromPathSegments("", "", "host"));
        Assert.Throws<ArgumentException>(() => HttpUriReference.FromPath("\ud800"));
    }
    [Fact]
    public void Resolution_is_explicit_and_matches_rfc_examples() {
        var baseUri = new Uri("http://a/b/c/d;p?q");
        foreach(var (relative, expected) in new[] { ("g", "http://a/b/c/g"), ("../g", "http://a/b/g"), ("?y", "http://a/b/c/d;p?y"), ("#s", "http://a/b/c/d;p?q#s"), ("//g/x", "http://g/x"), ("/g", "http://a/g") })
            Assert.Equal(expected, HttpUriReference.ParseEncoded(relative).ResolveAgainst(baseUri).ToString());
        Assert.Throws<ArgumentException>(() => HttpUriReference.ParseEncoded("g").ResolveAgainst(new Uri("relative", UriKind.Relative)));
    }
    [Theory]
    [InlineData("/x y")]
    [InlineData("/ü")]
    [InlineData("/x\r\nHeader:bad")]
    [InlineData("/x\\y")]
    [InlineData("/x<y")]
    [InlineData("/x%")]
    [InlineData("/x%GG")]
    [InlineData("/x#one#two")]
    [InlineData("http://[broken/")]
    public void Invalid_encoded_references_fail_before_output(string value) => Assert.Throws<FormatException>(() => HttpUriReference.ParseEncoded(value));
    [Fact]
    public void Limits_cover_complete_output_and_are_retained_by_mutations() {
        var uri = HttpUriReference.ParseEncoded("/x?a=1", new(10, 1));
        Assert.Equal("/x?a=22", uri.SetQueryParameter("a", "22").ToString());
        Assert.Throws<ArgumentException>(() => uri.AppendQuery("b", "2"));
        Assert.Throws<ArgumentException>(() => uri.WithFragment("long"));
        Assert.Throws<ArgumentException>(() => HttpUriReference.FromPath("ü", new(5, 0)));
        Assert.Throws<ArgumentException>(() => HttpUriReference.FromPathSegments(new HttpInputLimits(5, 0), "ü"));
        Assert.Throws<ArgumentNullException>(() => HttpUriReference.ParseEncoded(null!));
        Assert.Throws<ArgumentNullException>(() => uri.WithQuery(null!));
        Assert.Throws<ArgumentNullException>(() => uri.WithFragment(null!));
    }
    [Fact]
    public void Prepared_formatting_is_allocation_free() {
        var uri = HttpUriReference.FromPath("/items").AppendQuery("q", "😀").WithFragment("part");
        Span<char> output = stackalloc char[128];
        for(int i = 0; i < 1000; i++) uri.TryFormat(output, out _);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i = 0; i < 1000; i++) uri.TryFormat(output, out _);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
    [Fact]
    public void Direct_query_replacement_matches_immutable_edits_and_preserves_original() {
        var query = HttpQuery.ParseEncoded("a=1&empty&x=%7E&a=2&z=last").WithComparison(QueryKeyComparison.OrdinalIgnoreCase);
        var uri = HttpUriReference.ParseEncoded("/items#part").WithQuery(query);
        QueryParameter[] replacements = [new("A", "😀"), new("page", "2")];
        const string expected = "/items?A=%F0%9F%98%80&empty&x=~&z=last&page=2#part";
        Assert.Equal(expected, uri.FormatWithQueryParameters(replacements));
        Assert.Equal(expected, uri.WithQuery(query.Set("A", "😀").Set("page", "2")).ToString());
        Assert.Equal("/items?a=1&empty&x=~&a=2&z=last#part", uri.ToString());
        Assert.Equal(uri.ToString(), uri.FormatWithQueryParameters());
        for(int size = 0; size <= expected.Length + 1; size++) {
            char[] buffer = Enumerable.Repeat('!', size).ToArray(); bool success = uri.TryFormatWithQueryParameters(buffer, out int written, replacements);
            Assert.Equal(size >= expected.Length, success); Assert.Equal(success ? expected.Length : 0, written);
            Assert.Equal(success ? expected + new string('!', size - written) : new string('!', size), new(buffer));
        }
        Assert.Throws<ArgumentException>(() => uri.FormatWithQueryParameters(new QueryParameter("a"), new QueryParameter("A")));
        Assert.Throws<ArgumentException>(() => uri.FormatWithQueryParameters(default(QueryParameter)));
        Assert.Throws<ArgumentException>(() => HttpUriReference.ParseEncoded("/x", new(5, 1)).FormatWithQueryParameters(new QueryParameter("long", "value")));
    }
    [Fact]
    public void Large_replacement_lookup_matches_seeded_sequential_updates_including_empty_pairs() {
        var random = new Random(3431);
        for(int sample = 0; sample < 100; sample++) {
            var query = HttpQuery.Create(Enumerable.Range(0, 50).Select(i => new QueryParameter("k" + random.Next(20), i.ToString(System.Globalization.CultureInfo.InvariantCulture))).Prepend(new QueryParameter("")).ToArray());
            var uri = HttpUriReference.ParseEncoded("/items#part").WithQuery(query);
            var changes = Enumerable.Range(0, 12).Select(i => new QueryParameter("k" + i, sample % 2 == 0 ? null : "ü+%" + i)).ToArray();
            var model = query; foreach(var change in changes) model = model.Set(change.Name, change.Value);
            Assert.Equal(uri.WithQuery(model).ToString(), uri.FormatWithQueryParameters(changes));
        }
    }
    [Fact]
    public void Small_direct_replacement_buffer_path_allocates_no_managed_memory() {
        var uri = HttpUriReference.ParseEncoded("/items?a=1&a=2#part"); QueryParameter[] changes = [new("a", "3"), new("page", "2")];
        Span<char> output = stackalloc char[128]; for(int i = 0; i < 1000; i++) uri.TryFormatWithQueryParameters(output, out _, changes);
        long before = GC.GetAllocatedBytesForCurrentThread(); for(int i = 0; i < 1000; i++) uri.TryFormatWithQueryParameters(output, out _, changes);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
