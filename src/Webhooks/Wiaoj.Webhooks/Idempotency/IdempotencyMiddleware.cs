using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Wiaoj.Webhooks.Diagnostics;

namespace Wiaoj.Webhooks.Idempotency;

/// <summary>
/// Webhook delivery middleware that prevents duplicate deliveries using an <see cref="IIdempotencyStore"/> and <see cref="IIdempotencyKeyGenerator"/>.
/// </summary>
public sealed class IdempotencyMiddleware : IWebhookMiddleware {
    internal static readonly TimeSpan FinalizationTimeout = TimeSpan.FromSeconds(2);
    private readonly IIdempotencyStore _store;
    private readonly IIdempotencyKeyGenerator _keyGenerator;
    private readonly IdempotencyOptions _options;
    private readonly ILogger<IdempotencyMiddleware> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="IdempotencyMiddleware"/> class.
    /// </summary>
    /// <param name="store">The persistent or in-memory idempotency store.</param>
    /// <param name="keyGenerator">The strategy used to generate deterministic idempotency keys.</param>
    /// <param name="options">The idempotency configuration options.</param>
    /// <param name="logger">The logger instance.</param>
    public IdempotencyMiddleware(
        IIdempotencyStore store,
        IIdempotencyKeyGenerator keyGenerator,
        IdempotencyOptions options,
        ILogger<IdempotencyMiddleware> logger) {
        Preca.ThrowIfNull(store);
        Preca.ThrowIfNull(keyGenerator);
        Preca.ThrowIfNull(options);
        Preca.ThrowIfNull(logger);

        options.Validate();
        this._store = store;
        this._keyGenerator = keyGenerator;
        this._options = options;
        this._logger = logger;
    }

    /// <inheritdoc/>
    public async Task InvokeAsync(WebhookDeliveryContext context, WebhookDelegate next, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(context);
        Preca.ThrowIfNull(next);

        IdempotencyKey key = this._options.CustomKeySelector is not null
            ? this._options.CustomKeySelector(context)
            : this._keyGenerator.GenerateKey(context);

        context.SetIdempotencyKey(key);
        Activity.Current?.SetTag("webhook.idempotency_key", key.Value);

        if(this._options.BypassOnReplay && context.IsReplay()) {
            await next(context, cancellationToken).ConfigureAwait(false);
            return;
        }

        IOwnedIdempotencyStore? owned = this._store as IOwnedIdempotencyStore;
        Guid owner = Guid.NewGuid();
        IdempotencyReservationStatus reservation = owned is not null
            ? await owned.TryReserveAsync(key, owner, this._options.Window, cancellationToken).ConfigureAwait(false)
            : await this._store.TryMarkProcessedAsync(key, this._options.Window, cancellationToken).ConfigureAwait(false)
                ? IdempotencyReservationStatus.Acquired
                : IdempotencyReservationStatus.Pending;

        if(reservation is not (IdempotencyReservationStatus.Acquired or IdempotencyReservationStatus.Processed)) {
            context.SetResult(IdempotencyDeliveryBoundary.Unknown());
            return;
        }
        if(reservation == IdempotencyReservationStatus.Processed) {
            this._logger.LogPipelineShortCircuited(context.Endpoint.Id, $"Duplicate event intercepted by IdempotencyStore with key '{key.Value}'.");

            Activity? activity = Activity.Current;
            if(activity is not null) {
                activity.SetTag("webhook.deduplicated", true);
                activity.AddEvent(new ActivityEvent("webhook.deduplicated", tags: new ActivityTagsCollection {
                    { "webhook.idempotency_key", key.Value },
                    { "webhook.endpoint_id", context.Endpoint.Id.Value }
                }));
            }

            TagList tags = new() {
                { "webhook.endpoint_id", context.Endpoint.Id.Value },
                { "webhook.source", "IdempotencyStore" }
            };
            WebhookMeter.DeduplicatedCount.Add(1, tags);

            context.SetResult(WebhookDeliveryResult.Duplicate(key.Value));
            return;
        }

        IdempotencyDeliveryBoundary? boundary = IdempotencyDeliveryBoundary.Get(context);
        if(boundary is not null) {
            boundary.Protected = true;
        }
        try {
            await next(context, cancellationToken).ConfigureAwait(false);
        }
        catch {
            // The request token cannot cancel cleanup. Do not mask the original pipeline failure.
            if(owned is not null && context.HasSuccessResult()) {
                await this.UpdateOwnedAsync(owned, key, owner, complete: true).ConfigureAwait(false);
            }
            else if(owned is not null && boundary is { Started: false }) {
                await this.UpdateOwnedAsync(owned, key, owner, complete: false).ConfigureAwait(false);
            }
            throw;
        }

        if(owned is not null && context.HasSuccessResult()) {
            await this.UpdateOwnedAsync(owned, key, owner, complete: true).ConfigureAwait(false);
        }
        else if(owned is not null && (boundary is { Started: false }
            || (context.TryGetResult(out WebhookDeliveryResult? result) && IdempotencyDeliveryBoundary.IsExplicitRejection(result)))) {
            await this.UpdateOwnedAsync(owned, key, owner, complete: false).ConfigureAwait(false);
        }
    }

    private async Task UpdateOwnedAsync(IOwnedIdempotencyStore store, IdempotencyKey key, Guid owner, bool complete) {
        try {
            using CancellationTokenSource deadline = new(FinalizationTimeout);
            Task<bool> update = (complete
                ? store.TryCompleteAsync(key, owner, deadline.Token)
                : store.TryReleaseAsync(key, owner, deadline.Token)).AsTask();
            try {
                _ = await update.WaitAsync(deadline.Token).ConfigureAwait(false);
            }
            catch(OperationCanceledException) when(deadline.IsCancellationRequested) {
                // Observe a late fault without keeping the request open for an uncooperative custom store.
                _ = update.ContinueWith(static failed => { _ = failed.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                throw;
            }
        }
        catch(Exception error) {
            LogReservationUpdateFailed(this._logger, error);
        }
    }

    private static readonly Action<ILogger, Exception?> LogReservationUpdateFailed =
        LoggerMessage.Define(LogLevel.Warning, new EventId(5603, nameof(LogReservationUpdateFailed)),
            "Could not finalize a webhook idempotency reservation; its expiry remains in force.");
}
