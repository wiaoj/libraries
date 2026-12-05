using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wiaoj.Webhooks.AspNetCore.Diagnostics;

namespace Wiaoj.Webhooks.AspNetCore.Filters;

internal static class OwnedInboundIdempotency {
    private static readonly TimeSpan StoreBudget = TimeSpan.FromSeconds(2);
    private static readonly Action<ILogger, Exception?> LogUnconfirmed =
        LoggerMessage.Define(LogLevel.Warning, new EventId(5610, nameof(OwnedInboundIdempotency)),
            "An inbound webhook's owned idempotency operation could not be confirmed.");

    internal static async Task<IResult> InvokeAsync(HttpContext context, ILogger logger, WebhookReceiverPolicy policy,
        string scope, ReadOnlyMemory<byte> rawPayload, TimeProvider timeProvider, Func<IdempotencyKey, Task> invoke) {
        CancellationToken requestCancellation = context.RequestAborted;
        requestCancellation.ThrowIfCancellationRequested();
        IdempotencyKey? extracted = policy.IdempotencyKeyExtractor(context, rawPayload);
        if(extracted is not { } original || string.IsNullOrWhiteSpace(original.Value) || policy.IdempotencyWindow <= TimeSpan.Zero) {
            return ReportUnavailable(logger);
        }

        // Do not change the key passed to user handlers; the stored key is namespaced and fixed-size.
        string framed = string.Concat(scope.Length.ToString(CultureInfo.InvariantCulture), ":", scope, original.Value);
        IdempotencyKey key = new("webhooks:inbound:owned:" + Sha256Hash.Compute(framed).ToString());
        Guid owner = Guid.NewGuid();
        IOwnedIdempotencyStore store;
        IdempotencyReservationStatus admission;
        bool admissionTimedOut;
        try {
            if(context.RequestServices.GetService<IIdempotencyStore>() is not IOwnedIdempotencyStore owned) {
                requestCancellation.ThrowIfCancellationRequested();
                return ReportUnavailable(logger);
            }
            store = owned;
            (admission, admissionTimedOut) = await AwaitStoreAsync(
                token => store.TryReserveAsync(key, owner, policy.IdempotencyWindow, token),
                timeProvider, requestCancellation).ConfigureAwait(false);
        }
        catch(Exception) {
            requestCancellation.ThrowIfCancellationRequested();
            return ReportUnavailable(logger);
        }

        if(admissionTimedOut || requestCancellation.IsCancellationRequested) {
            // A confirmed claim may be released, but only with its exact token. If the store
            // never returned an admission, leave any late claim to expire instead.
            if(admission == IdempotencyReservationStatus.Acquired) {
                try {
                    _ = await AwaitStoreAsync(token => store.TryReleaseAsync(key, owner, token),
                        timeProvider, CancellationToken.None).ConfigureAwait(false);
                }
                catch(Exception) {
                    LogUnconfirmed(logger, null);
                }
            }
            requestCancellation.ThrowIfCancellationRequested();
            return ReportUnavailable(logger);
        }
        if(admission == IdempotencyReservationStatus.Processed) {
            return WebhookReceiverResponses.Ok;
        }
        if(admission != IdempotencyReservationStatus.Acquired) {
            return WebhookReceiverResponses.IdempotencyUnavailable();
        }

        // Once invoked, a failure or cancellation does not prove the handler had no side
        // effects. Keep the owned claim; never release or replace it as a retry shortcut.
        await invoke(original).ConfigureAwait(false);
        bool complete;
        bool completionTimedOut;
        try {
            (complete, completionTimedOut) = await AwaitStoreAsync(token => store.TryCompleteAsync(key, owner, token),
                timeProvider, CancellationToken.None).ConfigureAwait(false);
        }
        catch(Exception) {
            requestCancellation.ThrowIfCancellationRequested();
            return ReportUnavailable(logger);
        }
        requestCancellation.ThrowIfCancellationRequested();
        return complete && !completionTimedOut ? WebhookReceiverResponses.Ok : ReportUnavailable(logger);
    }

    private static IResult ReportUnavailable(ILogger logger) {
        LogUnconfirmed(logger, null);
        return WebhookReceiverResponses.IdempotencyUnavailable();
    }

    private static async ValueTask<(T Result, bool TimedOut)> AwaitStoreAsync<T>(
        Func<CancellationToken, ValueTask<T>> operation, TimeProvider timeProvider, CancellationToken cancellationToken) {
        long started = timeProvider.GetTimestamp();
        using CancellationTokenSource budget = new(StoreBudget, timeProvider);
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);
        // Don't detach work using request-scoped services. A cooperative store bounds the
        // request, and a late admission is not permission to run.
        T result = await operation(deadline.Token).ConfigureAwait(false);
        return (result, budget.IsCancellationRequested || timeProvider.GetElapsedTime(started) >= StoreBudget);
    }
}
