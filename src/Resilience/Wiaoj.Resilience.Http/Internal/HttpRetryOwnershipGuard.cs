namespace Wiaoj.Resilience.Http.Internal;

internal sealed class HttpRetryOwnershipGuard(string? clientName, IList<DelegatingHandler> handlers) : DelegatingHandler {
    private readonly Lazy<string?> _violation = new(() => FindViolation(clientName, handlers));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
        return this._violation.Value is { } error
            ? Task.FromException<HttpResponseMessage>(new InvalidOperationException(error))
            : base.SendAsync(request, cancellationToken);
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) {
        if(this._violation.Value is { } error) {
            throw new InvalidOperationException(error);
        }

        return base.Send(request, cancellationToken);
    }

    private static string? FindViolation(string? clientName, IList<DelegatingHandler> handlers) {
        int retryOwners = 0;
        foreach(DelegatingHandler handler in handlers) {
            if(handler is HttpResilienceDelegatingHandler wiaojHandler) {
                retryOwners += wiaojHandler.RetryOwnerCount;
                if(retryOwners > 1) {
                    return $"HTTP client '{clientName}' registers more than one active Wiaoj retry layer. Choose a single retry owner.";
                }
            }
        }

        return null;
    }
}
