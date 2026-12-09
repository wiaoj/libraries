using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class QuickStartExtensionsTests {
    [Fact]
    public void Default_handling_result_cannot_be_mistaken_for_continuation() {
        Assert.Throws<InvalidOperationException>(() => default(HttpResult<PreconditionDecision>).IsHandled);
    }

    [Fact]
    public void IsHandled_only_accepts_real_adapter_results() {
        HttpResult<PreconditionDecision>[] unexpected = [new HttpAbsent(), new HttpInvalid(), new HttpUnsupported(), new HttpNotAcceptable(),
            new HttpSuccess<PreconditionDecision>((PreconditionDecision)123)];
        foreach(var result in unexpected) Assert.Throws<InvalidOperationException>(() => result.IsHandled);
        HttpResult<PreconditionDecision> limit = new HttpLimitExceeded();
        Assert.True(limit.IsHandled);
        HttpResult<PreconditionDecision> proceed = new HttpSuccess<PreconditionDecision>(PreconditionDecision.Continue);
        Assert.False(proceed.IsHandled);
    }

    [Fact]
    public void Conditional_read_honors_explicit_header_limits() {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers.IfNoneMatch = "\"v1\"";
        var policy = new ConditionalScenario(EntityTag.Strong("v1"), CacheControl.NeverStore);
        var options = new HttpPreconditionOptions { Limits = new HttpInputLimits(1, 1) };

        Assert.True(context.HandlePreconditions(policy.Representation, policy.Cache, options).IsHandled);
        Assert.Equal(StatusCodes.Status431RequestHeaderFieldsTooLarge, context.Response.StatusCode);
        Assert.Empty(context.Response.Headers);
    }

    [Fact]
    public void Language_negotiation_reads_repeated_lines_and_keeps_caller_policy() {
        var context = new DefaultHttpContext();
        var supported = LanguageCatalog.Create("en", "tr");

        Assert.Equal("en", context.Request.NegotiateLanguage(supported, "en").Value);

        context.Request.Headers.AcceptLanguage = new StringValues(["en;q=0", "tr-TR"]);
        Assert.Equal("tr", context.Request.NegotiateLanguage(supported, "en").Value);

        context.Request.Headers.AcceptLanguage = "en;q=0, *;q=0";
        Assert.True(context.Request.NegotiateLanguage(supported, "en") is HttpNotAcceptable);

        Assert.Empty(context.Response.Headers);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public void Bounded_language_negotiation_does_not_use_fallback_after_a_limit_failure() {
        var request = new DefaultHttpContext().Request;
        request.Headers.AcceptLanguage = new StringValues(["tr", "en"]);
        var supported = LanguageCatalog.Create("en", "tr");

        var limited = request.NegotiateLanguage(supported, "en", new HttpInputLimits(64, 1));
        Assert.True(limited is HttpLimitExceeded);
        Assert.False(limited.TryGetValue(out var limitedLanguage));
        Assert.Null(limitedLanguage);
        request.Headers.AcceptLanguage = "en;q=0";
        var unmatched = request.NegotiateLanguage(supported, "en", new HttpInputLimits(64, 1));
        Assert.True(unmatched is HttpNotAcceptable);
        Assert.False(unmatched.TryGetValue(out var unmatchedLanguage));
        Assert.Null(unmatchedLanguage);
    }
}
