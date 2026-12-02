using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class HttpRequestUriExtensionsTests {
    [Fact]
    public void Relative_reference_includes_pathbase_and_never_infers_an_origin() {
        var context = new DefaultHttpContext();
        context.Request.Host = new("untrusted.example"); context.Request.PathBase = "/api"; context.Request.Path = "/items/ü";
        context.Request.QueryString = new("?tag=a&tag=b&q=+");
        Assert.Equal("/api/items/%C3%BC?tag=a&tag=b&q=+", context.Request.GetRelativeUriReference().ToString());
        Assert.Throws<ArgumentException>(() => context.Request.GetRelativeUriReference(new(5, 10)));
    }
    [Fact]
    public void Decoded_query_collection_preserves_each_value_and_form_decoding_is_explicit() {
        var query = new QueryCollection(new Dictionary<string, StringValues> { ["tag"] = new(["a", "b"]), ["q"] = "a b+", ["flag"] = StringValues.Empty });
        Assert.Equal("tag=a&tag=b&q=a%20b%2B&flag", query.ToHttpQuery().ToString());
        Assert.Equal("TAG=c&q=a%20b%2B&flag", query.ToHttpQuery().Set("TAG", "c").ToString());
        Assert.Throws<ArgumentException>(() => query.ToHttpQuery(new(100, 1)));
        Assert.Throws<ArgumentNullException>(() => HttpRequestUriExtensions.ToHttpQuery(null!));
        Assert.Throws<ArgumentNullException>(() => HttpRequestUriExtensions.GetRelativeUriReference(null!));
    }
}
