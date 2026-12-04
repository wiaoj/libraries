using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Policies;

internal static class CoalescingDemo {
    internal static async Task RunAsync(CancellationToken cancellationToken) {
        var pool = new EndpointPool<string>([new(EndpointId.From("local"), "worker")]);
        ILoadBalancer<string> selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        WorkKey firstKey = new("scope-a", 42);
        WorkKey otherKey = new("scope-b", 42);
        var first = new WorkGate();
        var other = new WorkGate();
        int calls = 0;

        await using var executor = new CoalescingExecutor<WorkKey, string, string>(
            selector,
            async (endpoint, key, ownerToken) => {
                WorkGate gate = key == firstKey ? first : other;
                Interlocked.Increment(ref calls);
                gate.Started.TrySetResult();
                await gate.Release.Task.WaitAsync(ownerToken);
                return $"{endpoint}:{key.Scope}/{key.Item}";
            },
            maxConcurrentKeys: 2,
            timeout: TimeSpan.FromMinutes(10));

        Task<CoalescingResult<string>> one = executor.ExecuteAsync(firstKey, cancellationToken);
        Task<CoalescingResult<string>> two = executor.ExecuteAsync(firstKey, cancellationToken);
        Task<CoalescingResult<string>> different = executor.ExecuteAsync(otherKey, cancellationToken);
        try {
            await Task.WhenAll(first.Started.Task, other.Started.Task).WaitAsync(cancellationToken);
            int active = pool.Endpoints.Single().InFlight;
            if(calls != 2 || active != 2)
                throw new InvalidOperationException("Three callers should share exactly two operations and leases.");
            Console.WriteLine($"Three callers, {calls} operations, {active} active leases.");

            other.Release.TrySetResult();
            var independent = await different;
            if(one.IsCompleted || two.IsCompleted)
                throw new InvalidOperationException("Releasing another key completed the pending key.");
            Console.WriteLine($"Distinct key completed first: {independent.Value}");

            first.Release.TrySetResult();
            var joined = await Task.WhenAll(one, two);
            if(joined[0].Value != joined[1].Value || pool.Endpoints.Single().InFlight != 0)
                throw new InvalidOperationException("The same-key waiters did not share a released result.");
            Console.WriteLine($"Same-key callers both received: {joined[0].Value}");
            Console.WriteLine("Active leases after completion: 0");
        } finally {
            // Never leave a demonstration barrier blocked during executor disposal.
            first.Release.TrySetResult();
            other.Release.TrySetResult();
        }
    }

    // Include authorization and other result-changing inputs in real operation keys.
    private readonly record struct WorkKey(string Scope, int Item);

    private sealed class WorkGate {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
