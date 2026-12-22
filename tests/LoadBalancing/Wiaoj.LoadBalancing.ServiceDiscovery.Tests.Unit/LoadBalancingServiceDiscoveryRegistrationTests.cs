using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.ServiceDiscovery;

namespace Wiaoj.LoadBalancing.ServiceDiscovery.Tests.Unit;

public sealed class LoadBalancingServiceDiscoveryRegistrationTests {
    private sealed class StubPool : IEndpointPool<string> {
        public IReadOnlyList<IEndpointState<string>> Endpoints => [];
        public void UpdateEndpoints(IEnumerable<EndpointDefinition<string>> definitions) { }
        public bool SetEnabled(EndpointId endpointId, bool isEnabled) => false;
        public ValueTask<bool> DrainAsync(EndpointId endpointId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(false);
    }

    private sealed class StubSource : IServiceEndpointSource {
        public async IAsyncEnumerable<EndpointSnapshot> WatchAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default) {
            await Task.CompletedTask;
            yield break;
        }
    }

    [Fact]
    public void BridgeHost_ResolvesItsHostedServiceWithoutASeparatelyRegisteredTimeProvider() {
        // Arrange
        ServiceCollection services = new();
        services.AddSingleton<IEndpointPool<string>>(new StubPool());
        services.AddSingleton<IServiceEndpointSource>(new StubSource());
        services.AddSingleton<ILogger<ServiceDiscoveryBridgeService<string>>>(NullLogger<ServiceDiscoveryBridgeService<string>>.Instance);
        services.AddLoadBalancingServiceDiscoveryBridgeHost<string>(
            options => options.Map = endpoint => $"{endpoint.Host}:{endpoint.Port}");

        using ServiceProvider provider = services.BuildServiceProvider();

        // Act
        IEnumerable<IHostedService> hosted = provider.GetServices<IHostedService>();

        // Assert
        Assert.Single(hosted);
    }
}
