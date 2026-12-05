namespace Wiaoj.LoadBalancing;

/// <summary>Manages the backend configuration shared by one or more selectors in this process.</summary>
public interface IEndpointPool<T> {
    /// <summary>Gets a read-only collection of the current backends and their live state.</summary>
    IReadOnlyList<IEndpointState<T>> Endpoints { get; }

    /// <summary>Replaces the backend configuration without invalidating outstanding leases.</summary>
    /// <remarks>Active counts are preserved for matching IDs and equal endpoints.</remarks>
    void UpdateEndpoints(IEnumerable<EndpointDefinition<T>> definitions);

    /// <summary>Changes eligibility for future acquisitions, without cancelling existing leases.</summary>
    /// <returns>Whether an endpoint with the given ID was found.</returns>
    bool SetEnabled(EndpointId endpointId, bool isEnabled);

    /// <summary>Stops new work for the current registration and waits for its existing leases.</summary>
    /// <remarks>Cancellation stops waiting, not draining. Explicitly enable again after it is idle.</remarks>
    /// <returns>Whether the endpoint was registered when draining began.</returns>
    ValueTask<bool> DrainAsync(EndpointId endpointId, CancellationToken cancellationToken = default);
}
