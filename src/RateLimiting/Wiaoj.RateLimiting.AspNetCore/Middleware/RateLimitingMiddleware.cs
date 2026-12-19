using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Globalization;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Wiaoj.Http;
using Wiaoj.Http.AspNetCore;
using Wiaoj.Preconditions;

namespace Wiaoj.RateLimiting.AspNetCore.Middleware;

/// <summary>
/// ASP.NET Core middleware that enforces rate limiting using endpoint metadata, named policies, and RFC standards.
/// </summary>
internal sealed class RateLimitingMiddleware {
    private static readonly string Version =
        typeof(RateLimitingMiddleware).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(RateLimitingMiddleware).Assembly.GetName().Version?.ToString() ?? "1.0.0";
    private static readonly Meter Meter = new("Wiaoj.RateLimiting.AspNetCore", Version);
    private static readonly Counter<long> TypedAdmissions = Meter.CreateCounter<long>("rate_limit.http.typed_admissions");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly RequestDelegate _next;
    private readonly IRateLimiter _rateLimiter;
    private readonly IOptionsMonitor<RateLimiterAspNetCoreOptions> _optionsMonitor;

    /// <summary>
    /// Initializes a new instance of the <see cref="RateLimitingMiddleware"/> class.
    /// </summary>
    public RateLimitingMiddleware(
        RequestDelegate next,
        IRateLimiter rateLimiter,
        IOptionsMonitor<RateLimiterAspNetCoreOptions> optionsMonitor) {
        Preca.ThrowIfNull(next);
        Preca.ThrowIfNull(rateLimiter);
        Preca.ThrowIfNull(optionsMonitor);

        this._next = next;
        this._rateLimiter = rateLimiter;
        this._optionsMonitor = optionsMonitor;
    }

    public async Task InvokeAsync(HttpContext context) {
        Preca.ThrowIfNull(context);

        RateLimiterAspNetCoreOptions options = this._optionsMonitor.CurrentValue;

        Endpoint? endpoint = context.GetEndpoint();
        RateLimitMetadata? metadata = endpoint?.Metadata.GetMetadata<RateLimitMetadata>();
        DisableRateLimitingAttribute? disabledAttr = endpoint?.Metadata.GetMetadata<DisableRateLimitingAttribute>();

        RequestPolicyMetadata? typed = endpoint?.Metadata.GetMetadata<RequestPolicyMetadata>();
        NamedEndpointPolicy? named = endpoint?.Metadata.GetMetadata<NamedEndpointPolicy>();

        if(metadata?.IsDisabled == true || disabledAttr is not null
            || ((typed is not null || named is not null)
                && endpoint?.Metadata.GetMetadata<ExplicitRateLimitExemption>() is not null)) {
            await this._next(context).ConfigureAwait(false);
            return;
        }

        int cost;
        if(metadata?.DynamicCostResolver is not null) {
            cost = Math.Max(1, metadata.DynamicCostResolver(context));
        }
        else if(metadata?.Cost is not null) {
            cost = metadata.Cost.Value;
        }
        else if(endpoint?.Metadata.GetMetadata<RateLimitCostAttribute>() is { } costAttr) {
            cost = costAttr.Cost;
        }
        else {
            cost = Math.Max(1, options.DefaultCostResolver(context));
        }

        if(typed is not null) {
            if(endpoint!.Metadata.GetOrderedMetadata<RequestPolicyMetadata>().Count != 1)
                throw new InvalidOperationException("An endpoint can use only one typed request policy.");

            if(named is not null || endpoint?.Metadata.GetOrderedMetadata<RateLimitMetadata>().Any(m => m.PolicyName is not null) == true)
                throw new InvalidOperationException("An endpoint cannot use a typed request policy and a named rate limit together.");

            ConcurrencyAcquisition admission;
            try {
                context.RequestAborted.ThrowIfCancellationRequested();
                admission = await typed.AcquireAsync(context, cost).ConfigureAwait(false);
            }
            catch(OperationCanceledException) when(context.RequestAborted.IsCancellationRequested) {
                RecordAdmission(typed.Kind, "canceled");
                throw;
            }
            if(admission.TryGetValue(out IConcurrencyPermit? permit)) {
                using(permit) {
                    RecordAdmission(typed.Kind, "allowed");
                    context.RequestAborted.ThrowIfCancellationRequested();
                    await this._next(context).ConfigureAwait(false);
                }
                return;
            }
            admission.TryGetValue(out RateLimitRejection rejection);
            context.RequestAborted.ThrowIfCancellationRequested();
            bool unavailable = rejection.Reason == RateLimitRejectionReason.StoreUnavailable;
            RecordAdmission(typed.Kind, unavailable ? "store_unavailable" : "rejected", admission.RejectedDepth);
            await RejectAsync(context, options, new RateLimitDecision(rejection),
                unavailable ? StatusCodes.Status503ServiceUnavailable : options.StatusCode, unavailable).ConfigureAwait(false);
            return;
        }

        if(named is not null) context.RequestAborted.ThrowIfCancellationRequested();
        RateLimitDecision decision = (named is not null
            ? await this._rateLimiter.TryAcquireAsync(named.Name, options.KeySelector.GetKey(context), cost, context.RequestAborted)
                .ConfigureAwait(false)
            : await this.AcquireAsync(context, options, metadata, cost).ConfigureAwait(false));

        if(named is not null) context.RequestAborted.ThrowIfCancellationRequested();

        if(decision.IsAllowed) {
            if(options.EnableIetfHeaders && decision.Remaining.HasValue) {
                context.Response.Headers[RateLimitConstants.Headers.RateLimitRemaining] = decision.Remaining.Value.ToString(CultureInfo.InvariantCulture);
            }

            await this._next(context).ConfigureAwait(false);
            return;
        }

        bool namedStoreUnavailable = named is not null && decision.RejectionReason == RateLimitRejectionReason.StoreUnavailable;
        await RejectAsync(context, options, decision, namedStoreUnavailable ? StatusCodes.Status503ServiceUnavailable : options.StatusCode,
            namedStoreUnavailable).ConfigureAwait(false);
    }

