using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.Primitives;

internal static class SlowStartDemo {
    internal static async Task RunAsync(CancellationToken cancellationToken) {
        var clock = new DemoClock();
        TimeSpan duration = TimeSpan.FromSeconds(10);
        EndpointDefinition<string> established = new(EndpointId.From("established"), "worker-a");
        EndpointDefinition<string> newcomer = new(EndpointId.From("newcomer"), "worker-b");
        var services = new ServiceCollection();
        services.AddLoadBalancing(builder => {
            builder.AddKeyedPool("ramped", [established], _ => new SmoothWeightedRoundRobinPolicy<string>(),
                configure: options => options.Pool = new() { TimeProvider = clock, SlowStart = new(duration, initialWeight: Percentage.FromInt(25)) });
            builder.AddKeyedPool("unchanged", [established], _ => new SmoothWeightedRoundRobinPolicy<string>());
        });

        await using var provider = services.BuildServiceProvider();
        var rampedPool = provider.GetRequiredKeyedService<IEndpointPool<string>>("ramped");
        var rampedSelector = provider.GetRequiredKeyedService<ILoadBalancer<string>>("ramped");
        var unchangedPool = provider.GetRequiredKeyedService<IEndpointPool<string>>("unchanged");
        var unchangedSelector = provider.GetRequiredKeyedService<ILoadBalancer<string>>("unchanged");

        clock.Advance(duration); // Finish the original backend's initial warm-up.
        rampedPool.UpdateEndpoints([established, newcomer]);
        unchangedPool.UpdateEndpoints([established, newcomer]);

        const int requests = 120;
        int baseline = CountSelections(unchangedSelector, newcomer.Id, requests, cancellationToken);
        int start = CountSelections(rampedSelector, newcomer.Id, requests, cancellationToken);
        clock.Advance(duration / 2);
        int midpoint = CountSelections(rampedSelector, newcomer.Id, requests, cancellationToken);
        clock.Advance(duration / 2);
        int full = CountSelections(rampedSelector, newcomer.Id, requests, cancellationToken);

        if(baseline != 60 || start != 24 || midpoint is < 45 or > 47 || full is < 59 or > 61)
            throw new InvalidOperationException("The keyed selectors did not exhibit the expected independent schedules.");

        Console.WriteLine($"Newcomer selections out of {requests}: default {baseline}; slow start {start} → {midpoint} → {full}.");
    }

    private static int CountSelections(ILoadBalancer<string> selector, EndpointId id, int requests, CancellationToken token) {
        int matches = 0;
        for(int i = 0; i < requests; i++) {
            token.ThrowIfCancellationRequested();
            if(!selector.TryAcquire(default, out var lease))
                throw new InvalidOperationException("The scenario expected an eligible backend.");
            using(lease) {
                if(lease.EndpointId == id)
                    matches++;
            }
        }
        return matches;
    }

    private sealed class DemoClock : TimeProvider {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan amount) => _ticks += amount.Ticks;
    }
}
