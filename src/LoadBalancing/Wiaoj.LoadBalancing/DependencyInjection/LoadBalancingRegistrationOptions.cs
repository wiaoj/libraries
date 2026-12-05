using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Configures the pool and selector for a single dependency injection registration.</summary>
public sealed class LoadBalancingRegistrationOptions<TEndpoint> {
    /// <summary>Settings for the shared endpoint pool.</summary>
    public EndpointPoolOptions Pool {
        get;
        set {
            Preca.ThrowIfNull(value);
            field = value;
        }
    } = EndpointPoolOptions.Default;

    /// <summary>Settings for the selector that uses the registered pool.</summary>
    public LoadBalancerOptions<TEndpoint> Selector {
        get;
        set {
            Preca.ThrowIfNull(value);
            field = value;
        }
    } = LoadBalancerOptions<TEndpoint>.Default;
}
