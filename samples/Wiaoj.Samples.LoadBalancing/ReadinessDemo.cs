using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.HealthChecks;
using Wiaoj.LoadBalancing.Policies;

internal static class ReadinessDemo {
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    internal static async Task RunAsync(CancellationToken cancellationToken) {
        var clock = new FirstRoundClock();
        var pool = new EndpointPool<string>([new(EndpointId.From("local"), "worker")],
            new EndpointPoolOptions { RequireActiveReadiness = true, TimeProvider = clock });
        var selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        AssertUnready(selector);
        Console.WriteLine("Before the monitor: unready");

        var monitor = new EndpointReadinessMonitor<string>(pool,
            static (_, _) => ValueTask.FromResult(true), Interval, TimeSpan.FromMinutes(1));
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task run = monitor.RunAsync(stop.Token);
        try {
            // The interval is scheduled after the fake probe result has been applied.
            await clock.RoundFinished.Task.WaitAsync(cancellationToken);
            if(!selector.TryAcquire(default, out var lease))
                throw new InvalidOperationException("The fake probe did not mark the backend ready.");
            using(lease)
                Console.WriteLine($"After the fake probe: selected {lease.EndpointId}");
        } finally {
            stop.Cancel();
            try {
                await run;
            } catch(OperationCanceledException) when(stop.IsCancellationRequested) {
                // Expected when the caller stops RunAsync.
            }
        }

        AssertUnready(selector);
        Console.WriteLine("After monitor shutdown: unready");
    }

    private static void AssertUnready(LoadBalancer<string> selector) {
        if(selector.TryAcquire(default, out var unexpected, out var decision)) {
            unexpected.Dispose();
            throw new InvalidOperationException("A backend requiring readiness was admitted.");
        }
        if(decision.Unready != 1)
            throw new InvalidOperationException("The scenario expected one unready backend.");
    }

    // For this demo, scheduling the monitor's next poll signals the first round has applied; this is not a clock API contract.
    private sealed class FirstRoundClock : TimeProvider {
        internal TaskCompletionSource RoundFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            ITimer timer = base.CreateTimer(callback, state, dueTime, period);
            if(dueTime == Interval)
                RoundFinished.TrySetResult();
            return timer;
        }
    }
}
