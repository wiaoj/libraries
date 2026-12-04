namespace Wiaoj.Http.Tests.Unit;

public sealed class ResponseHeaderReaderTests {
    [Fact]
    public void Missing_empty_invalid_unsupported_and_limit_exceeded_are_distinct() {
        using var response = new HttpResponseMessage();
        var absent = response.Headers.ReadEntityTag(); Assert.False(absent.IsPresent); Assert.False(absent.HasValue);
        Assert.Equal(HttpValueParseStatus.Absent, absent.Status);
        Assert.Throws<InvalidOperationException>(() => absent.Value); Assert.False(absent.TryGetValue(out _));
        response.Headers.TryAddWithoutValidation("ETag", "");
        var empty = response.Headers.ReadEntityTag(); Assert.True(empty.IsPresent); Assert.Equal(HttpValueParseStatus.Invalid, empty.Status);
        response.Headers.Remove("ETag"); response.Headers.TryAddWithoutValidation("ETag", "\"" + new string('x', 129) + "\"");
        Assert.Equal(HttpValueParseStatus.Unsupported, response.Headers.ReadEntityTag().Status);
        Assert.Equal(HttpValueParseStatus.LimitExceeded, response.Headers.ReadEntityTag(new(5, 1), HttpParseMode.Strict).Status);
        response.Headers.Remove("ETag"); response.Headers.TryAddWithoutValidation("ETag", "w/\"v1\"");
        Assert.Equal(HttpValueParseStatus.Invalid, response.Headers.ReadEntityTag().Status);
        Assert.Equal(EntityTag.Weak("v1"), response.Headers.ReadEntityTag(HttpInputLimits.Unlimited, HttpParseMode.Tolerant).Value);
    }
    [Fact]
    public void Known_cache_output_round_trips_and_full_result_retains_unknown_and_field_qualified_values() {
        var policy = CacheControl.Public(60, 30, 10) with { SharedMaxAge = 20, NoCache = true, MustRevalidate = true, Immutable = true };
        Assert.Equal(HttpValueParseStatus.Success, CacheControlHeaderReader.TryParse(policy.ToString(), out var result));
        Assert.Equal(HttpValueParseStatus.Success, result.TryGetPolicy(out var roundTrip)); Assert.Equal(policy, roundTrip);
        Assert.Equal(HttpValueParseStatus.Success, CacheControlHeaderReader.TryParse("private=\"Set-Cookie, Authorization\", x-test=\"a,b; \\\"quoted\\\"\", must-understand, custom*=yes", out var full));
        Assert.Equal(4, full.Count); Assert.Equal("Set-Cookie, Authorization", full[0].Value);
        Assert.Equal(HttpValueParseStatus.Unsupported, full.TryGetPolicy(out var unsupported)); Assert.Equal(default, unsupported);
        Assert.Contains("must-understand", full.ToString()); Assert.Contains("custom*=\"yes\"", full.ToString());
        Assert.Equal(HttpValueParseStatus.Success, CacheControlHeaderReader.TryParse(full.ToString(), out var again)); Assert.Equal(full.ToString(), again.ToString());
        Assert.Equal(HttpValueParseStatus.Success, CacheControlHeaderReader.TryParse("max-age=999999999999999999999", out var large));
        Assert.Equal(HttpValueParseStatus.Unsupported, large.TryGetPolicy(out _));
        Assert.Equal(HttpValueParseStatus.Success, CacheControlHeaderReader.TryParse("max-age=\"00060\"", out var quoted));
        Assert.Equal(HttpValueParseStatus.Success, quoted.TryGetPolicy(out var seconds)); Assert.Equal(60, seconds.MaxAge);
        Assert.Equal("max-age=00060", quoted.ToString());
        Assert.Equal("max-age=999999999999999999999", large.ToString());
        var constructed = new CacheDirective("S-MAXAGE", "00060");
        Assert.Equal("s-maxage", constructed.Name);
        Assert.Equal("00060", constructed.Value);
    }
    [Theory]
    [InlineData("max-age", null)]
    [InlineData("MAX-AGE", "")]
    [InlineData("max-age", " 60")]
    [InlineData("s-maxage", "-1")]
    [InlineData("s-maxage", "one")]
    [InlineData("S-MAXAGE", "1.5")]
    public void Delta_seconds_directive_construction_requires_ascii_digits(string name, string? value) {
        Assert.Throws<ArgumentException>(() => new CacheDirective(name, value));
    }
    [Theory]
    [InlineData("max-age=-1")]
    [InlineData("max-age=+1")]
    [InlineData("max-age=1.5")]
    [InlineData("max-age")]
    [InlineData("max-age=1, MAX-AGE=2")]
    [InlineData("public, private")]
    [InlineData("no-store=x")]
    [InlineData("private=\",,\"")]
    [InlineData("x=\"unterminated")]
    [InlineData("x=\"closed\"trailing")]
    [InlineData("x=\"a\r\nHeader:bad\"")]
    public void Invalid_cache_fields_do_not_become_a_partial_policy(string text) {
        Assert.Equal(HttpValueParseStatus.Invalid, CacheControlHeaderReader.TryParse("no-store," + text, out var result)); Assert.Empty(result);
    }
    [Fact]
    public void Multiline_headers_cardinality_wildcard_validation_and_aggregate_limits_are_enforced() {
        using var response = new HttpResponseMessage();
        response.Headers.TryAddWithoutValidation("ETag", new[] { "\"v1\"", "\"v2\"" });
        Assert.Equal(HttpValueParseStatus.Invalid, response.Headers.ReadEntityTag().Status);
        response.Headers.TryAddWithoutValidation("Cache-Control", new[] { "public", "max-age=60" });
        Assert.Equal(HttpValueParseStatus.Success, response.Headers.ReadCacheControl().Value.TryGetPolicy(out var policy)); Assert.Equal(60, policy.MaxAge);
        response.Headers.TryAddWithoutValidation("Vary", new[] { "Accept-Language, accept-language", "Accept-Encoding" });
        Assert.Equal("Accept-Language, Accept-Encoding", response.Headers.ReadVary().Value.ToString());
        response.Headers.Remove("Vary"); response.Headers.TryAddWithoutValidation("Vary", "*, X Bad");
        Assert.Equal(HttpValueParseStatus.Invalid, response.Headers.ReadVary().Status);
        response.Headers.TryAddWithoutValidation("Link", new[] { "</n>; rel=next", "</p>; rel=prev" });
        Assert.Equal(2, response.Headers.ReadLinks().Value.Count);
        Assert.Equal(HttpValueParseStatus.LimitExceeded, response.Headers.ReadLinks(new(100, 1), HttpParseMode.Strict).Status);
        Assert.Equal(HttpValueParseStatus.LimitExceeded, response.Headers.ReadCacheControl(new(100, 1)).Status);
        Assert.Equal(HttpValueParseStatus.LimitExceeded, ResponseHeaderReader.ReadEntityTag(Lines(), new(3, 1), HttpParseMode.Strict).Status);
        static IEnumerable<string> Lines() { yield return "\"a\""; yield return "\"b\""; throw new InvalidOperationException("Enumeration must stop."); }
    }
    [Theory]
    [InlineData("max-age=60, s-maxage=120, stale-while-revalidate=30, stale-if-error=300")]
    [InlineData("MAX-AGE=\"60\", S-MAXAGE=\"120\", STALE-WHILE-REVALIDATE=\"30\", STALE-IF-ERROR=\"300\"")]
    public void Cache_durations_round_trip_as_delta_seconds_tokens(string header) {
        const string expected = "max-age=60, s-maxage=120, stale-while-revalidate=30, stale-if-error=300";
        Assert.Equal(HttpValueParseStatus.Success, CacheControlHeaderReader.TryParse(header, out var result));
        Assert.Equal(expected, result.ToString());
        Assert.Equal(HttpValueParseStatus.Success, CacheControlHeaderReader.TryParse(result.ToString(), out var reparsed));
        Assert.Equal(result.Select(d => (d.Name, d.Value)), reparsed.Select(d => (d.Name, d.Value)));
        Assert.Equal(HttpValueParseStatus.Success, reparsed.TryGetPolicy(out var policy));
        Assert.Equal(new CacheControl { MaxAge = 60, SharedMaxAge = 120, StaleWhileRevalidate = 30, StaleIfError = 300 }, policy);
        Assert.Equal(expected, policy.ToString());
    }

