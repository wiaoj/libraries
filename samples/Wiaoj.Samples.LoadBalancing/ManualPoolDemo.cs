using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Policies;

internal static class ManualPoolDemo {
    internal static Task RunAsync(CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        EndpointId primary = EndpointId.From("primary");
        EndpointId secondary = EndpointId.From("secondary");
        var pool = new EndpointPool<string>([
            new(primary, "worker-a"),
            new(secondary, "worker-b"),
        ]);
        IEndpointPool<string> management = pool;
        ILoadBalancer<string> roundRobin = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        ILoadBalancer<string> leastBusy = new LoadBalancer<string>(pool, new LeastInFlightPolicy<string>());

        using(var held = Acquire(roundRobin)) {
            Console.WriteLine($"Round robin reserved: {held.EndpointId}");
            using var next = Acquire(leastBusy);
            Console.WriteLine($"Least in-flight while {held.EndpointId} is busy: {next.EndpointId}");
            if(held.EndpointId != primary || next.EndpointId != secondary)
                throw new InvalidOperationException("The selectors did not share lease accounting.");
        }

        management.SetEnabled(secondary, false);
        using(var last = Acquire(roundRobin)) {
            Console.WriteLine($"After disabling {secondary}: {last.EndpointId}");
            if(last.EndpointId != primary)
                throw new InvalidOperationException("A disabled endpoint was selected.");
        }
        Console.WriteLine($"Active leases after disposal: {management.Endpoints.Sum(endpoint => endpoint.InFlight)}");
        return Task.CompletedTask;
    }

    private static ILoadBalancerLease<string> Acquire(ILoadBalancer<string> selector) =>
        selector.TryAcquire(default, out var lease) ? lease :
            throw new InvalidOperationException("The scenario expected one eligible backend.");
}
