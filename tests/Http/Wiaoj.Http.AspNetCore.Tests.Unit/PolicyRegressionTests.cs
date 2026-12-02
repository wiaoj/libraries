using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Wiaoj.Http.AspNetCore;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class PolicyRegressionTests {
    [Fact]
    public void Typed_cache_policy_and_record_copy_have_identical_headers() {
        var control = CacheControl.Public(60) with { SharedMaxAge = 120 };
        var policy = new ConditionalGetPolicy(EntityTag.Strong("v1"),control,"Accept-Language");
        Assert.Equal(control.ToString(),policy.CacheControl);
        Assert.Equal("Accept-Language",policy.VaryHeader);
    }
    [Fact]
    public void Adapter_combines_multiline_conditions_and_preserves_existing_vary() {
        var context = new DefaultHttpContext();
        context.Request.Method = "HEAD";
        context.Request.Headers.IfNoneMatch = new StringValues(["\"other\"","W/\"v1\""]);
        context.Response.Headers.Vary = "Origin";
        Assert.True(ConditionalRequest.TryHandle(context, new ConditionalResponse(true) { Policy = new ConditionalGetPolicy(EntityTag.Strong("v1"),CacheControl.Public(1),"Accept-Language") }, PreconditionEvaluationOptions.Default));
        Assert.Equal(304,context.Response.StatusCode);
        Assert.Equal("Origin, Accept-Language",context.Response.Headers.Vary.ToString());
        Assert.Equal(0,context.Response.Body.Length);
    }
    [Fact]
    public void Missing_resource_cannot_generate_304_and_wildcard_match_requires_existence() {
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Headers.IfNoneMatch = "*";
        Assert.False(ConditionalRequest.TryHandle(context, new ConditionalResponse(false), PreconditionEvaluationOptions.Default));
        Assert.Empty(context.Response.Headers);
        context.Request.Headers.IfMatch = "*";
        Assert.True(ConditionalRequest.TryHandle(context, new ConditionalResponse(false), PreconditionEvaluationOptions.Default));
        Assert.Equal(412,context.Response.StatusCode);
        Assert.Equal("no-store",context.Response.Headers.CacheControl.ToString());
        Assert.False(context.Response.Headers.ContainsKey("ETag"));
    }
    [Fact]
    public void Adapter_does_not_overwrite_response_on_continue() {
        var context = new DefaultHttpContext();
        context.Request.Method = "PUT";
        context.Response.StatusCode = 201;
        context.Response.Headers["X-Test"] = "kept";
        Assert.False(ConditionalRequest.TryHandle(context, new ConditionalResponse(true), PreconditionEvaluationOptions.Default));
        Assert.Equal(201,context.Response.StatusCode);
        Assert.Equal("kept",context.Response.Headers["X-Test"].ToString());
        Assert.Throws<ArgumentNullException>(() => ConditionalRequest.TryHandle(null!, new ConditionalResponse(true), PreconditionEvaluationOptions.Default));
    }
    [Fact]
    public void Query_adapter_default_and_application_policy_are_explicit() {
        var query = new QueryCollection(new Dictionary<string,StringValues> { ["Z"] = new(["2","1"]), ["a"] = "ü" });
        Assert.Equal("Z=2&Z=1&a=%C3%BC",query.ToCanonicalQuery());
        Assert.Equal("a=%C3%BC&z=1&z=2",query.ToCanonicalQuery(QueryCanonicalOptions.CaseInsensitiveSorted));
        Assert.Throws<ArgumentException>(() => query.ToCanonicalQuery(limits:new(20,2)));
    }
}
