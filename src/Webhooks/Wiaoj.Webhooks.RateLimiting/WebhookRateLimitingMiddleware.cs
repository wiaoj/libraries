using Microsoft.Extensions.Logging;
using Wiaoj.Extensions;
using Wiaoj.Preconditions;
using Wiaoj.RateLimiting;
using Wiaoj.Webhooks.RateLimiting.Diagnostics;

namespace Wiaoj.Webhooks.RateLimiting;

/// <summary>
/// Webhook delivery middleware that enforces rate limiting policies via <see cref="IRateLimiter"/>
/// and re-enqueues throttled deliveries with calculated backoff delays.
/// </summary>
internal sealed class WebhookRateLimitingMiddleware : IWebhookMiddleware {
    private readonly IRateLimiter _rateLimiter;
    private readonly WebhookRateLimitingOptions _options;
    private readonly ILogger<WebhookRateLimitingMiddleware> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="WebhookRateLimitingMiddleware"/> class.
    /// </summary>
    public WebhookRateLimitingMiddleware(
        IRateLimiter rateLimiter,
        WebhookRateLimitingOptions options,
        ILogger<WebhookRateLimitingMiddleware> logger) {
        Preca.ThrowIfNull(rateLimiter);
        Preca.ThrowIfNull(options);
        Preca.ThrowIfNull(logger);

        this._rateLimiter = rateLimiter;
        this._options = options;
        this._logger = logger;
    }

    /// <inheritdoc/>
    public async Task InvokeAsync(WebhookDeliveryContext context, WebhookDelegate next, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(context);
        Preca.ThrowIfNull(next);

        RateLimitDecision decision;
        if(this._options.TierResolver is { } resolveTiers) {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<RateLimitTier> tiers = resolveTiers(context);
            int cost = this._options.CostResolver(context);
            RateLimitTierDecision result = await this._rateLimiter.TryAcquireTiersAsync(tiers, cost, cancellationToken).ConfigureAwait(false);
            decision = result.Decision;
        }
        else {
            string key = this._options.KeySelector(context);
            int cost = this._options.CostResolver(context);
            decision = this._options.PolicyName is not null
                ? await this._rateLimiter.TryAcquireAsync(this._options.PolicyName, key, cost, cancellationToken).ConfigureAwait(false)
                : await this._rateLimiter.TryAcquireAsync(key, cost, cancellationToken).ConfigureAwait(false);
        }

        if(decision.AsOutcome() is RateLimitRejection { Reason: RateLimitRejectionReason.CostExceedsCapacity }) {
            context.SetResult(WebhookDeliveryResult.Permanent("Delivery cost exceeds rate limit capacity.",
                PermanentFailureReason.RateLimitCostExceedsCapacity));
            return;
        }

        if(!decision.IsAllowed) {
            TimeSpan retryAfter = decision.RetryAfter.ToPositiveOrDefault(1.Seconds());

            this._logger.LogRateLimitExceeded(context.Endpoint.Id.Value, retryAfter.TotalMilliseconds);
            context.SetResult(WebhookDeliveryResult.RateLimited(context.Endpoint.Id.Value, retryAfter));
            return;
        }

        await next(context, cancellationToken).ConfigureAwait(false);
    }
}
