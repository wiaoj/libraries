using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wiaoj.Webhooks.Diagnostics;

namespace Wiaoj.Webhooks;

internal sealed partial class WebhookEndpointHealthMonitor(IWebhookEndpointHealthStore store,
    IOptions<WebhookEndpointHealthOptions> options, TimeProvider time, ILogger<WebhookEndpointHealthMonitor> logger) {
    internal async ValueTask<bool> IsSuspendedAsync(WebhookEndpoint endpoint, CancellationToken cancellationToken) =>
        (await this.GetAsync(endpoint, cancellationToken).ConfigureAwait(false))?.Status == WebhookEndpointStatus.Suspended;

    private const int MaxHealthReadAttempts = 3;
    private static readonly TimeSpan HealthReadRetryDelay = TimeSpan.FromMilliseconds(100);

    internal async ValueTask<HealthAdmission> ReadDeliveryAdmissionAsync(WebhookEndpoint endpoint, CancellationToken cancellationToken) {
        for(int attempt = 1; ; attempt++) {
            try {
                return await this.IsSuspendedAsync(endpoint, cancellationToken).ConfigureAwait(false)
                    ? HealthAdmission.Suspended : HealthAdmission.Allowed;
            }
            catch(Exception exception) when(!cancellationToken.IsCancellationRequested) {
                if(attempt == MaxHealthReadAttempts) {
                    LogHealthReadFailed(logger, exception, endpoint.Id);
                    return HealthAdmission.Unavailable;
                }
                await Task.Delay(HealthReadRetryDelay, time, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    internal enum HealthAdmission { Allowed, Suspended, Unavailable }

    internal ValueTask<WebhookEndpointHealth?> GetAsync(WebhookEndpoint endpoint, CancellationToken cancellationToken) =>
        store.GetAsync(DestinationKey(endpoint), cancellationToken);

    internal async ValueTask ReactivateAsync(WebhookEndpoint endpoint, WebhookEndpointHealth? observed, CancellationToken cancellationToken) {
        if(observed is null || observed.Status == WebhookEndpointStatus.Active) {
            return;
        }
        Guid revision = Guid.NewGuid();
        await store.UpdateAsync(DestinationKey(endpoint), current => current?.Revision == observed.Revision
            ? new(WebhookEndpointStatus.Active, 0, null, revision)
            : current, cancellationToken).ConfigureAwait(false);
    }

    internal async ValueTask ObserveAsync(WebhookEndpoint endpoint, WebhookDeliveryResult result, CancellationToken cancellationToken) {
        bool succeeded = result is WebhookDeliveryResult.Delivered;
        bool permanent = result is WebhookDeliveryResult.PermanentFailure { Reason: PermanentFailureReason.DestinationRejected }
            || result is WebhookDeliveryResult.TransientFailure { Exception: HttpRequestException {
                HttpRequestError: HttpRequestError.NameResolutionError
            } or HttpRequestException {
                InnerException: SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData }
            } };
        bool transient = result is WebhookDeliveryResult.TransientFailure {
            Reason: not (TransientFailureReason.RateLimitThrottled or TransientFailureReason.CircuitBreakerOpen
                or TransientFailureReason.AuthorizationUnavailable)
        };
        if(!succeeded && !permanent && !transient) {
            return;
        }

        DateTimeOffset now = time.GetUtcNow();
        Guid revision = Guid.NewGuid();
        WebhookEndpointHealthOptions policy = options.Value;
        try {
            WebhookEndpointHealthUpdate change = await store.UpdateAsync(DestinationKey(endpoint), previous => {
                if(previous?.Status == WebhookEndpointStatus.Suspended) {
                    return previous;
                }
                if(succeeded) {
                    return previous is null or { Status: WebhookEndpointStatus.Active } ? previous
                        : new(WebhookEndpointStatus.Active, 0, null, revision);
                }
                int failures = permanent ? Math.Min(previous?.ConsecutivePermanentFailures ?? 0, int.MaxValue - 1) + 1 : 0;
                DateTimeOffset failureSince = previous?.FailureSince ?? now;
                bool suspend = failures >= policy.MaxConsecutivePermanentFailures
                    || (policy.MaxTimeWithoutSuccess is TimeSpan maximum && now - failureSince >= maximum);
                return new(suspend ? WebhookEndpointStatus.Suspended : WebhookEndpointStatus.Degraded, failures, failureSince, revision);
            }, cancellationToken).ConfigureAwait(false);
            if(change.Before?.Status != WebhookEndpointStatus.Suspended && change.After?.Status == WebhookEndpointStatus.Suspended) {
                WebhookMeter.EndpointSuspendedCount.Add(1);
                LogSuspended(logger, endpoint.Id);
            }
        }
        catch(Exception exception) when(exception is not OperationCanceledException) {
            // The attempt is already persisted; a failed health write must not trigger a second HTTP send.
            LogHealthWriteFailed(logger, exception, endpoint.Id);
        }
    }

    private static string DestinationKey(WebhookEndpoint endpoint) {
        string destination = endpoint.TargetUrl.IsAbsoluteUri ? endpoint.TargetUrl.AbsoluteUri : endpoint.TargetUrl.OriginalString;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{endpoint.Id.Value.Length}:{endpoint.Id.Value}{destination}")));
    }

    [LoggerMessage(1051, LogLevel.Warning, "Webhook endpoint {EndpointId} was suspended after repeated delivery failures.")]
    private static partial void LogSuspended(ILogger logger, WebhookEndpointId endpointId);

    [LoggerMessage(1052, LogLevel.Error, "Could not persist delivery health for webhook endpoint {EndpointId}.")]
    private static partial void LogHealthWriteFailed(ILogger logger, Exception exception, WebhookEndpointId endpointId);

    [LoggerMessage(1053, LogLevel.Error, "Could not read webhook endpoint health for {EndpointId}; delivery was not sent.")]
    private static partial void LogHealthReadFailed(ILogger logger, Exception exception, WebhookEndpointId endpointId);
}
