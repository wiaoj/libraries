namespace Wiaoj.Webhooks.Internal;

internal sealed class WebhookOAuth : IWebhookAuthorizationPreparation {
    private readonly Dictionary<WebhookEndpointId, string> _bindings;
    private readonly Dictionary<string, OAuthTokenSlot> _slots;

    public WebhookOAuth(IEnumerable<OAuthBinding> bindings, IEnumerable<WebhookOAuthProfile> profiles,
        IHttpClientFactory clients, TimeProvider clock) {
        this._bindings = bindings.ToDictionary(b => b.Endpoint, b => b.Profile);
        this._slots = profiles.ToDictionary(p => p.Name, p => new OAuthTokenSlot(p, clients, clock), StringComparer.Ordinal);
    }

    internal static WebhookDeliveryResult Invalid(string message = "Invalid webhook authorization configuration.") =>
        WebhookDeliveryResult.Permanent(message, PermanentFailureReason.SecurityValidationFailed);

    private static bool HasConflict(IReadOnlyDictionary<string, string>? headers) =>
        headers?.Keys.Any(name => name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Host", StringComparison.OrdinalIgnoreCase)) == true;

    public bool IsRequired(WebhookEndpointId endpoint) => this._bindings.ContainsKey(endpoint);

    public async Task<Preparation> PrepareAsync(WebhookDeliveryContext context, CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if(!this._bindings.TryGetValue(context.Endpoint.Id, out string? name)) return Preparation.None;
        if(string.IsNullOrWhiteSpace(name) || !this._slots.TryGetValue(name, out OAuthTokenSlot? slot)
            || !slot.Permits(context.TargetUrl) || HasConflict(context.Endpoint.CustomHeaders)
            || HasConflict(context.GetHeaders())) return new(PreparedRequestAuthorization.None, Invalid());

        try {
            return await slot.AcquireAsync(ct).ConfigureAwait(false);
        }
        catch(Exception ex) when(ex is not (OutOfMemoryException or AccessViolationException)) {
            ct.ThrowIfCancellationRequested();
            return Preparation.Unavailable;
        }
    }
}
