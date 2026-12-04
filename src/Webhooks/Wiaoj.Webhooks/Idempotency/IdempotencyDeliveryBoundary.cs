namespace Wiaoj.Webhooks.Idempotency;

/// <summary>Tracks entry into the configured deliverer, not an assertion that bytes reached the recipient.</summary>
internal sealed class IdempotencyDeliveryBoundary {
    private const string ItemKey = "Wiaoj.Webhooks.Idempotency.DeliveryBoundary";

    internal bool Started { get; set; }
    internal bool Protected { get; set; }

    internal static void StartPipeline(WebhookDeliveryContext context) => context.Items[ItemKey] = new IdempotencyDeliveryBoundary();

    internal static IdempotencyDeliveryBoundary? Get(WebhookDeliveryContext context) =>
        context.Items.TryGetValue(ItemKey, out object? state) ? state as IdempotencyDeliveryBoundary : null;

    internal static WebhookDeliveryResult Unknown() => WebhookDeliveryResult.Permanent(
        "Webhook delivery could not be confirmed. Automatic retry was suppressed; verify the recipient before replaying.",
        PermanentFailureReason.DeliveryOutcomeUnknown);

    internal static bool IsUnknown(WebhookDeliveryResult? result) =>
        result is WebhookDeliveryResult.PermanentFailure { Reason: PermanentFailureReason.DeliveryOutcomeUnknown };

    internal static bool CanHaveDispatched(WebhookDeliveryContext context) => Get(context) is { Started: true, Protected: true };

    // A genuine returned status keeps the existing response-based retry policy. Timeout
    // results can carry a synthetic HTTP status, so checking for a status alone is unsafe.
    internal static bool IsExplicitRejection(WebhookDeliveryResult result) => result switch {
        WebhookDeliveryResult.TransientFailure { StatusCode: not null, Exception: null, Reason: TransientFailureReason.ServerUnavailable } => true,
        WebhookDeliveryResult.PermanentFailure { StatusCode: not null } => true,
        _ => false
    };
}