    [Fact]
    public void Cache_result_formats_atomically_and_prepared_formatting_does_not_allocate() {
        Assert.Equal(HttpValueParseStatus.Success, CacheControlHeaderReader.TryParse("public, max-age=60, s-maxage=\"120\", stale-while-revalidate=\"00030\", stale-if-error=0, custom=\"a,b\", x-duration=60", out var value));
        string expected = "public, max-age=60, s-maxage=120, stale-while-revalidate=00030, stale-if-error=0, custom=\"a,b\", x-duration=\"60\"";
        Assert.Equal(expected.Length, value.GetFormattedLength());
        Assert.Equal(HttpValueParseStatus.Success, CacheControlHeaderReader.TryParse(expected, out var reparsed));
        Assert.Equal(expected, reparsed.ToString());
        Assert.Equal(expected, value.ToString());
        for(int size = 0; size <= expected.Length + 1; size++) {
            char[] buffer = Enumerable.Repeat('!', size).ToArray(); bool success = value.TryFormat(buffer, out int written);
            Assert.Equal(size >= expected.Length, success); Assert.Equal(success ? expected.Length : 0, written);
            Assert.Equal(success ? expected + new string('!', size - written) : new string('!', size), new(buffer));
        }
        Span<char> output = stackalloc char[128]; for(int i = 0; i < 1000; i++) value.TryFormat(output, out _);
        long before = GC.GetAllocatedBytesForCurrentThread(); for(int i = 0; i < 1000; i++) value.TryFormat(output, out _);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
