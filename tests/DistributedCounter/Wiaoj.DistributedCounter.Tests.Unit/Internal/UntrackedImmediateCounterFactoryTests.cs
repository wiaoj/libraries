using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter.Internal;
using Wiaoj.DistributedCounter.Internal.Memory;

namespace Wiaoj.DistributedCounter.Tests.Unit.Internal;

public sealed class UntrackedImmediateCounterFactoryTests {
    [Fact]
    public async Task FiftyConcurrentReacquisitionsDoNotRetainHandlesOrResetLiveBalances() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new();
        InMemoryCounterStorage storage = new(clock);
        DefaultCounterKeyBuilder keys = new();
        var options = Options.Create(new DistributedCounterOptions());
        options.Value.AddCounter("window", CounterStrategy.Immediate);
        options.Value.AddCounter("fixed", CounterStrategy.Immediate);
        DistributedCounterFactory factory = new(storage, keys, options);
        IUntrackedImmediateCounterFactory untracked = factory;
        IBufferedCounterSource tracking = factory;
        CounterExpiry ttl = CounterExpiry.FromMinutes(5);
        IDistributedCounter fixedCounter = factory.Create("fixed");
        await fixedCounter.IncrementAsync(1, CounterExpiry.Infinite, ct);

        for(int round = 0; round < 50; round++) {
            int scopedKey = round;
            var handles = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () => {
                IDistributedCounter handle = untracked.CreateUntrackedImmediate("window", scopedKey);
                await handle.IncrementAsync(1, ttl, ct);
                return handle;
            }, ct)));
            Assert.NotSame(handles[0], handles[1]);
            IDistributedCounter reacquired = untracked.CreateUntrackedImmediate("window", scopedKey);
            Assert.Equal(4, (await reacquired.GetValueAsync(ct)).Value);
            Assert.Equal(ttl.Value, await storage.GetTtlAsync(reacquired.Key, ct));
            Assert.Single(tracking.GetAllTrackedCounters());
            Assert.Same(fixedCounter, factory.Create("fixed"));
        }

        IDistributedCounter last = untracked.CreateUntrackedImmediate("window", 49);
        await new DistributedCounterService(storage, keys, factory, options).ResetAllAsync(ct);
        Assert.Empty(tracking.GetAllTrackedCounters());
        Assert.Equal(0, (await fixedCounter.GetValueAsync(ct)).Value);
        Assert.Equal(4, (await last.GetValueAsync(ct)).Value);
        await last.ResetAsync(ct);
        Assert.Equal(0, (await last.GetValueAsync(ct)).Value);
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(0, (await untracked.CreateUntrackedImmediate("window", 0).GetValueAsync(ct)).Value);
    }

    [Fact]
    public void BufferedRegistrationCannotCreateAnUntrackedHandle() {
        var options = Options.Create(new DistributedCounterOptions());
        DistributedCounterFactory factory = new(new InMemoryCounterStorage(), new DefaultCounterKeyBuilder(), options);
        Assert.Throws<InvalidOperationException>(() => factory.CreateUntrackedImmediate("buffered", 1));
        Assert.Empty(((IBufferedCounterSource)factory).GetAllTrackedCounters());
    }
}
