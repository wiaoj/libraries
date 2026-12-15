namespace Wiaoj.Http.Tests.Unit;

public sealed class HttpOriginTests {
    [Theory]
    [InlineData("HTTPS://EXAMPLE.COM", "https://example.com:443", true)]
    [InlineData("http://example.com", "http://example.com:80", true)]
    [InlineData("https://[::1]", "https://[0:0:0:0:0:0:0:1]:443", true)]
    [InlineData("https://example.com", "http://example.com", false)]
    [InlineData("https://example.com", "https://example.com:8443", false)]
    [InlineData("https://example.com", "https://other.example", false)]
    [InlineData(" \thttps://example.com\t ", "https://example.com", true)]
    [InlineData("null", "null", false)]
    public void Compares_only_nonopaque_origin_tuples(string first, string second, bool same) {
        HttpOrigin a = HttpOrigin.Read([first]).Value;
        HttpOrigin b = HttpOrigin.Read([second]).Value;
        Assert.Equal(same, a.IsSameOrigin(b));
        Assert.False(a.IsSameOrigin(default));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\r\nhttps://example.com")]
    [InlineData(" \t\rhttps://example.com")]
    [InlineData("https://example.com/")]
    [InlineData("https://example.com?a=b")]
    [InlineData("https://example.com#fragment")]
    [InlineData("https://name@example.com")]
    [InlineData("https://example.com:")]
    [InlineData("https://example.com:99999")]
    [InlineData("https://example.com, https://other.example")]
    [InlineData("https://example.com https://other.example")]
    public void Rejects_values_that_are_not_a_single_serialized_origin(string input) =>
        Assert.True(HttpOrigin.Read([input]) is HttpInvalid);

    [Fact]
    public void Preserves_absence_opaque_origin_repetition_and_limits() {
        Assert.True(HttpOrigin.Read(null) is HttpAbsent);
        Assert.True(HttpOrigin.Read([" \tnull "]).Value.IsOpaque);
        Assert.True(HttpOrigin.Read(["https://example.com", "https://example.com"]) is HttpInvalid);
        Assert.True(HttpOrigin.Read(["ftp://example.com"]) is HttpUnsupported);
        Assert.True(HttpOrigin.Read(["null"], new HttpInputLimits(3, 1)) is HttpLimitExceeded);
        Assert.True(HttpOrigin.Read(["null", "null"], new HttpInputLimits(10, 1)) is HttpLimitExceeded);
    }
}
