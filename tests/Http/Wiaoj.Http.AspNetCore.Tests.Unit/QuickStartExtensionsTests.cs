using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class QuickStartExtensionsTests {
    [Fact]
    public void Default_handling_result_cannot_be_mistaken_for_continuation() {
        Assert.Throws<InvalidOperationException>(() => default(ConditionalHandling).IsHandled);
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

        Assert.Equal("en", context.Request.NegotiateLanguage(supported, "en").Language);

        context.Request.Headers.AcceptLanguage = new StringValues(["en;q=0", "tr-TR"]);
        Assert.Equal("tr", context.Request.NegotiateLanguage(supported, "en").Language);

        context.Request.Headers.AcceptLanguage = "en;q=0, *;q=0";
        Assert.Equal(LanguageSelectionStatus.NotAcceptable, context.Request.NegotiateLanguage(supported, "en").Status);

        Assert.Empty(context.Response.Headers);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public void Bounded_language_negotiation_does_not_use_fallback_after_a_limit_failure() {
        var request = new DefaultHttpContext().Request;
        request.Headers.AcceptLanguage = new StringValues(["tr", "en"]);
        var supported = LanguageCatalog.Create("en", "tr");

        var limited = request.NegotiateLanguage(supported, "en", new HttpInputLimits(64, 1));
        Assert.Equal(LanguageSelectionStatus.LimitExceeded, limited.Status);
        Assert.Null(limited.Language);
        request.Headers.AcceptLanguage = "en;q=0";
        var unmatched = request.NegotiateLanguage(supported, "en", new HttpInputLimits(64, 1));
        Assert.Equal(LanguageSelectionStatus.NotAcceptable, unmatched.Status);
        Assert.Null(unmatched.Language);
    }
}
