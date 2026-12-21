namespace Wiaoj.Resilience.Http.Internal;

internal sealed class HttpRetryOwnershipGuard(string? clientName, IList<DelegatingHandler> handlers) : DelegatingHandler {
    // LoadBalancing.Http reports its owner count through this public contract. The full name keeps
    // Resilience.Http independent of the LoadBalancing package; the contract is covered by the
    // LoadBalancing integration test.
    private const string LoadBalancingRetryOwnerContract = "Wiaoj.LoadBalancing.Http.ILoadBalancingHttpRetryOwner";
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
            retryOwners += handler switch {
                HttpResilienceDelegatingHandler wiaojHandler => wiaojHandler.RetryOwnerCount,
                _ => ExternalRetryOwnerCount(handler)
            };
            if(retryOwners > 1) {
                return $"HTTP client '{clientName}' registers more than one active Wiaoj retry layer. Choose a single retry owner.";
            }
        }

        return null;
    }

    private static int ExternalRetryOwnerCount(DelegatingHandler handler) {
        foreach(Type contract in handler.GetType().GetInterfaces()) {
            if(!string.Equals(contract.FullName, LoadBalancingRetryOwnerContract, StringComparison.Ordinal))
                continue;
            return contract.GetProperty("RetryOwnerCount")?.GetValue(handler) is int count ? count : 0;
        }

        return 0;
    }
}
