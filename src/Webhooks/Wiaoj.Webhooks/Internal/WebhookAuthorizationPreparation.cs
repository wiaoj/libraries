namespace Wiaoj.Webhooks.Internal;

internal interface IWebhookAuthorizationPreparation {
    bool IsRequired(WebhookEndpointId endpoint);
    Task<Preparation> PrepareAsync(WebhookDeliveryContext context, CancellationToken ct);
}

internal sealed class NoWebhookAuthorization : IWebhookAuthorizationPreparation {
    internal static NoWebhookAuthorization Instance { get; } = new();
    private static readonly Task<Preparation> Result = Task.FromResult(Preparation.None);

    public bool IsRequired(WebhookEndpointId endpoint) => false;

    public Task<Preparation> PrepareAsync(WebhookDeliveryContext context, CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        return Result;
    }
}

internal readonly record struct Preparation(PreparedRequestAuthorization Lease, WebhookDeliveryResult? Failure) {
    internal static Preparation None => new(PreparedRequestAuthorization.None, null);
    internal static Preparation Unavailable => new(PreparedRequestAuthorization.None,
        new WebhookDeliveryResult.TransientFailure("Webhook authorization temporarily unavailable.", TransientFailureReason.AuthorizationUnavailable));

    internal static WebhookDeliveryResult InvalidTransport =>
        WebhookDeliveryResult.Permanent("Webhook request authorization cannot be applied safely.", PermanentFailureReason.SecurityValidationFailed);
}

// This object flows on the call stack, not through the delivery context.
internal abstract class PreparedRequestAuthorization {
    internal static PreparedRequestAuthorization None { get; } = new NoCredential();

    internal abstract bool IsAuthenticated { get; }
    internal virtual bool Permits(Uri target) => true;
    internal virtual void Attach(HttpRequestMessage request) { }
    internal virtual void Observe(HttpResponseMessage response) { }

    private sealed class NoCredential : PreparedRequestAuthorization {
        internal override bool IsAuthenticated => false;
    }
}

internal interface IAuthorizedWebhookTransport {
    bool AcceptsAuthorization { get; }
    Task<WebhookDeliveryResult> DispatchAsync(WebhookDeliveryContext context, PreparedRequestAuthorization authorization, CancellationToken ct);
}
