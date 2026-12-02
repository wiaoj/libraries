using Microsoft.AspNetCore.Http;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class ConditionalGetTests {
    [Fact]
    public void Nonmatching_condition_defers_headers_and_leaves_success_vary_to_caller() {
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        Assert.False(ConditionalGet.TryHandle(context, EntityTag.Strong("revision"), "public, max-age=60", "Accept-Language"));
        Assert.False(context.Response.HasStarted);
        Assert.Empty(context.Response.Headers);
    }

    [Fact]
    public void Matching_condition_without_vary_fields_does_not_add_vary() {
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Headers.IfNoneMatch = "\"revision\"";
        Assert.True(ConditionalGet.TryHandle(context, EntityTag.Strong("revision"), "public, max-age=60"));
        Assert.Equal(304, context.Response.StatusCode);
        Assert.Equal("\"revision\"", context.Response.Headers.ETag.ToString());
        Assert.Equal("public, max-age=60", context.Response.Headers.CacheControl.ToString());
        Assert.False(context.Response.Headers.ContainsKey("Vary"));
    }
}
