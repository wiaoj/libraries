using Microsoft.Extensions.DependencyInjection;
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
    public async Task StorageOverridesRejectUntrackedAcquisitionWithoutResolvingProviders() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var options = Options.Create(new DistributedCounterOptions());
        int customResolutions = 0, keyedResolutions = 0;
        ServiceCollection services = new();
        services.AddKeyedTransient<ICounterStorage>("keyed", (_, _) => {
            keyedResolutions++;
            return new InMemoryCounterStorage();
        });
        await using ServiceProvider provider = services.BuildServiceProvider();
        options.Value.AddImmediateCounter("custom", cfg => cfg.UseStorage(_ => {
            customResolutions++;
            return new InMemoryCounterStorage();
        }));
        options.Value.AddImmediateCounter("keyed", cfg => cfg.UseKeyedStorage("keyed"));
        options.Value.AddImmediateCounter("typed", cfg => cfg.UseStorage<InMemoryCounterStorage>());
        InMemoryCounterStorage defaultStorage = new();
        DistributedCounterFactory factory = new(defaultStorage, new DefaultCounterKeyBuilder(), options, provider);

        foreach(string name in new[] { "custom", "keyed", "typed" })
            Assert.Throws<InvalidOperationException>(() => factory.CreateUntrackedImmediate(name, "key"));
        Assert.Equal(0, customResolutions);
        Assert.Equal(0, keyedResolutions);
        Assert.Empty(((IBufferedCounterSource)factory).GetAllTrackedCounters());

        foreach(string name in new[] { "custom", "keyed", "typed" }) {
            IDistributedCounter tracked = factory.Create(name, "key");
            await tracked.IncrementAsync(2, CounterExpiry.Infinite, ct);
            Assert.Equal(2, (await tracked.GetValueAsync(ct)).Value);
            Assert.Equal(0, (await defaultStorage.GetAsync(tracked.Key, ct)).Value);
        }
        Assert.Equal(1, customResolutions);
        Assert.Equal(1, keyedResolutions);
    }

    [Fact]
    public void BufferedRegistrationCannotCreateAnUntrackedHandle() {
        var options = Options.Create(new DistributedCounterOptions());
        DistributedCounterFactory factory = new(new InMemoryCounterStorage(), new DefaultCounterKeyBuilder(), options);
        Assert.Throws<InvalidOperationException>(() => factory.CreateUntrackedImmediate("buffered", 1));
        Assert.Empty(((IBufferedCounterSource)factory).GetAllTrackedCounters());
    }
}
