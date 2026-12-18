using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Reflection.Emit;
using Wiaoj.DistributedCounter;
using Wiaoj.DistributedCounter.Testing;

namespace Wiaoj.RateLimiting.Tests.Unit;

[Trait("Category", "Unit")]
[Trait("Component", "RateLimiting")]
public sealed class RequestPolicyReviewTests {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static ServiceProvider Build(ICounterStorage storage, Action<IRateLimitingBuilder> configure) {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        var rate = services.AddWiaojRateLimiting();
        rate.ConfigureCounters(c => c.Services.AddSingleton(storage));
        configure(rate);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private static MeterListener Listen(string policy, List<string> events) {
        MeterListener listener = new();
        listener.InstrumentPublished = (instrument, source) => {
            if(instrument.Meter.Name == "Wiaoj.RateLimiting") source.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) => {
            string? name = null, algorithm = null, failure = null;
            foreach(var tag in tags) {
                if(tag.Key == "rate_limit.policy") name = tag.Value as string;
                if(tag.Key == "rate_limit.algorithm") algorithm = tag.Value as string;
                if(tag.Key == "rate_limit.failure") failure = tag.Value as string;
            }
            if(name == policy) events.Add($"{instrument.Name}/{algorithm ?? failure}");
        });
        listener.Start();
        return listener;
    }

    [Fact]
    public async Task InlineWindows_ReportRequestPolicyAndKeepCounterIdentityPrivate() {
        const string name = "review-inline";
        FakeCounterStorage storage = new(new FakeTimeProvider());
        using var provider = Build(storage, rate => rate.AddKeyedPolicy<string>(name, root => {
            root.UseFixedWindow(3, Minute);
            root.PartitionBy(x => x).UseSlidingWindow(2, Minute).When(_ => true, p => p.UseTokenBucket(1, Minute));
        }));
        List<string> events = [];
        using var listener = Listen(name, events);
        var result = await provider.GetRequiredKeyedService<IRequestLimiter<string>>(name).TryAcquireAsync("A", 1, Ct);
        Assert.True(result.TryGetValue(out IConcurrencyPermit? permit));
        permit.Dispose();
        foreach(string algorithm in new[] { "FixedWindow", "SlidingWindowWeighted", "TokenBucket" }) {
            Assert.Contains($"rate_limit.decisions/{algorithm}", events);
            Assert.Contains($"rate_limit.cost.consumed/{algorithm}", events);
        }
        Assert.All(storage.Snapshot.Keys, key => Assert.Contains("rq1_", key.ToString()));
    }

