using System.Diagnostics.CodeAnalysis;

namespace Wiaoj.Resilience.Http.Internal;

internal sealed class HttpRetryOwnershipGuard(string? clientName, IList<DelegatingHandler> handlers) : DelegatingHandler {
    // LoadBalancing.Http reports its owner count through this public contract. The assembly-qualified
    // name keeps Resilience.Http independent of LoadBalancing and rejects a same-named type from
    // another assembly. The contract is covered by the LoadBalancing integration test.
    private const string LoadBalancingRetryOwnerContract =
        "Wiaoj.LoadBalancing.Http.ILoadBalancingHttpRetryOwner, Wiaoj.LoadBalancing.Http";
    private static readonly Lazy<Type?> LoadBalancingRetryOwnerType =
        new(() => Type.GetType(LoadBalancingRetryOwnerContract, throwOnError: false));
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
            int count = handler switch {
                HttpResilienceDelegatingHandler wiaojHandler => wiaojHandler.RetryOwnerCount,
                _ => ExternalRetryOwnerCount(handler)
            };
            if(count > 0)
                retryOwners = Math.Min(retryOwners + count, 2);
        }

        return retryOwners > 1
            ? $"HTTP client '{clientName}' registers more than one active Wiaoj retry layer. Choose a single retry owner."
            : null;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2057",
        Justification = "The public LoadBalancing retry-owner contract and its public property are preserved by its assembly.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075",
        Justification = "The public LoadBalancing retry-owner contract and its public property are preserved by its assembly.")]
    private static int ExternalRetryOwnerCount(DelegatingHandler handler) {
        Type? contract = LoadBalancingRetryOwnerType.Value;
        if(contract is null || !contract.IsInstanceOfType(handler))
            return 0;
        return contract.GetProperty("RetryOwnerCount")?.GetValue(handler) is int count && count > 0
            ? Math.Min(count, 2) : 0;
    }
}
