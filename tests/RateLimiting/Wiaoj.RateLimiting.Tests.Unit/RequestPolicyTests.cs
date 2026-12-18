using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using System.Diagnostics.Metrics;
using Wiaoj.DistributedCounter;
using Wiaoj.DistributedCounter.Testing;

namespace Wiaoj.RateLimiting.Tests.Unit;

[Trait("Category", "Unit")]
[Trait("Component", "RateLimiting")]
[Trait("Feature", "RequestPolicy")]
public sealed class RequestPolicyTests {
    private sealed record Upload(string Tenant, int User = 1, bool Extra = false);
    private sealed record Limits(int Capacity);
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IRequestLimiter<Upload> Resolve(IServiceProvider provider, string name = "uploads") =>
        provider.GetRequiredKeyedService<IRequestLimiter<Upload>>(name);

    private static IConcurrencyPermit Grant(ConcurrencyAcquisition result) {
        Assert.Null(result.RejectedScope);
        return result is IConcurrencyPermit permit ? permit : throw new InvalidOperationException("Expected admission.");
    }

    private static void Refused(ConcurrencyAcquisition result, int scope, RateLimitRejectionReason reason, TimeSpan? retry = null) {
        Assert.False(result.TryGetValue(out IConcurrencyPermit? _));
        Assert.True(result.TryGetValue(out RateLimitRejection rejection));
        Assert.Equal(scope, result.RejectedScope);
        Assert.Equal(reason, rejection.Reason);
        Assert.Equal(retry, rejection.RetryAfter);
    }

