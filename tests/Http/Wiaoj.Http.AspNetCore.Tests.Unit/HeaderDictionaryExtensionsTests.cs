using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class HeaderDictionaryExtensionsTests {
    [Fact]
    public void Append_vary_merges_multiple_header_lines_and_is_idempotent() {
        IHeaderDictionary headers = new HeaderDictionary();
        headers.Vary = new StringValues(["Accept-Encoding", "X-Request"]);
        headers.AppendVary("Accept-Language", "accept-encoding");
        headers.AppendVary("Accept-Language");
        Assert.Equal("Accept-Encoding, X-Request, Accept-Language", headers.Vary.ToString());
        headers.AppendVary("*");
        headers.AppendVary("Other");
        Assert.Equal("*", headers.Vary.ToString());
    }

    [Fact]
    public void Append_vary_with_no_fields_does_not_write_or_parse_headers() {
        IHeaderDictionary headers = new HeaderDictionary();
        headers.AppendVary();
        Assert.False(headers.ContainsKey("Vary"));
        headers.Vary = "malformed;value";
        headers.AppendVary();
        Assert.Equal("malformed;value", headers.Vary.ToString());
    }
}
