using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Policies;

internal static class DependencyInjectionDemo {
    private enum PoolKey { Orders }

    internal static async Task RunAsync(CancellationToken cancellationToken) {
        EndpointId primary = EndpointId.From("main");
        EndpointId secondary = EndpointId.From("backup");
        ServiceCollection services = new();
        services.AddLoadBalancing(loadBalancing => {
            loadBalancing.AddPool<string>(
                [new(primary, "worker-a"), new(secondary, "worker-b")],
                _ => new RoundRobinPolicy<string>());
            loadBalancing.AddKeyedPool<string>("payments",
                [new(EndpointId.From("payments"), "worker-c")],
                _ => new RoundRobinPolicy<string>());
            loadBalancing.AddKeyedPool<string>(PoolKey.Orders,
                [new(EndpointId.From("orders"), "worker-d")],
                _ => new RoundRobinPolicy<string>());
            loadBalancing.AddCoalescingExecutor<int, string, string>(
                static (endpoint, id, _) => ValueTask.FromResult($"{endpoint}:{id}"),
                maxConcurrentKeys: 2,
                timeout: TimeSpan.FromMinutes(10));
        });

        await using ServiceProvider provider = services.BuildServiceProvider();
        var management = provider.GetRequiredService<IEndpointPool<string>>();
        var selector = provider.GetRequiredService<ILoadBalancer<string>>();
        var executor = provider.GetRequiredService<ICoalescingExecutor<int, string>>();
        management.SetEnabled(primary, false);

        if(!selector.TryAcquire(default, out var lease))
            throw new InvalidOperationException("The scenario expected an eligible backend.");
        using(lease) {
            if(lease.EndpointId != secondary)
                throw new InvalidOperationException("The DI selector did not use the managed pool.");
            Console.WriteLine($"Managed selector chose: {lease.EndpointId}");
        }

        ShowKeyedSelection(provider, "payments", "worker-c");
        ShowKeyedSelection(provider, PoolKey.Orders, "worker-d");

        var result = await executor.ExecuteAsync(42, cancellationToken);
        if(result.Status != CoalescingStatus.Succeeded)
            throw new InvalidOperationException($"The executor did not run: {result.Status}.");
        Console.WriteLine($"DI-owned executor returned: {result.Value}");
    }

    private static void ShowKeyedSelection(IServiceProvider provider, object key, string expectedEndpoint) {
        var selector = provider.GetRequiredKeyedService<ILoadBalancer<string>>(key);
        if(!selector.TryAcquire(default, out var lease))
            throw new InvalidOperationException($"No eligible backend for {key}.");
        using(lease) {
            if(lease.Endpoint != expectedEndpoint)
                throw new InvalidOperationException($"The {key} selector used another pool.");
            Console.WriteLine($"Keyed selector '{key}' chose: {lease.Endpoint}");
        }
    }
}
