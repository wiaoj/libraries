using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing.Http;

public static class LoadBalancedHttpRequestExtensions {
    private static readonly HttpRequestOptionsKey<EndpointId> SelectedEndpointKey =
        new("Wiaoj.LoadBalancing.Http.SelectedEndpointId");

    /// <summary>Gets the endpoint selected for the most recent handler attempt on this request.</summary>
    /// <remarks>A selection does not guarantee that the request was sent or that a response was received.</remarks>
    public static bool TryGetSelectedEndpointId(this HttpRequestMessage request, out EndpointId endpointId) {
        Preca.ThrowIfNull(request);
        return request.Options.TryGetValue(SelectedEndpointKey, out endpointId);
    }

    internal static void ClearSelectedEndpoint(HttpRequestMessage request) {
        ((IDictionary<string, object?>)request.Options).Remove(SelectedEndpointKey.Key);
    }

    internal static void SetSelectedEndpoint(HttpRequestMessage request, EndpointId endpointId) {
        request.Options.Set(SelectedEndpointKey, endpointId);
    }
}
