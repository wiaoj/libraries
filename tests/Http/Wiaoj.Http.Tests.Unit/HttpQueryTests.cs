namespace Wiaoj.Http.Tests.Unit;

public sealed class HttpQueryTests {
    [Fact]
    public void Result_does_not_allocate_for_empty_query_or_immediate_failures() {
        static int Observe(HttpQueryReadResult result) => result switch {
            HttpQuery query => query.Count,
            InvalidQueryEncoding => 1,
            QueryLimitExceeded => 2,
            _ => -1
        };
        var limits = new HttpInputLimits(0, 0);
        static int Exercise(HttpInputLimits limits) => Observe(HttpQuery.ReadEncoded(""))
            + Observe(HttpQuery.ReadEncoded("%x"))
            + Observe(HttpQuery.ReadEncoded("a", limits));
        for(int i = 0; i < 512; i++) Exercise(limits);
        long before = GC.GetAllocatedBytesForCurrentThread();
        int sum = 0;
        for(int i = 0; i < 512; i++) sum += Exercise(limits);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(1536, sum);
        Assert.Equal(0, allocated);
    }
    [Fact]
    public void Ordered_editing_preserves_duplicates_values_case_and_first_replacement_position() {
        QueryParameter[] input = [new("z", "1"), new("tag", "a"), new("Z", "2"), new("tag", "b"), new("flag"), new("empty", "")];
        var query = HttpQuery.Create(input); input[0] = default;
        Assert.Equal("z=1&tag=a&Z=2&tag=b&flag&empty=", query.ToString());
        Assert.Equal("z=1&tag=x&tag=y&Z=2&flag&empty=", query.SetValues("tag", "x", "y").ToString());
        Assert.Equal("z=3&tag=a&Z=2&tag=b&flag&empty=", query.Set("z", "3").ToString());
        Assert.Equal("z=3&tag=a&tag=b&flag&empty=", query.WithComparison(QueryKeyComparison.OrdinalIgnoreCase).Set("z", "3").ToString());
        Assert.Equal("z=1&Z=2&flag&empty=", query.Remove("tag").ToString());
        Assert.Equal("z=1&tag=a&Z=2&tag=b&flag&empty=&tag=c", query.Append("tag", "c").ToString());
        Assert.Equal("z=1&tag=a&Z=2&tag=b&flag&empty=&other", query.Set("other", null).ToString());
        Assert.Equal(query.ToString(), query.SetValues("absent").ToString());
        Assert.Same(query, query.WithComparison(QueryKeyComparison.Ordinal));
        Assert.Equal(6, ((System.Collections.IEnumerable)query).Cast<object>().Count());
        Assert.Equal("z", query.AsSpan()[0].Name);
    }
    [Theory]
    [InlineData("a b", "+&=?#%/", "a%20b=%2B%26%3D%3F%23%25%2F")]
    [InlineData("ü", "😀", "%C3%BC=%F0%9F%98%80")]
    [InlineData("", "", "=")]
    [InlineData("", null, "")]
    [InlineData("a", null, "a")]
    [InlineData("a", "%20", "a=%2520")]
    public void Raw_components_encode_exactly_once(string name, string? value, string expected) {
        var query = HttpQuery.Create(new QueryParameter(name, value));
        Assert.Equal(expected, query.ToString());
        var parsed = HttpQuery.ParseEncoded(expected);
        Assert.Equal(expected, parsed.ToString());
        if(expected.Length > 0) { Assert.Equal(name, parsed[0].Name); Assert.Equal(value, parsed[0].Value); }
        foreach(int size in Enumerable.Range(0, expected.Length + 2)) {
            char[] output = Enumerable.Repeat('!', size).ToArray();
            bool success = query.TryFormat(output, out int written);
            Assert.Equal(size >= expected.Length, success); Assert.Equal(success ? expected.Length : 0, written);
            Assert.Equal(success ? expected + new string('!', size - written) : new string('!', size), new(output));
        }
    }
    [Theory]
    [InlineData("a=+", "a=%2B")]
    [InlineData("a=%2b", "a=%2B")]
    [InlineData("a=%7e", "a=~")]
    [InlineData("a=x=y&flag&empty=&a=2", "a=x%3Dy&flag&empty=&a=2")]
    [InlineData("&&", "&&")]
    [InlineData("&x&", "&x&")]
    [InlineData("%C3%BC=%F0%9F%98%80", "%C3%BC=%F0%9F%98%80")]
    public void Encoded_input_decodes_utf8_but_does_not_use_form_plus_rules(string raw, string expected) => Assert.Equal(expected, HttpQuery.ParseEncoded(raw).ToString());
    [Theory]
    [InlineData("a=%")]
    [InlineData("a=%0")]
    [InlineData("a=%xz")]
    [InlineData("a=%FF")]
    [InlineData("a=%C0%AF")]
    [InlineData("a=%ED%A0%80")]
    [InlineData("a=%F4%90%80%80")]
    public void Malformed_escapes_or_utf8_are_reported_without_partial_results(string raw) {
        Assert.True(HttpQuery.ReadEncoded(raw) is InvalidQueryEncoding);
        Assert.Throws<FormatException>(() => HttpQuery.ParseEncoded(raw));
    }
    [Fact]
    public void Malformed_utf16_defaults_nulls_and_invalid_comparison_are_rejected() {
        Assert.Throws<ArgumentException>(() => new QueryParameter("\ud800"));
        Assert.Throws<ArgumentException>(() => new QueryParameter("a", "\udc00"));
        Assert.True(HttpQuery.ReadEncoded("a=\ud800") is InvalidQueryEncoding);
        Assert.Throws<ArgumentException>(() => HttpQuery.Create(default(QueryParameter)));
        Assert.Throws<ArgumentNullException>(() => new QueryParameter(null!));
        Assert.Throws<ArgumentNullException>(() => HttpQuery.Create((HttpInputLimits)null!));
        Assert.Throws<ArgumentNullException>(() => HttpQuery.FromPairs(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => HttpQuery.Empty.WithComparison((QueryKeyComparison)42));
    }
    [Fact]
    public void Limits_count_raw_items_and_encoded_output_and_survive_edits() {
        var query = HttpQuery.Create(new HttpInputLimits(7, 2), new QueryParameter("a", "1"));
        Assert.Equal("a=1&b=2", query.Append("b", "2").ToString());
        Assert.Throws<ArgumentException>(() => query.Append("b", "long"));
        Assert.Throws<ArgumentException>(() => query.SetValues("a", "1", "2", "3"));
        Assert.Throws<ArgumentException>(() => HttpQuery.Create(new HttpInputLimits(2, 1), new QueryParameter("ü")));
        Assert.True(HttpQuery.ReadEncoded("&&", new(3, 2)) is QueryLimitExceeded);
        Assert.True(HttpQuery.ReadEncoded("x=+", new(3, 1)) is QueryLimitExceeded);
        var empty = Assert.IsType<HttpQuery>(HttpQuery.ReadEncoded("", new(0, 0)).Value); Assert.Empty(empty);
        Assert.Throws<ArgumentException>(() => empty.Append("a"));
        Assert.Throws<ArgumentException>(() => HttpQuery.FromPairs(Pairs(), new(3, 1), QueryKeyComparison.Ordinal));
        static IEnumerable<KeyValuePair<string, string?>> Pairs() { yield return new("a", "1"); yield return new("b", "2"); throw new InvalidOperationException("Must stop at limit."); }
    }
    [Fact]
    public void Seeded_round_trips_and_edits_match_an_independent_pair_model() {
        var random = new Random(30031);
        string[] keys = ["a", "A", "tag", "ü", "?&", ""];
        string?[] values = [null, "", "1", "+", "😀", "a&b=c#d", "%20"];
        for(int sample = 0; sample < 200; sample++) {
            var model = Enumerable.Range(0, random.Next(1, 60)).Select(_ => new QueryParameter(keys[random.Next(keys.Length)], values[random.Next(values.Length)])).ToList();
            var query = HttpQuery.Create(model.ToArray());
            Assert.Equal(string.Join('&', model.Select(p => Uri.EscapeDataString(p.Name) + (p.Value is null ? "" : "=" + Uri.EscapeDataString(p.Value)))), query.ToString());
            var parsed = HttpQuery.ParseEncoded(query.ToString()); Assert.Equal(query.ToString(), parsed.ToString());
            string key = keys[random.Next(keys.Length)]; string? value = values[random.Next(values.Length)];
            int first = model.FindIndex(p => p.Name == key); model.RemoveAll(p => p.Name == key); model.Insert(first < 0 ? model.Count : first, new(key, value));
            Assert.Equal(HttpQuery.Create(model.ToArray()).ToString(), query.Set(key, value).ToString());
        }
    }
    [Fact]
    public void Prepared_formatting_allocates_no_memory() {
        var query = HttpQuery.Empty.Append("z", "😀").Append("a"); Span<char> output = stackalloc char[64];
        for(int i = 0; i < 1000; i++) query.TryFormat(output, out _);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i = 0; i < 1000; i++) query.TryFormat(output, out _);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
