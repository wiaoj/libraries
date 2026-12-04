namespace Wiaoj.Webhooks;

/// <summary>Delivery health of a configured endpoint destination.</summary>
public enum WebhookEndpointStatus {
    /// <summary>A healthy or not yet observed endpoint.</summary>
    Active,
    /// <summary>A failing endpoint still eligible for delivery.</summary>
    Degraded,
    /// <summary>A quarantined endpoint; a successful diagnostic ping can reopen it.</summary>
    Suspended
}

/// <summary>A persisted health state and optimistic concurrency token for a destination.</summary>
/// <param name="Status">Delivery state.</param>
/// <param name="ConsecutivePermanentFailures">Consecutive permanent destination failures.</param>
/// <param name="FailureSince">Start of the observed period without success.</param>
/// <param name="Revision">Opaque concurrency token.</param>
public sealed record WebhookEndpointHealth(WebhookEndpointStatus Status, int ConsecutivePermanentFailures,
    DateTimeOffset? FailureSince, Guid Revision);

/// <summary>Prior and committed values of an atomic update.</summary>
/// <param name="Before">Previous state, or null if absent.</param>
/// <param name="After">Committed state, or null if absent.</param>
public readonly record struct WebhookEndpointHealthUpdate(WebhookEndpointHealth? Before, WebhookEndpointHealth? After);

/// <summary>Durable storage for optional webhook endpoint quarantine.</summary>
public interface IWebhookEndpointHealthStore {
    /// <summary>Reads the current snapshot for an opaque destination key.</summary>
    ValueTask<WebhookEndpointHealth?> GetAsync(string destinationKey, CancellationToken cancellationToken);

    /// <summary>Atomically transforms a snapshot. The pure callback may run again after a concurrent write.</summary>
    /// <remarks>Returning the unchanged snapshot leaves storage unmodified.</remarks>
    ValueTask<WebhookEndpointHealthUpdate> UpdateAsync(
        string destinationKey, Func<WebhookEndpointHealth?, WebhookEndpointHealth?> update, CancellationToken cancellationToken);
}
