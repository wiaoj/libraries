using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class SingletonScopeOwnershipTests {
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SingletonSelectorDoesNotRetainScopedRequestResources() {
        var services = new ServiceCollection();
        var disposal = new DisposalState();
        services.AddSingleton(disposal);
        services.AddScoped(provider => new ScopedRequestResource(provider.GetRequiredService<DisposalState>()));
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => pool.AddEndpoint("primary", "worker")));
        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var selector = provider.GetRequiredService<ILoadBalancer<string>>();

        WeakReference resource = SelectFromScopedRequest(provider, selector);

        Assert.True(disposal.Disposed);
        Assert.Same(selector, provider.GetRequiredService<ILoadBalancer<string>>());
        long started = Stopwatch.GetTimestamp();
        while(resource.IsAlive && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(3)) {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            if(resource.IsAlive)
                await Task.Delay(10, Cancellation);
        }
        Assert.False(resource.IsAlive, "The singleton selector retained a scoped request resource.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference SelectFromScopedRequest(IServiceProvider provider, ILoadBalancer<string> selector) {
        using var scope = provider.CreateScope();
        Assert.Same(selector, scope.ServiceProvider.GetRequiredService<ILoadBalancer<string>>());
        var resource = scope.ServiceProvider.GetRequiredService<ScopedRequestResource>();
        Assert.True(selector.TryAcquire(new LoadBalancingContext { State = resource }, out var lease));
        lease.Dispose();
        Assert.False(provider.GetRequiredService<DisposalState>().Disposed);
        return new WeakReference(resource);
    }

    private sealed class ScopedRequestResource(DisposalState owner) : IDisposable {
        public void Dispose() => owner.Disposed = true;
    }

    private sealed class DisposalState {
        public bool Disposed { get; set; }
    }
}
