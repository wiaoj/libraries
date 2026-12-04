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
        Assert.Equal("tag=a&tag=b&q=a%20b%2B&flag", query.ReadDecodedQuery().ToString());
        Assert.Equal("TAG=c&q=a%20b%2B&flag", query.ReadDecodedQuery().Set("TAG", "c").ToString());
        Assert.Throws<ArgumentException>(() => query.ReadDecodedQuery(new(100, 1)));
        Assert.Throws<ArgumentNullException>(() => HttpRequestUriExtensions.ReadDecodedQuery((IQueryCollection)null!));
        Assert.Throws<ArgumentNullException>(() => HttpRequestUriExtensions.GetRelativeUriReference(null!));
    }
    [Fact]
    public void Raw_and_form_decoded_request_queries_are_explicitly_different() {
        var request = new DefaultHttpContext().Request;
        request.QueryString = new("?tag=a&tag=b&q=a+b&flag&empty=");
        var limits = new HttpInputLimits(128, 10);
        var raw = request.ReadRawQuery(limits);
        Assert.Equal("tag=a&tag=b&q=a%2Bb&flag&empty=", raw switch { HttpQuery query => query.ToString(), _ => null });
        Assert.Equal("tag=a&tag=b&q=a%20b&flag=&empty=", request.ReadDecodedQuery(limits).ToString());
        Assert.True(request.ReadRawQuery(new(8, 10)) is QueryLimitExceeded);
        Assert.Throws<ArgumentException>(() => request.ReadDecodedQuery(new(8, 10)));
    }
}