    private sealed class Probe(Func<string, int, CancellationToken, ValueTask<RateLimitDecision>> acquire) : IRateLimitAlgorithm {
        public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) =>
            acquire(key, cost, cancellationToken);
    }

    private sealed class StoreProbe(Func<string, int, CancellationToken, ValueTask<RateLimitDecision>> operation)
        : IStoreBackedRateLimitAlgorithm {
        public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) =>
            operation(key, cost, cancellationToken);

        public async ValueTask<RateLimitDecision> TryAcquireWithStoreFallbackAsync(string key, int cost,
            Func<Exception, RateLimitDecision?>? onStoreFailure, CancellationToken cancellationToken = default) {
            try {
                return await operation(key, cost, cancellationToken);
            }
            catch(Exception error) {
                if(onStoreFailure?.Invoke(error) is { } fallback) return fallback;
                throw;
            }
        }
    }

    private static ServiceProvider Build(FakeTimeProvider clock, Action<IRateLimitingBuilder> configure) {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddWiaojRateLimiting(configure);
        return services.BuildServiceProvider(validateScopes: true);
    }

    [Fact]
    public async Task RealAlgorithms_ReserveBeforeDebit_AndDisposalDoesNotRefundTime() {
        FakeTimeProvider clock = new();
        FakeCounterStorage storage = new(clock);
        using var provider = Build(clock, rate => {
            rate.ConfigureCounters(c => c.Services.AddSingleton<ICounterStorage>(storage));
            rate.AddNamedPolicy("total", p => p.UseFixedWindow(4, Minute));
            rate.AddNamedPolicy("tenant", p => p.UseSlidingWindow(2, Minute));
            rate.AddKeyedPolicy<Upload>("uploads", root => {
                root.MaxConcurrency(2).UseNamedPolicy("total");
                root.PartitionBy(x => x.Tenant, t => {
                    t.UseNamedPolicy("tenant");
                    t.PartitionBy(x => x.User).MaxConcurrency(1).UseTokenBucket(1, Minute);
                });
            });
        });
        var limiter = Resolve(provider);
        var first = Grant(await limiter.TryAcquireAsync(new("A"), 1, Ct));
        Refused(await limiter.TryAcquireAsync(new("A"), 1, Ct), 2, RateLimitRejectionReason.ConcurrencyLimitReached);
        Assert.Equal(1, storage.TryIncrementCallCount);
        Assert.Equal(1, storage.AtomicIncrementCallCount);
        first.Dispose();
        first.Dispose();
        Refused(await limiter.TryAcquireAsync(new("A"), 1, Ct), 2, RateLimitRejectionReason.QuotaExceeded, Minute);
        Refused(await limiter.TryAcquireAsync(new("A", 2), 1, Ct), 1, RateLimitRejectionReason.QuotaExceeded, Minute);
        using var other = Grant(await limiter.TryAcquireAsync(new("B"), 1, Ct));
        Refused(await limiter.TryAcquireAsync(new("C"), 1, Ct), 0, RateLimitRejectionReason.QuotaExceeded, Minute);
        Assert.Equal(5, storage.TryIncrementCallCount);
        clock.Advance(Minute * 2);
        Assert.Equal(2, limiter.PruneIdle());
        using var recovered = Grant(await limiter.TryAcquireAsync(new("A"), 1, Ct));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task EveryFailurePosition_ReleasesAllSlotsAndNeverRepeatsADebit(int position) {
        foreach(string mode in new[] { "deny", "exception", "cancel", "returnAfterCancel" }) {
            FakeTimeProvider clock = new();
            using CancellationTokenSource cancel = new();
            List<int> calls = [];
            bool fail = true;
            using var provider = Build(clock, rate => {
                foreach(int index in Enumerable.Range(0, 3)) {
                    rate.AddNamedPolicy($"q{index}", p => p.UseAlgorithm(_ => new Probe(async (_, cost, token) => {
                        await Task.Yield();
                        calls.Add(index);
                        Assert.Equal(3, cost);
                        if(!fail || index != position) return RateLimitDecision.Allowed();
                        if(mode == "deny") return RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, Minute, 1);
                        if(mode == "exception") throw new TimeoutException("Response lost after possible debit.");
                        cancel.Cancel();
                        if(mode == "cancel") token.ThrowIfCancellationRequested();
                        return RateLimitDecision.Allowed();
                    })));
                }
                rate.AddKeyedPolicy<Upload>("uploads", root => {
                    root.MaxConcurrency(1).UseNamedPolicy("q0");
                    var tenant = root.PartitionBy(x => x.Tenant).MaxConcurrency(1, 1).UseNamedPolicy("q1");
                    tenant.PartitionBy(x => x.User).MaxConcurrency(1, 1).UseNamedPolicy("q2");
                });
            });
            var limiter = Resolve(provider);
            Task<ConcurrencyAcquisition> Attempt() => limiter.TryAcquireAsync(new("A"), 3, cancel.Token).AsTask();
            if(mode == "deny") Refused(await Attempt(), position, RateLimitRejectionReason.QuotaExceeded, Minute);
            else if(mode == "exception") await Assert.ThrowsAsync<TimeoutException>(Attempt);
            else await Assert.ThrowsAnyAsync<OperationCanceledException>(Attempt);
            Assert.Equal(Enumerable.Range(0, position + 1), calls);
            fail = false;
            calls.Clear();
            using var held = Grant(await limiter.TryAcquireAsync(new("B"), 3, Ct));
            Refused(await limiter.TryAcquireAsync(new("C"), 3, Ct), 0, RateLimitRejectionReason.ConcurrencyLimitReached);
            Assert.Equal(new[] { 0, 1, 2 }, calls);
        }
    }

    [Theory]
    [InlineData(StoreFailureBehavior.Propagate)]
    [InlineData(StoreFailureBehavior.FailClosed)]
    [InlineData(StoreFailureBehavior.FailOpen)]
    public async Task ClassifiedFailures_RespectPolicyWithoutMaskingCancellationOrConfirmedDenials(StoreFailureBehavior behavior) {
        int calls = 0;
        Exception? error = new TimeoutException();
        using var provider = Build(new(), rate => {
            rate.AddNamedPolicy("store", p => p.UseAlgorithm(_ => new StoreProbe((_, _, _) => {
                calls++;
                if(error is not null) throw error;
                return ValueTask.FromResult(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, Minute));
            })));
            rate.AddKeyedPolicy<Upload>("uploads", p => p.MaxConcurrency(1).UseNamedPolicy("store")
                .OnStoreFailure(behavior, ex => ex is TimeoutException or OperationCanceledException)
                .PartitionBy(x => x.Tenant).UseTokenBucket(1, Minute));
        });
        var limiter = Resolve(provider);
        Task<ConcurrencyAcquisition> Attempt() => limiter.TryAcquireAsync(new("a"), 1, Ct).AsTask();
        if(behavior == StoreFailureBehavior.FailOpen) {
            Grant(await Attempt()).Dispose();
            Refused(await Attempt(), 1, RateLimitRejectionReason.QuotaExceeded, Minute);
        }
        else if(behavior == StoreFailureBehavior.FailClosed) {
            Refused(await Attempt(), 0, RateLimitRejectionReason.StoreUnavailable);
        }
        else await Assert.ThrowsAsync<TimeoutException>(Attempt);
        Assert.Equal(behavior == StoreFailureBehavior.FailOpen ? 2 : 1, calls);
        error = new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(Attempt);
        error = new FormatException();
        await Assert.ThrowsAsync<FormatException>(Attempt);
        error = null;
        Refused(await Attempt(), 0, RateLimitRejectionReason.QuotaExceeded, Minute);
    }

    [Theory]
    [InlineData(StoreFailureBehavior.FailOpen)]
    [InlineData(StoreFailureBehavior.FailClosed)]
    public async Task DeniedDecisionListenerFailure_NeverInvokesStoreFallback(StoreFailureBehavior behavior) {
        string name = $"denied-listener-{behavior}";
        using var provider = Build(new(), rate => {
            rate.ConfigureCounters(c => c.UseInMemory());
            rate.AddNamedPolicy(name, p => p.UseFixedWindow(1, Minute));
            rate.AddKeyedPolicy<Upload>("uploads", p => p.MaxConcurrency(1).UseNamedPolicy(name)
                .OnStoreFailure(behavior, ex => ex is TimeoutException));
        });
        var limiter = Resolve(provider);
        Task<ConcurrencyAcquisition> Attempt() => limiter.TryAcquireAsync(new("A"), 1, Ct).AsTask();
        Grant(await Attempt()).Dispose();
        TimeoutException diagnostic = new("listener");
        using(var listener = new MeterListener()) {
            listener.InstrumentPublished = (instrument, l) => {
                if(instrument.Meter.Name == "Wiaoj.RateLimiting" && instrument.Name == "rate_limit.decisions")
                    l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((_, _, tags, _) => {
                bool target = false, denied = false;
                foreach(var tag in tags) {
                    target |= tag.Key == "rate_limit.policy" && name.Equals(tag.Value);
                    denied |= tag.Key == "rate_limit.decision" && tag.Value is "denied";
                }
                if(target && denied) throw diagnostic;
            });
            listener.Start();
            Assert.Same(diagnostic, await Assert.ThrowsAsync<TimeoutException>(Attempt));
        }
        Refused(await Attempt(), 0, RateLimitRejectionReason.QuotaExceeded, Minute);
    }

    [Fact]
    public async Task ArbitraryAlgorithmTimeout_IsNotAStoreFailure() {
        TimeoutException application = new("application");
        using var provider = Build(new(), rate => {
            rate.AddNamedPolicy("custom", p => p.UseAlgorithm(_ => new Probe((_, _, _) => throw application)));
            rate.AddKeyedPolicy<Upload>("uploads", p => p.MaxConcurrency(1).UseNamedPolicy("custom"));
            rate.AddKeyedPolicy<Upload>("unsupported", p => p.MaxConcurrency(1).UseNamedPolicy("custom")
                .OnStoreFailure(StoreFailureBehavior.FailOpen, _ => true));
        });
        Assert.Throws<InvalidOperationException>(() => Resolve(provider, "unsupported"));
        var limiter = Resolve(provider);
        for(int i = 0; i < 2; i++)
            Assert.Same(application, await Assert.ThrowsAsync<TimeoutException>(() => limiter.TryAcquireAsync(new("A"), 1, Ct).AsTask()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReentrantDuplicate_DoesNotLeavePartialRegistration(bool sameType) {
        using var provider = Build(new(), rate => {
            Assert.Throws<InvalidOperationException>(() => rate.AddKeyedPolicy<Upload>("uploads", outer => {
                if(sameType) rate.AddKeyedPolicy<Upload>("uploads").MaxConcurrency(1).UseNamedPolicy("q");
                else rate.AddKeyedPolicy<int>("uploads", inner => inner.MaxConcurrency(1).UseNamedPolicy("q"));
                outer.MaxConcurrency(1).UseNamedPolicy("q");
            }));
            rate.AddKeyedPolicy<Upload>("uploads", p => p.MaxConcurrency(1).UseTokenBucket(1, Minute));
        });
        Assert.NotNull(Resolve(provider));
        Assert.Null(provider.GetKeyedService<IRequestLimiter<int>>("uploads"));
    }

    [Fact]
    public async Task CounterListenerTimeout_CannotSkipSlidingWindowDebit() {
        FakeTimeProvider clock = new();
        FakeCounterStorage storage = new(clock);
        const string name = "sliding-listener";
        using var provider = Build(clock, rate => {
            rate.ConfigureCounters(c => c.Services.AddSingleton<ICounterStorage>(storage));
            rate.AddNamedPolicy(name, p => p.UseSlidingWindow(1, Minute));
            rate.AddKeyedPolicy<Upload>("uploads", p => p.MaxConcurrency(1).UseNamedPolicy(name)
                .OnStoreFailure(StoreFailureBehavior.FailOpen, _ => true));
        });
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, l) => {
            if(instrument.Meter.Name == "Wiaoj.DistributedCounter" && instrument.Name == "distributed_counter.increments")
                l.EnableMeasurementEvents(instrument);
        };
        int callbacks = 0;
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) => {
            foreach(var tag in tags) {
                if(tag.Key == "name" && tag.Value is string key && key.Contains(name, StringComparison.Ordinal)) {
                    callbacks++;
                    throw new TimeoutException("counter listener");
                }
            }
        });
        listener.Start();
        var limiter = Resolve(provider);
        Grant(await limiter.TryAcquireAsync(new("A"), 1, Ct)).Dispose();
        Assert.Equal(1, callbacks);
        Assert.Equal(1, storage.AtomicIncrementCallCount);
        Refused(await limiter.TryAcquireAsync(new("A"), 1, Ct), 0, RateLimitRejectionReason.QuotaExceeded, Minute);
    }

    [Fact]
    public async Task SlidingWindowStorageTimeout_UsesConfiguredFallback() {
        FakeTimeProvider clock = new();
        FakeCounterStorage storage = new(clock);
        storage.SimulateAtomicIncrementFailure(new TimeoutException());
        using var provider = Build(clock, rate => {
            rate.ConfigureCounters(c => c.Services.AddSingleton<ICounterStorage>(storage));
            rate.AddNamedPolicy("window", p => p.UseSlidingWindow(1, Minute));
            rate.AddKeyedPolicy<Upload>("uploads", p => p.MaxConcurrency(1).UseNamedPolicy("window")
                .OnStoreFailure(StoreFailureBehavior.FailClosed, ex => ex is TimeoutException));
        });
        Refused(await Resolve(provider).TryAcquireAsync(new("A"), 1, Ct), 0, RateLimitRejectionReason.StoreUnavailable);
    }

    [Fact]
    public async Task SnapshotAndDiagnostics_EvaluateOnceAndIsolatePoliciesAndSiblings() {
        int selected = 0, matched = 0;
        List<string> keys = [];
        using var provider = Build(new(), rate => {
            rate.AddNamedPolicy("probe", p => p.UseAlgorithm(_ => new Probe((key, _, _) => {
                keys.Add(key);
                return ValueTask.FromResult(RateLimitDecision.Allowed());
            })));
            foreach(string name in new[] { "mixed-metrics-one", "mixed-metrics-two" }) {
                rate.AddKeyedPolicy<Upload>(name, root => {
                    root.MaxConcurrency(1).UseNamedPolicy("probe");
                    root.When(x => { matched++; return x.Extra; }, p => p.UseNamedPolicy("probe"));
                    root.PartitionBy(x => { selected++; return x.Tenant; }).MaxConcurrency(1).UseTokenBucket(1, Minute);
                });
            }
        });
        using MeterListener listener = new() {
            InstrumentPublished = (instrument, l) => {
                if(instrument.Meter.Name == "Wiaoj.RateLimiting") l.EnableMeasurementEvents(instrument);
            }
        };
        int recorded = 0;
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => {
            if(instrument.Name != "rate_limit.cost.consumed") return;
            foreach(var tag in tags) {
                if(tag.Key == "rate_limit.policy" && tag.Value is "mixed-metrics-one" or "mixed-metrics-two") Interlocked.Increment(ref recorded);
            }
        });
        listener.Start();
        var limiter = Resolve(provider, "mixed-metrics-one");
        Upload request = new("secret-tenant", Extra: true);
        await Assert.ThrowsAsync<ArgumentException>(() => limiter.TryAcquireAsync(new(" "), 1, Ct).AsTask());
        Assert.Empty(keys);
        using var a = Grant(await limiter.TryAcquireAsync(request, 1, Ct));
        using var b = Grant(await Resolve(provider, "mixed-metrics-two").TryAcquireAsync(request, 1, Ct));
        Assert.Equal(4, keys.Distinct().Count());
        Assert.DoesNotContain(keys, key => key.Contains(request.Tenant, StringComparison.Ordinal));
        Assert.Equal(4, keys.Count);
        Assert.Equal((3, 3, 2), (selected, matched, recorded));
        a.Dispose();
        Refused(await limiter.TryAcquireAsync(request with { Extra = false }, 1, Ct), 2, RateLimitRejectionReason.QuotaExceeded, Minute);
        Assert.Equal(5, keys.Count);
        Assert.Equal(2, recorded);
    }

    [Fact]
    public async Task PendingProvider_HoldsLocalReservationUntilCompletion() {
        for(int round = 0; round < 50; round++) {
            TaskCompletionSource<RateLimitDecision> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            using var provider = Build(new(), rate => {
                rate.AddNamedPolicy("remote", p => p.UseAlgorithm(_ => new Probe((_, _, _) => {
                    Interlocked.Increment(ref calls);
                    return new(response.Task);
                })));
                rate.AddKeyedPolicy<Upload>("uploads").MaxConcurrency(1).UseNamedPolicy("remote");
            });
            var limiter = Resolve(provider);
            using CancellationTokenSource canceled = new();
            var pending = limiter.TryAcquireAsync(new("A"), 1, canceled.Token).AsTask();
            canceled.Cancel();
            var competing = limiter.TryAcquireAsync(new("B"), 1, Ct);
            Assert.True(competing.IsCompletedSuccessfully);
            Refused(await competing, 0, RateLimitRejectionReason.ConcurrencyLimitReached);
            Assert.Equal(1, calls);
            response.SetResult(RateLimitDecision.Allowed());
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            using var grant = Grant(await limiter.TryAcquireAsync(new("B"), 1, Ct));
            Assert.Equal(2, calls);
        }
    }

    [Fact]
    public async Task RegistrationRejectsInvalidTreesAndUsesSingletonSettingsOnce() {
        int calls = 0;
        using var provider = Build(new(), rate => {
            rate.Services.AddSingleton(new Limits(1));
            void Add(Action<IRequestPolicyBuilder<Upload>> configure) => rate.AddKeyedPolicy("uploads", configure);
            Assert.Throws<InvalidOperationException>(() => Add(p => p.UseFixedWindow(1, Minute).UseSlidingWindow(1, Minute)));
            Assert.Throws<ArgumentOutOfRangeException>(() => Add(p => p.UseSlidingWindow(0, Minute)));
            Assert.Throws<ArgumentOutOfRangeException>(() => Add(p => p.UseFixedWindow(1, TimeSpan.Zero)));
            Assert.Throws<InvalidOperationException>(() => Add(p => p.MaxConcurrency(1).UseNamedPolicy("a").UseTokenBucket(1, Minute)));
            Assert.Throws<InvalidOperationException>(() => Add(p => p.MaxConcurrency(1).UseTokenBucket(1, Minute)
                .OnStoreFailure(StoreFailureBehavior.FailOpen, _ => true)));
            rate.AddKeyedPolicy<Upload>("missing", p => p.MaxConcurrency(1).UseNamedPolicy("unknown"));
            rate.AddKeyedPolicy<Upload>("uploads", (sp, p) => {
                calls++;
                p.MaxConcurrency(sp.GetRequiredService<Limits>().Capacity).UseTokenBucket(2, Minute);
            });
            Assert.Throws<InvalidOperationException>(() => rate.AddKeyedPolicy<string>("uploads"));
        });
        Assert.Throws<KeyNotFoundException>(() => Resolve(provider, "missing"));
        Assert.Equal(0, calls);
        var limiter = Resolve(provider);
        Assert.Same(limiter, Resolve(provider));
        Assert.Equal(1, calls);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => limiter.TryAcquireAsync(new("A"), 0, Ct).AsTask());
        using var first = Grant(await limiter.TryAcquireAsync(new("A"), 2, Ct));
        Refused(await limiter.TryAcquireAsync(new("B"), 1, Ct), 0, RateLimitRejectionReason.ConcurrencyLimitReached);
    }

    [Fact]
    public async Task SharedStorageCombinesOnlyMatchingQuotaKeysWhilePermitsStayLocal() {
        FakeTimeProvider clock = new();
        FakeCounterStorage storage = new(clock);
        ServiceProvider Host() => Build(clock, rate => {
            rate.ConfigureCounters(c => c.Services.AddSingleton<ICounterStorage>(storage));
            rate.AddNamedPolicy("shared-window", p => p.UseFixedWindow(2, Minute));
            foreach(string policy in new[] { "uploads", "downloads" }) {
                rate.AddKeyedPolicy<Upload>(policy, p => p.MaxConcurrency(1).UseNamedPolicy("shared-window"));
            }
        });
        using var first = Host();
        using var second = Host();
        using var a = Grant(await Resolve(first).TryAcquireAsync(new("A"), 1, Ct));
        using var b = Grant(await Resolve(second).TryAcquireAsync(new("A"), 1, Ct));
        Refused(await Resolve(second).TryAcquireAsync(new("A"), 1, Ct), 0, RateLimitRejectionReason.ConcurrencyLimitReached);
        Assert.Equal(2, storage.TryIncrementCallCount);
        b.Dispose();
        Refused(await Resolve(second).TryAcquireAsync(new("A"), 1, Ct), 0, RateLimitRejectionReason.QuotaExceeded, Minute);
        using var independent = Grant(await Resolve(first, "downloads").TryAcquireAsync(new("A"), 1, Ct));
        Assert.Equal(2, storage.Snapshot.Count);
    }

    [Fact]
    public async Task ResponseLostAfterDebit_IsNeverRetriedOrRefundedAndRecoversAfterExpiry() {
        FakeTimeProvider clock = new();
        DistributedCounterTestContext counters = new(clock, options => options.AddImmediateCounter("strict"));
        FixedWindowRateLimiter window = new(counters.Factory, "strict", 1, Minute);
        bool loseResponse = true;
        using var provider = Build(clock, rate => {
            rate.AddNamedPolicy("strict", p => p.UseAlgorithm(_ => new StoreProbe(async (key, cost, ct) => {
                RateLimitDecision decision = await window.TryAcquireAsync(key, cost, ct);
                if(loseResponse) throw new TimeoutException();
                return decision;
            })));
            rate.AddKeyedPolicy<Upload>("uploads", p => p.MaxConcurrency(1).UseNamedPolicy("strict")
                .OnStoreFailure(StoreFailureBehavior.FailClosed, ex => ex is TimeoutException));
        });
        var limiter = Resolve(provider);
        Refused(await limiter.TryAcquireAsync(new("A"), 1, Ct), 0, RateLimitRejectionReason.StoreUnavailable);
        Assert.Equal(1, counters.Storage.TryIncrementCallCount);
        Assert.Equal(1, Assert.Single(counters.Storage.Snapshot).Value.Value);
        loseResponse = false;
        Refused(await limiter.TryAcquireAsync(new("A"), 1, Ct), 0, RateLimitRejectionReason.QuotaExceeded, Minute);
        clock.Advance(Minute + TimeSpan.FromTicks(1));
        using var next = Grant(await limiter.TryAcquireAsync(new("A"), 1, Ct));
        Assert.Equal(3, counters.Storage.TryIncrementCallCount);
    }

    [Fact]
    public async Task PartitionCapAndThrowingPredicateNeverChargeTheRoot() {
        int calls = 0;
        using var provider = Build(new(), rate => {
            rate.AddNamedPolicy("count", p => p.UseAlgorithm(_ => new Probe((_, _, _) => {
                calls++;
                return ValueTask.FromResult(RateLimitDecision.Allowed());
            })));
            rate.AddKeyedPolicy<Upload>("uploads", p => {
                p.UseNamedPolicy("count");
                p.PartitionBy(x => x.Tenant).MaxConcurrency(2, 1);
                p.When(x => x.Extra ? throw new FormatException() : false, child => child.MaxConcurrency(1));
            });
        });
        var limiter = Resolve(provider);
        await Assert.ThrowsAsync<FormatException>(() => limiter.TryAcquireAsync(new("A", Extra: true), 1, Ct).AsTask());
        using var held = Grant(await limiter.TryAcquireAsync(new("A"), 1, Ct));
        Refused(await limiter.TryAcquireAsync(new("B"), 1, Ct), 1, RateLimitRejectionReason.PartitionLimitReached);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task NestedLimits_EnforceRootTenantAndTenantUserTogether() {
        FakeTimeProvider clock = new();
        using var provider = Build(clock, rate => {
            rate.ConfigureCounters(c => c.UseInMemory());
            rate.AddNamedPolicy("total", p => p.UseFixedWindow(8, Minute));
            rate.AddNamedPolicy("tenant", p => p.UseSlidingWindow(2, Minute));
            rate.AddKeyedPolicy<Upload>("uploads", root => {
                root.MaxConcurrency(8).UseNamedPolicy("total");
                root.PartitionBy(x => x.Tenant, t => {
                    t.MaxConcurrency(2).UseNamedPolicy("tenant");
                    t.PartitionBy(x => x.User).MaxConcurrency(1).UseTokenBucket(1, Minute);
                });
            });
        });
        var limiter = Resolve(provider);
        for(int round = 0; round < 50; round++) {
            using var a1 = Grant(await limiter.TryAcquireAsync(new("A", 1), 1, Ct));
            Refused(await limiter.TryAcquireAsync(new("A", 1), 1, Ct), 2, RateLimitRejectionReason.ConcurrencyLimitReached);
            using var a2 = Grant(await limiter.TryAcquireAsync(new("A", 2), 1, Ct));
            Refused(await limiter.TryAcquireAsync(new("A", 3), 1, Ct), 1, RateLimitRejectionReason.ConcurrencyLimitReached);
            using var b1 = Grant(await limiter.TryAcquireAsync(new("B", 1), 1, Ct));
            using var b2 = Grant(await limiter.TryAcquireAsync(new("B", 2), 1, Ct));
            using var c1 = Grant(await limiter.TryAcquireAsync(new("C", 1), 1, Ct));
            using var c2 = Grant(await limiter.TryAcquireAsync(new("C", 2), 1, Ct));
            using var d1 = Grant(await limiter.TryAcquireAsync(new("D", 1), 1, Ct));
            using var d2 = Grant(await limiter.TryAcquireAsync(new("D", 2), 1, Ct));
            Refused(await limiter.TryAcquireAsync(new("E"), 1, Ct), 0, RateLimitRejectionReason.ConcurrencyLimitReached);
            clock.Advance(Minute * 3);
        }
    }

    [Fact]
    public async Task DefaultAndNamedRequestPolicies_CoexistWithNamedAlgorithmsAndStandaloneRegistrations() {
        using var provider = Build(new(), rate => {
            rate.AddNamedPolicy(nameof(Upload), p => p.UseTokenBucket(1, Minute));
            rate.AddPolicy<Upload>().UseTokenBucket(1, Minute);
            rate.AddKeyedPolicy<Upload>("slots", p => p.MaxConcurrency(1));
            rate.AddKeyedPolicy<Upload>("other", p => p.UseTokenBucket(1, Minute));
            rate.AddKeyedConcurrencyPolicy<Upload>("slots", p => p.MaxConcurrency(1));
            rate.AddKeyedPartitionedPolicy<Upload>("other", p => p.UseTokenBucket(1, Minute));
            Assert.Throws<InvalidOperationException>(() => rate.AddPolicy<Upload>());
            Assert.Throws<InvalidOperationException>(() => rate.AddKeyedPolicy<Upload>("empty", _ => { }));
        });
        var request = new Upload("A");
        var limiter = provider.GetRequiredService<IRequestLimiter<Upload>>();
        Grant(await limiter.TryAcquireAsync(request, 1, Ct)).Dispose();
        Refused(await limiter.TryAcquireAsync(request, 1, Ct), 0, RateLimitRejectionReason.QuotaExceeded, Minute);
        using var other = Grant(await Resolve(provider, "other").TryAcquireAsync(request, 1, Ct));
        var slots = Resolve(provider, "slots");
        var first = Grant(await slots.TryAcquireAsync(request, 1, Ct));
        Refused(await slots.TryAcquireAsync(request, 1, Ct), 0, RateLimitRejectionReason.ConcurrencyLimitReached);
        first.Dispose();
        using var second = Grant(await slots.TryAcquireAsync(request, 1, Ct));
        Assert.True((await provider.GetRequiredService<IRateLimiter>().GetPolicy(nameof(Upload)).TryAcquireAsync("a", 1, Ct)).IsAllowed);
        Assert.NotNull(provider.GetRequiredKeyedService<IConcurrencyLimiter<Upload>>("slots"));
        Assert.NotNull(provider.GetRequiredKeyedService<IPartitionedRateLimiter<Upload>>("other"));
    }

    [Fact]
    public async Task InlineWindows_ChargeSharedCountersAndKeepNestedPathsIndependent() {
        FakeTimeProvider clock = new();
        FakeCounterStorage storage = new(clock);
        ServiceProvider Host() => Build(clock, rate => {
            rate.ConfigureCounters(c => c.Services.AddSingleton<ICounterStorage>(storage));
            rate.AddKeyedPolicy<Upload>("uploads", root => {
                root.MaxConcurrency(1).UseFixedWindow(3, Minute);
                root.PartitionBy(x => x.Tenant).UseSlidingWindow(1, Minute);
            });
        });
        using var a = Host();
        using var b = Host();
        using var held = Grant(await Resolve(a).TryAcquireAsync(new("A"), 1, Ct));
        Refused(await Resolve(a).TryAcquireAsync(new("B"), 1, Ct), 0, RateLimitRejectionReason.ConcurrencyLimitReached);
        Refused(await Resolve(b).TryAcquireAsync(new("A"), 1, Ct), 1, RateLimitRejectionReason.QuotaExceeded, Minute);
        Grant(await Resolve(b).TryAcquireAsync(new("B"), 1, Ct)).Dispose();
        Refused(await Resolve(b).TryAcquireAsync(new("C"), 1, Ct), 0, RateLimitRejectionReason.QuotaExceeded, Minute);
        Assert.Equal(4, storage.TryIncrementCallCount);
    }

    [Fact]
    public async Task UnkeyedProviderPolicy_ResolvesOnceAndIsolatesCounterNames() {
        int calls = 0;
        using var provider = Build(new(), rate => {
            rate.ConfigureCounters(c => c.UseInMemory());
            rate.Services.AddSingleton(new Limits(1));
            rate.AddPolicy<Upload>((sp, root) => {
                calls++;
                root.UseFixedWindow(sp.GetRequiredService<Limits>().Capacity, Minute);
            });
            rate.AddPolicy<string>().UseFixedWindow(1, Minute);
            rate.AddKeyedPolicy<Upload>("uploads").UseFixedWindow(1, Minute);
        });
        Assert.Equal(0, calls);
        var limiter = provider.GetRequiredService<IRequestLimiter<Upload>>();
        Assert.Same(limiter, provider.GetRequiredService<IRequestLimiter<Upload>>());
        Assert.Equal(1, calls);
        Grant(await limiter.TryAcquireAsync(new("a"), 1, Ct)).Dispose();
        Refused(await limiter.TryAcquireAsync(new("a"), 1, Ct), 0, RateLimitRejectionReason.QuotaExceeded, Minute);
        Grant(await provider.GetRequiredService<IRequestLimiter<string>>().TryAcquireAsync("a", 1, Ct)).Dispose();
        Grant(await Resolve(provider).TryAcquireAsync(new("a"), 1, Ct)).Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CallbackAndFluent_DefaultToTheSameRequestContract(bool callback) {
        using var provider = Build(new(), rate => {
            rate.ConfigureCounters(c => c.UseInMemory());
            if(callback) rate.AddPolicy<Upload>(p => p.UseFixedWindow(1, Minute));
            else rate.AddPolicy<Upload>().UseFixedWindow(1, Minute);
        });
        var limiter = provider.GetRequiredService<IRequestLimiter<Upload>>();
        Grant(await limiter.TryAcquireAsync(new("A"), 1, Ct)).Dispose();
        Refused(await limiter.TryAcquireAsync(new("B"), 1, Ct), 0, RateLimitRejectionReason.QuotaExceeded, Minute);
        Assert.Throws<KeyNotFoundException>(() => provider.GetRequiredService<IRateLimiter>().GetPolicy(nameof(Upload)));
    }

    [Fact]
    public void DefaultRegistration_RejectsReentryAndReleasesNameOnFailure() {
        using var provider = Build(new(), rate => {
            Assert.Throws<InvalidOperationException>(() => rate.AddPolicy<Upload>(outer => {
                rate.AddPolicy<Upload>().MaxConcurrency(1);
                outer.UseTokenBucket(1, Minute);
            }));
            Assert.Throws<InvalidOperationException>(() => rate.AddPolicy<Upload>(_ => { }));
            rate.AddPolicy<Upload>(p => p.UseTokenBucket(1, Minute));
            Assert.Throws<InvalidOperationException>(() => rate.AddPolicy<Upload>());
            Assert.Throws<InvalidOperationException>(() => rate.AddPolicy<Upload>(p => p.UseTokenBucket(1, Minute)));
            Assert.Throws<InvalidOperationException>(() => rate.AddPolicy<Upload>((_, p) => p.MaxConcurrency(1)));
        });
        Assert.Single(provider.GetServices<IRequestLimiter<Upload>>());
    }
}
