using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class QuickStartExtensionsTests {
    [Fact]
    public void Conditional_read_requires_get_or_head() {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Put;
        var policy = new ConditionalGetPolicy(EntityTag.Strong("v1"), CacheControl.NeverStore);

        Assert.Throws<InvalidOperationException>(() => context.TryHandleConditionalGetOrHead(policy));
        Assert.Empty(context.Response.Headers);
    }

    [Fact]
    public void Conditional_read_honors_explicit_header_limits() {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers.IfNoneMatch = "\"v1\"";
        var policy = new ConditionalGetPolicy(EntityTag.Strong("v1"), CacheControl.NeverStore);
        var options = new PreconditionEvaluationOptions { Limits = new HttpInputLimits(1, 1) };

        Assert.True(context.TryHandleConditionalGetOrHead(policy, options));
        Assert.Equal(StatusCodes.Status431RequestHeaderFieldsTooLarge, context.Response.StatusCode);
        Assert.Empty(context.Response.Headers);
    }

    [Fact]
    public void Language_negotiation_reads_repeated_lines_and_keeps_caller_policy() {
        var context = new DefaultHttpContext();
        string[] supported = ["en", "tr"];

        Assert.True(context.Request.TryNegotiateLanguage(supported, "en", out var fallback));
        Assert.Equal("en", fallback);

        context.Request.Headers.AcceptLanguage = new StringValues(["en;q=0", "tr-TR"]);
        Assert.True(context.Request.TryNegotiateLanguage(supported, "en", out var matched));
        Assert.Equal("tr", matched);

        context.Request.Headers.AcceptLanguage = "en;q=0, *;q=0";
        Assert.False(context.Request.TryNegotiateLanguage(supported, "en", out var excluded));
        Assert.Null(excluded);

        Assert.Empty(context.Response.Headers);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public void Bounded_language_negotiation_does_not_use_fallback_after_a_limit_failure() {
        var request = new DefaultHttpContext().Request;
        request.Headers.AcceptLanguage = new StringValues(["tr", "en"]);
        string[] supported = ["en", "tr"];

        Assert.Equal(HttpParseStatus.LimitExceeded,
            request.NegotiateLanguage(supported, "en", new HttpInputLimits(64, 1), out var limited));
        Assert.Null(limited);

        request.Headers.AcceptLanguage = "en;q=0";
        Assert.Equal(HttpParseStatus.Success,
            request.NegotiateLanguage(supported, "en", new HttpInputLimits(64, 1), out var unmatched));
        Assert.Null(unmatched);
    }
}