    [Theory]
    [InlineData("bucket")]
    [InlineData("cached")]
    [InlineData("fail-open")]
    public void UnsupportedFallback_RejectsEffectiveAlgorithmDuringResolution(string kind) {
        using var provider = Build(new FakeCounterStorage(), rate => {
            rate.AddNamedPolicy("inner", p => {
                if(kind == "bucket") p.UseTokenBucket(1, Minute);
                else if(kind == "cached") p.UseFixedWindow(1, Minute).WithNegativeCaching();
                else p.UseFixedWindow(1, Minute).WithFailOpen();
            });
            rate.AddKeyedPolicy<string>("test-outer", p => p.UseNamedPolicy("inner")
                .OnStoreFailure(StoreFailureBehavior.FailClosed, _ => true));
        });
        var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredKeyedService<IRequestLimiter<string>>("test-outer"));
        Assert.Contains("inner", error.Message);
        Assert.Contains("OnStoreFailure", error.Message);
    }

    [Theory]
    [InlineData(false, StoreFailureBehavior.FailOpen)]
    [InlineData(true, StoreFailureBehavior.FailOpen)]
    [InlineData(false, StoreFailureBehavior.FailClosed)]
    [InlineData(true, StoreFailureBehavior.FailClosed)]
    public async Task Gcra_ReadAndCompareExchangeFailures_AreClassifiedOnce(bool cas, StoreFailureBehavior behavior) {
        string name = $"review-gcra-{cas}-{behavior}";
        FaultStorage storage = new(cas ? "cas" : "read", new TimeoutException());
        using var provider = Build(storage, rate => {
            rate.AddNamedPolicy("gcra", p => p.UseGcra(1, Minute));
            rate.AddKeyedPolicy<string>(name, p => p.MaxConcurrency(1).UseNamedPolicy("gcra")
                .OnStoreFailure(behavior, ex => ex is TimeoutException));
        });
        List<string> events = [];
        using var listener = Listen(name, events);
        var limiter = provider.GetRequiredKeyedService<IRequestLimiter<string>>(name);
        var result = await limiter.TryAcquireAsync("A", 1, Ct);
        if(behavior == StoreFailureBehavior.FailClosed) {
            Assert.True(result.TryGetValue(out RateLimitRejection refusal));
            Assert.Equal(RateLimitRejectionReason.StoreUnavailable, refusal.Reason);
            Assert.Equal(0, result.RejectedScope);
            Assert.Null(refusal.RetryAfter);
            Assert.Equal("rate_limit.store.fail_closed/classified_failure", Assert.Single(events));
        }
        else {
            Assert.True(result.TryGetValue(out IConcurrencyPermit? permit));
            permit.Dispose();
            Assert.Equal("rate_limit.store.fail_open/classified_failure", Assert.Single(events));
        }
        Assert.Equal(1, storage.Reads);
        Assert.Equal(cas ? 1 : 0, storage.Writes);
    }

    [Theory]
    [InlineData("fixed")]
    [InlineData("sliding")]
    [InlineData("read")]
    [InlineData("cas")]
    public async Task DirectStoreFallback_NeverInterceptsOutOfMemory(string operation) {
        OutOfMemoryException fault = new("synthetic failure");
        using var provider = Build(new FaultStorage(operation, fault), rate => {
            rate.AddNamedPolicy("test", p => {
                if(operation == "fixed") p.UseFixedWindow(1, Minute);
                else if(operation == "sliding") p.UseSlidingWindow(1, Minute);
                else p.UseGcra(1, Minute);
            });
        });
        var algorithm = Assert.IsAssignableFrom<IStoreBackedRateLimitAlgorithm>(provider.GetRequiredService<IRateLimiter>().GetPolicy("test"));
        int calls = 0;
        Assert.Same(fault, await Assert.ThrowsAsync<OutOfMemoryException>(() =>
            algorithm.TryAcquireWithStoreFallbackAsync("key", 1, _ => { calls++; return RateLimitDecision.Allowed(); }, Ct).AsTask()));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void RejectionEquality_IncludesScope() {
        RateLimitRejection reason = new(RateLimitRejectionReason.QuotaExceeded);
        ConcurrencyAcquisition first = new(reason, 1);
        ConcurrencyAcquisition same = new(reason, 1);
        Assert.Equal(first, same);
        Assert.Equal(first.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(first, new ConcurrencyAcquisition(reason, 2));
        Assert.NotEqual(first, new ConcurrencyAcquisition(reason));
    }

    [Fact]
    public async Task GenericArgumentAssembly_IsPartOfDefaultIdentity() {
        static Type Payload(string assembly) => AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(assembly), AssemblyBuilderAccess.Run)
            .DefineDynamicModule("main").DefineType("Same.Payload", TypeAttributes.Public).CreateType()!;
        var storage = new FakeCounterStorage();
        var method = typeof(RequestPolicyReviewTests).GetMethod(nameof(AcquireGeneric), BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach(string assembly in new[] { "Left", "Right" }) {
            var acquire = method.MakeGenericMethod(Payload(assembly)).CreateDelegate<Func<ICounterStorage, Task>>();
            await acquire(storage);
        }
        Assert.Equal(2, storage.Snapshot.Count);
    }

    private static async Task AcquireGeneric<T>(ICounterStorage storage) {
        using var provider = Build(storage, rate => rate.AddPolicy<List<T>>(p => p.UseFixedWindow(1, Minute)));
        var result = await provider.GetRequiredService<IRequestLimiter<List<T>>>().TryAcquireAsync([], 1, Ct);
        Assert.True(result.TryGetValue(out IConcurrencyPermit? permit));
        permit.Dispose();
    }

    [Fact]
    public async Task ImmediateCounter_OnlyPlainIncrementPublishesIncrementEvents() {
        const string name = "review-immediate";
        DistributedCounterTestContext context = new(new FakeTimeProvider(), options => options.AddImmediateCounter(name));
        var counter = context.Factory.Create(name);
        Assert.Equal(CounterStrategy.Immediate, counter.Strategy);
        int callbacks = 0;
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, source) => {
            if(instrument.Meter.Name == "Wiaoj.DistributedCounter" && instrument.Name == "distributed_counter.increments")
                source.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) => {
            foreach(var tag in tags) {
                if(tag.Key == "name" && tag.Value is string key && key.Contains(name, StringComparison.Ordinal)) {
                    callbacks++;
                    throw new TimeoutException("synchronous listener");
                }
            }
        });
        listener.Start();
        Assert.True((await counter.TryIncrementAsync(1, 2, CounterExpiry.Infinite, Ct)).IsAllowed);
        var value = await counter.GetValueAsync(Ct);
        Assert.Equal(1, value.Value);
        Assert.True(await counter.TryCompareExchangeAsync(value, new CounterValue(2), CounterExpiry.Infinite, Ct));
        Assert.Equal(0, callbacks);
        Assert.Equal(3, (await counter.IncrementAsync(1, CounterExpiry.Infinite, Ct)).Value);
        Assert.Equal(1, callbacks);
    }

    private sealed class FaultStorage(string operation, Exception fault) : ICounterStorage {
        public int Reads { get; private set; }
        public int Writes { get; private set; }
        public ValueTask<CounterValue> GetAsync(CounterKey key, CancellationToken cancellationToken) {
            Reads++;
            return operation == "read" ? ValueTask.FromException<CounterValue>(fault) : new(CounterValue.Zero);
        }
        public ValueTask<bool> TryCompareExchangeAsync(CounterKey key, CounterValue expectedValue, CounterValue newValue,
            CounterExpiry expiry, CancellationToken cancellationToken) {
            Writes++;
            throw fault;
        }
        public ValueTask<CounterValue> AtomicIncrementAsync(CounterKey key, long amount, CounterExpiry expiry, CancellationToken cancellationToken) => throw fault;
        public ValueTask<CounterLimitResult> TryIncrementAsync(CounterKey key, long amount, long limit, CounterExpiry expiry, CancellationToken cancellationToken) => throw fault;
        public ValueTask DeleteAsync(CounterKey key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask SetAsync(CounterKey key, CounterValue value, CounterExpiry expiry, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<CounterLimitResult> TryDecrementAsync(CounterKey key, long amount, long minLimit, CounterExpiry expiry, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<TimeSpan?> GetTtlAsync(CounterKey key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<IDictionary<CounterKey, CounterValue>> GetManyAsync(IEnumerable<CounterKey> keys, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask GetManyAsync(ReadOnlyMemory<CounterKey> keys, Memory<CounterValue> destination, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask BatchIncrementAsync(ReadOnlyMemory<CounterUpdate> updates, Memory<long> resultDestination, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
