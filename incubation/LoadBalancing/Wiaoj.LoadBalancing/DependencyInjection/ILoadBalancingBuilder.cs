using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.LoadBalancing;

/// <summary>Configures explicit pool and executor registrations.</summary>
public interface ILoadBalancingBuilder {
    /// <summary>The service collection configured by this builder.</summary>
    IServiceCollection Services { get; }
}
