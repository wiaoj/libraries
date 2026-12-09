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
        Assert.Equal("tag=a&tag=b&q=a%20b%2B&flag", query.ReadDecodedQuery().Value.ToString());
        Assert.Equal("TAG=c&q=a%20b%2B&flag", query.ToHttpQuery().Set("TAG", "c").ToString());
        Assert.Equal(HttpReadStatus.LimitExceeded, query.ReadDecodedQuery(new(100, 1)).Status);
        Assert.Throws<ArgumentException>(() => query.ToHttpQuery(new(100, 1)));
        Assert.Throws<ArgumentNullException>(() => HttpRequestUriExtensions.ReadDecodedQuery((IQueryCollection)null!));
        Assert.Throws<ArgumentNullException>(() => HttpRequestUriExtensions.GetRelativeUriReference(null!));
    }
    [Fact]
    public void Raw_and_form_decoded_request_queries_are_explicitly_different() {
        var request = new DefaultHttpContext().Request;
        request.QueryString = new("?tag=a&tag=b&q=a+b&flag&empty=");
        var limits = new HttpInputLimits(128, 10);
        var raw = request.ReadRawQuery(limits);
        Assert.Equal("tag=a&tag=b&q=a%2Bb&flag&empty=", raw.Value.ToString());
        Assert.Equal("tag=a&tag=b&q=a%20b&flag=&empty=", request.ReadDecodedQuery(limits).Value.ToString());
        Assert.True(request.ReadRawQuery(new(8, 10)).Status == HttpReadStatus.LimitExceeded);
        Assert.Equal(HttpReadStatus.LimitExceeded, request.ReadDecodedQuery(new(8, 10)).Status);
        Assert.Throws<ArgumentException>(() => request.ToHttpQuery(new(8, 10)));
    }

    [Fact]
    public void Decoded_reads_preserve_limits_null_empty_and_literal_percent_and_plus_data() {
        var query = new QueryCollection(new Dictionary<string, StringValues> {
            ["TAG"] = new(["a", "b"]), ["flag"] = StringValues.Empty,
            ["empty"] = "", ["q"] = "%2B+"
        });
        var read = query.ReadDecodedQuery(new(64, 5));
        Assert.True(read.TryGetValue(out var value));
        Assert.Equal("TAG=a&TAG=b&flag&empty=&q=%252B%2B", value.ToString());
        Assert.Equal(QueryKeyComparison.OrdinalIgnoreCase, value.Comparison);
        Assert.Null(value[2].Value);
        Assert.Equal("", value[3].Value);
        Assert.Equal("tag=c&flag&empty=&q=%252B%2B", value.Set("tag", "c").ToString());
        Assert.Throws<ArgumentException>(() => value.Append("sixth", "x"));
        Assert.Throws<ArgumentException>(() => value.Set("q", new string('x', 65)));
        Assert.Equal("", new QueryCollection().ReadDecodedQuery(new(0, 0)).Value.ToString());
    }

    [Fact]
    public void Malformed_decoded_utf16_is_invalid_and_never_a_limit_failure() {
        var query = new QueryCollection(new Dictionary<string, StringValues> { ["ok"] = "one", ["bad"] = "\ud800" });
        var read = query.ReadDecodedQuery();
        Assert.Equal(HttpReadStatus.Invalid, read.Status);
        Assert.False(read.TryGetValue(out var partial));
        Assert.Null(partial);
        Assert.Throws<FormatException>(() => query.ToHttpQuery());
        var request = new DefaultHttpContext().Request;
        request.Query = query;
        Assert.Equal(HttpReadStatus.Invalid, request.ReadDecodedQuery().Status);
    }

    [Fact]
    public void Request_limits_check_raw_length_before_accessing_decoded_pairs() {
        var request = new DefaultHttpContext().Request;
        // Raw percent spelling is longer than its decoded/re-encoded value.
        request.QueryString = new("?q=%61%61%61");
        Assert.Equal("q=aaa", request.ToHttpQuery().ToString());
        Assert.Equal(HttpReadStatus.LimitExceeded, request.ReadDecodedQuery(new(5, 1)).Status);
        Assert.Equal(HttpReadStatus.Success, request.Query.ReadDecodedQuery(new(5, 1)).Status);
    }
}