    private static void RecordAdmission(string kind, string outcome, int? depth = null) =>
        TypedAdmissions.Add(1, new KeyValuePair<string, object?>("rule.kind", kind),
            new KeyValuePair<string, object?>("outcome", outcome),
            new KeyValuePair<string, object?>("rule.depth", depth is >= 0 and <= 8 ? depth : null));

    private static async Task RejectAsync(HttpContext context, RateLimiterAspNetCoreOptions options,
        RateLimitDecision decision, int statusCode, bool serviceUnavailable = false) {
        context.Response.StatusCode = statusCode;

        int? retryAfterSeconds = null;
        if(decision.RetryAfter is { } retryAfter) {
            retryAfterSeconds = RetryAfter.ToDeltaSeconds(retryAfter);

            string secStr = retryAfterSeconds.Value.ToString(CultureInfo.InvariantCulture);
            context.Response.Headers[RateLimitConstants.Headers.RetryAfter] = secStr;

            if(options.EnableIetfHeaders) {
                context.Response.Headers[RateLimitConstants.Headers.RateLimitReset] = secStr;
            }
        }

        if(options.EnableIetfHeaders && decision.Remaining.HasValue) {
            context.Response.Headers[RateLimitConstants.Headers.RateLimitRemaining] = decision.Remaining.Value.ToString(CultureInfo.InvariantCulture);
        }

        if(options.OnRejectedAsync is not null) {
            await options.OnRejectedAsync(context, decision).ConfigureAwait(false);
            return;
        }

        context.Response.Headers.SetCacheControl(CacheControl.NeverStore);
        await WriteProblemDetailsResponseAsync(context, options, decision, statusCode, serviceUnavailable, retryAfterSeconds).ConfigureAwait(false);
    }

    private async ValueTask<RateLimitDecision> AcquireAsync(
        HttpContext context, RateLimiterAspNetCoreOptions options, RateLimitMetadata? metadata, int cost) {
        IReadOnlyList<RateLimitTier>? tiers = options.ResolveTiers?.Invoke(context);
        if(tiers is null) {
            string key = options.KeySelector.GetKey(context);
            return metadata?.PolicyName is not null
                ? await this._rateLimiter.TryAcquireAsync(metadata.PolicyName, key, cost, context.RequestAborted).ConfigureAwait(false)
                : await this._rateLimiter.TryAcquireAsync(key, cost, context.RequestAborted).ConfigureAwait(false);
        }

        RateLimitTierDecision result = await this._rateLimiter.TryAcquireTiersAsync(
            tiers, cost, context.RequestAborted).ConfigureAwait(false);
        return result.Decision;
    }

    private static async Task WriteProblemDetailsResponseAsync(
        HttpContext context,
        RateLimiterAspNetCoreOptions options,
        RateLimitDecision decision,
        int statusCode, bool serviceUnavailable, int? retryAfterSeconds) {

        ProblemDetails problemDetails = new() {
            Type = serviceUnavailable ? "about:blank" : RateLimitConstants.Uris.Rfc6585,
            Title = serviceUnavailable ? "Service Unavailable" : "Too Many Requests",
            Status = statusCode,
            Detail = decision.RejectionReason switch {
                RateLimitRejectionReason.CostExceedsCapacity => "Request cost exceeds policy capacity.",
                RateLimitRejectionReason.StoreUnavailable => "Rate limit storage is unavailable.",
                _ when retryAfterSeconds.HasValue => $"Rate limit exceeded. Retry after {retryAfterSeconds.Value} seconds.",
                _ => "Rate limit exceeded."
            },
            Instance = context.Request.Path
        };

        problemDetails.Extensions["rejectionReason"] = decision.RejectionReason.ToString();
        if(retryAfterSeconds.HasValue) {
            problemDetails.Extensions["retryAfter"] = retryAfterSeconds.Value;
        }
        if(decision.Remaining.HasValue) {
            problemDetails.Extensions["remaining"] = decision.Remaining.Value;
        }

        options.ProblemDetailsCustomizer?.Invoke(problemDetails, context, decision);

        if(context.RequestServices?.GetService<IProblemDetailsService>() is { } problemDetailsService) {
            ProblemDetailsContext problemContext = new() {
                HttpContext = context,
                ProblemDetails = problemDetails
            };

            if(await problemDetailsService.TryWriteAsync(problemContext).ConfigureAwait(false)) {
                return;
            }
        }

        context.Response.ContentType = RateLimitConstants.ContentTypes.ProblemJson;
        await JsonSerializer.SerializeAsync(context.Response.Body, problemDetails, JsonOptions, context.RequestAborted).ConfigureAwait(false);
    }
}