namespace Wiaoj.DistributedCounter.Tests.Contracts;

internal static class ConditionalCounterContract {
    private const int Clients = 16;
    private const long Ceiling = 4;
    private const int MaxAttempts = 5;

    public static async Task VerifyAsync(IDistributedCounter atomic, IDistributedCounter cas, IDistributedCounter intake,
        CancellationToken ct) {
        using var start = new SemaphoreSlim(0, Clients);
        Task<CounterLimitResult>[] increments = Enumerable.Range(0, Clients).Select(async _ => {
            await start.WaitAsync(ct);
            return await atomic.TryIncrementAsync(1, Ceiling, CounterExpiry.Infinite, ct);
        }).ToArray();
        start.Release(Clients);

        CounterLimitResult[] limitResults = await Task.WhenAll(increments);
        Assert.Equal(Ceiling, limitResults.LongCount(result => result.IsAllowed));
        Assert.All(limitResults.Where(result => !result.IsAllowed), result => Assert.Equal(Ceiling, result.CurrentValue));
        Assert.Equal(Ceiling, (await atomic.GetValueAsync(ct)).Value);

        // Hold each worker after its initial read so all sixteen really compete against zero.
        var firstReads = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int readers = 0;
        Task<(int Reads, int Exchanges, bool Applied)>[] loops = Enumerable.Range(0, Clients).Select(async _ => {
            int exchanges = 0;
            for(int reads = 1; reads <= MaxAttempts; reads++) {
                long current = (await cas.GetValueAsync(ct)).Value;
                if(reads == 1) {
                    if(Interlocked.Increment(ref readers) == Clients) firstReads.TrySetResult();
                    await firstReads.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
                    Assert.Equal(0L, current);
                }
                if(current >= Ceiling) return (reads, exchanges, false);
                exchanges++;
                if(await cas.TryCompareExchangeAsync(new CounterValue(current), new CounterValue(checked(current + 1)),
                        CounterExpiry.Infinite, ct)) return (reads, exchanges, true);
            }
            throw new InvalidOperationException("CAS exhausted the closed-wave attempt budget.");
        }).ToArray();

        var casResults = await Task.WhenAll(loops);
        Assert.Equal(Ceiling, casResults.LongCount(result => result.Applied));
        Assert.Equal(Ceiling, (await cas.GetValueAsync(ct)).Value);
        Assert.All(casResults, result => {
            Assert.InRange(result.Reads, 1, MaxAttempts);
            Assert.InRange(result.Exchanges, 1, result.Reads);
        });
        Assert.True(casResults.Sum(result => result.Reads + result.Exchanges) >= Clients * 2);

        // Closing an empty intake is an exact-state transition, rather than an upper bound on a sum.
        // Initialize zero explicitly: the witness does not depend on telling absence apart from zero.
        const long Closed = -1;
        await intake.SetAsync(0, CounterExpiry.Infinite, ct);
        Task<bool>[] closes = Enumerable.Range(0, Clients).Select(async _ => {
            await start.WaitAsync(ct);
            return await intake.TryCompareExchangeAsync(new CounterValue(0), new CounterValue(Closed), CounterExpiry.Infinite, ct);
        }).ToArray();
        start.Release(Clients);
        Assert.Single((await Task.WhenAll(closes)).Where(applied => applied));
        Assert.Equal(Closed, (await intake.GetValueAsync(ct)).Value);
    }
}
