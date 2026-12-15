using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class RequestSecurityHeaderExtensionsTests {
    [Fact]
    public void Origin_reads_raw_values_without_combining_them() {
        IHeaderDictionary headers = new HeaderDictionary();
        Assert.True(headers.ReadOrigin() is HttpAbsent);
        headers["oRiGiN"] = "https://example.com";
        Assert.Equal("example.com", headers.ReadOrigin().Value.Host);
        headers["Origin"] = new StringValues(["https://example.com", "https://other.example"]);
        Assert.True(headers.ReadOrigin() is HttpInvalid);
    }

    [Fact]
    public void Header_guards_preserve_the_parameter_name() {
        Assert.Equal("headers", Assert.ThrowsAny<ArgumentNullException>(() => RequestSecurityHeaderExtensions.ReadOrigin(null!)).ParamName);
        Assert.Equal("headers", Assert.ThrowsAny<ArgumentNullException>(() => RequestSecurityHeaderExtensions.HasForwardingHeaders(null!)).ParamName);
    }

    [Theory]
    [InlineData("fOrWaRdEd", true)]
    [InlineData("x-forwarded-for", true)]
    [InlineData("X-Forwarded-Proto", false)]
    public void Checks_presence_not_content(string field, bool expected) {
        IHeaderDictionary headers = new HeaderDictionary { [field] = "" };
        Assert.Equal(expected, headers.HasForwardingHeaders());
        Assert.Single(headers);
    }
}
