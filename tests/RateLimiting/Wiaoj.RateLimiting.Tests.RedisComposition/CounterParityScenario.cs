using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Wiaoj.DistributedCounter;
using Xunit;

namespace Wiaoj.RateLimiting.Tests.RedisComposition;

internal static class CounterParityScenario {
    internal const int Limit = 4;
    private const string LocalBurstBaseline = "provider-parity-local-burst";
    internal const string RedisBucket = "fixture-redis-token-bucket";
    internal const string RedisGcraReference = "fixture-redis-gcra-reference";
    internal static readonly TimeSpan RedisBucketPeriod = TimeSpan.FromDays(1);
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    internal static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    internal enum Algorithm { Fixed, Weighted, Gcra }
    internal enum Operation { Acquire, PreCancel, Read, Reset, Hold, Release }
    internal enum Shape { Named, Root, Nested }
    internal sealed record Command(Algorithm Algorithm, Operation Operation, string Key, int Cost,
        Shape RuleShape = Shape.Named, int Region = 0, long ClockOffsetTicks = 0, bool LocalBurstBaseline = false, bool RedisBucket = false, bool RedisGcraReference = false);
    internal sealed record Observation(bool? Allowed = null, RateLimitRejectionReason? Reason = null,
        long? Value = null, TimeSpan? Ttl = null, bool Canceled = false, DateTime? ExpiresAt = null, int? RefusedScope = null,
        TimeSpan? RetryAfter = null);

    internal sealed class PermitSlot : IDisposable {
        private IConcurrencyPermit? _held;

        internal bool TryHold(IConcurrencyPermit permit) =>
            Interlocked.CompareExchange(ref this._held, permit, null) is null;

        public void Dispose() => Interlocked.Exchange(ref this._held, null)?.Dispose();
    }

    private sealed class FixedMode;
    private sealed class WeightedMode;
    private sealed class GcraMode;
    private sealed record RootWork<TMode>;
    private sealed record NestedWork<TMode>(string Tenant, string User, int Region);

    internal sealed class Clock : TimeProvider {
        // Each fixture request advances only its own algorithm clock, never the shared store.
        private readonly AsyncLocal<long> _offsetTicks = new();
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => this._offsetTicks.Value;
        public override DateTimeOffset GetUtcNow() => Now.AddTicks(this._offsetTicks.Value);

        internal long OffsetTicks {
            get => this._offsetTicks.Value;
            set => this._offsetTicks.Value = value;
        }
    }

    internal static void Register(IRateLimitingBuilder rate) {
        rate.AddPolicy(LocalBurstBaseline, policy => policy.UseTokenBucket(Limit, Window));
        foreach(Algorithm algorithm in Enum.GetValues<Algorithm>()) {
            rate.AddPolicy(Policy(algorithm), policy => {
                _ = algorithm switch {
                    Algorithm.Fixed => policy.UseFixedWindow(Limit, Window),
                    Algorithm.Weighted => policy.UseSlidingWindow(Limit, Window),
                    Algorithm.Gcra => policy.UseGcra(Limit, Window),
                    _ => throw new ArgumentOutOfRangeException(nameof(algorithm))
                };
                policy.OnStoreFailure(StoreFailureBehavior.FailClosed, error => error is TimeoutException or RedisConnectionException);
            });
        }
    }

    internal static void RegisterTyped(IRateLimitingBuilder rate) {
        Add<FixedMode>(Algorithm.Fixed);
        Add<WeightedMode>(Algorithm.Weighted);
        Add<GcraMode>(Algorithm.Gcra);

        void Add<TMode>(Algorithm algorithm) {
            string policy = Policy(algorithm);
            rate.AddPolicy<RootWork<TMode>>(root => root.MaxConcurrency(1).UsePolicy(policy));
            rate.AddPolicy<NestedWork<TMode>>(root => {
                root.PartitionBy(x => x.Tenant)
                    .PartitionBy(x => x.User).MaxConcurrency(1).UsePolicy(policy);
                root.PartitionBy(x => x.Region).UsePolicy(policy);
            });
        }
    }

    internal static async Task VerifyTypedAsync(Func<int, Command, Task<Observation>> first,
        Func<int, Command, Task<Observation>> second) {
        foreach(Algorithm algorithm in Enum.GetValues<Algorithm>()) {
            Command root = new(algorithm, Operation.Acquire, "root", 1, Shape.Root);
            AssertAllowed(await first(0, root with { Operation = Operation.Hold }));
            try {
                AssertRefused(await first(1, root), RateLimitRejectionReason.ConcurrencyLimitReached, scope: 0);
                AssertAllowed(await second(1, root with { Cost = 3 }));
                AssertRefused(await second(0, root), RateLimitRejectionReason.QuotaExceeded, scope: 0);
            }
            finally {
                await first(0, root with { Operation = Operation.Release });
            }
            AssertRefused(await first(0, root), RateLimitRejectionReason.QuotaExceeded, scope: 0);

            Command user = new(algorithm, Operation.Acquire, "user", 1, Shape.Nested, Region: 1);
            AssertAllowed(await first(0, user with { Operation = Operation.Hold }));
            try {
                AssertRefused(await first(0, user with { Region = 2 }), RateLimitRejectionReason.ConcurrencyLimitReached, scope: 2);
                AssertAllowed(await second(0, user with { Cost = 3 }));
                AssertRefused(await second(0, user), RateLimitRejectionReason.QuotaExceeded, scope: 2);
            }
            finally {
                await first(0, user with { Operation = Operation.Release });
            }
            AssertRefused(await first(0, user), RateLimitRejectionReason.QuotaExceeded, scope: 2);

            // The new user's nested debit succeeds before the already exhausted independent region rejects.
            Command sibling = user with { Key = "new-user" };
            AssertRefused(await second(0, sibling), RateLimitRejectionReason.QuotaExceeded, scope: 3);
            AssertRefused(await first(0, sibling with { Region = 2, Cost = 4 }), RateLimitRejectionReason.QuotaExceeded, scope: 2);
            AssertAllowed(await first(0, sibling with { Region = 2, Cost = 3 }));

            // Same user key, different verified tenant and region: the original nested balance cannot leak.
            AssertAllowed(await second(1, user with { Region = 3, Cost = 4 }));
            AssertRefused(await first(1, user with { Region = 4 }), RateLimitRejectionReason.QuotaExceeded, scope: 2);
        }

        static void AssertAllowed(Observation observation) {
            Assert.True(observation.Allowed == true);
            Assert.Null(observation.RefusedScope);
        }

        static void AssertRefused(Observation observation, RateLimitRejectionReason reason, int scope) {
            Assert.True(observation.Allowed == false);
            Assert.Equal(reason, observation.Reason);
            Assert.Equal(scope, observation.RefusedScope);
        }
    }

    internal static async Task<Observation> ExecuteTypedAsync(IServiceProvider services, PermitSlot slot,
        string tenant, Command command, CancellationToken ct) {
        if(command.Operation == Operation.Release) {
            slot.Dispose();
            return new();
        }
        if(command.Operation is not (Operation.Acquire or Operation.Hold))
            throw new ArgumentOutOfRangeException(nameof(command));

        ConcurrencyAcquisition result = command.Algorithm switch {
            Algorithm.Fixed => await Acquire<FixedMode>(),
            Algorithm.Weighted => await Acquire<WeightedMode>(),
            Algorithm.Gcra => await Acquire<GcraMode>(),
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        };
        if(result.TryGetValue(out RateLimitRejection refusal))
            return new(Allowed: false, Reason: refusal.Reason, RefusedScope: result.RejectedScope);

        if(!result.TryGetValue(out IConcurrencyPermit? permit))
            throw new InvalidOperationException("Expected typed admission to return a permit.");

        if(command.Operation == Operation.Hold) {
            if(!slot.TryHold(permit)) {
                permit.Dispose();
                throw new InvalidOperationException("The fixture already owns a held permit.");
            }
        }
        else permit.Dispose();
        return new(Allowed: true);

        ValueTask<ConcurrencyAcquisition> Acquire<TMode>() => command.RuleShape switch {
            Shape.Root => services.GetRequiredService<IRequestLimiter<RootWork<TMode>>>()
                .TryAcquireAsync(new(), command.Cost, ct),
            Shape.Nested => services.GetRequiredService<IRequestLimiter<NestedWork<TMode>>>()
                .TryAcquireAsync(new(tenant, command.Key, command.Region), command.Cost, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        };
    }

    internal static async Task<Observation> ExecuteAsync(IServiceProvider services, string tenant, Command command, CancellationToken ct,
        Func<CounterKey, CancellationToken, Task<DateTime?>>? readAbsoluteExpiry = null) {
        string policy = command.RedisBucket ? RedisBucket : command.RedisGcraReference ? RedisGcraReference
            : command.LocalBurstBaseline ? LocalBurstBaseline : Policy(command.Algorithm);
        string key = $"{tenant}:{command.Key}";
        if(command.Operation is Operation.Read or Operation.Reset) {
            string storageKey = command.Algorithm == Algorithm.Weighted ? $"{key}:{Now.UtcTicks / Window.Ticks}" : key;
            IDistributedCounter counter = services.GetRequiredService<IDistributedCounterFactory>().Create(policy, storageKey);
            Assert.Equal(CounterStrategy.Immediate, counter.Strategy);
            if(command.Operation == Operation.Reset) {
                await counter.ResetAsync(ct);
                return new();
            }

            CounterValue value = await counter.GetValueAsync(ct);
            TimeSpan? ttl = await services.GetRequiredService<ICounterStorage>().GetTtlAsync(counter.Key, ct);
            DateTime? expires = readAbsoluteExpiry is null ? null : await readAbsoluteExpiry(counter.Key, ct);
            return new(Value: value.Value, Ttl: ttl, ExpiresAt: expires);
        }

        var token = command.Operation == Operation.PreCancel ? new CancellationToken(canceled: true) : ct;
        var clock = (Clock)services.GetRequiredService<TimeProvider>();
        long previousOffsetTicks = clock.OffsetTicks;
        clock.OffsetTicks = command.ClockOffsetTicks;
        try {
            var result = await services.GetRequiredService<IRateLimiter>().TryAcquireAsync(policy, key, command.Cost, token);
            return new(Allowed: result.IsAllowed, Reason: result.IsAllowed ? null : result.RejectionReason,
                RetryAfter: result.RetryAfter);
        }
        catch(OperationCanceledException) when(command.Operation == Operation.PreCancel) {
            return new(Canceled: true);
        }
        finally {
            clock.OffsetTicks = previousOffsetTicks;
        }
    }

    internal static async Task VerifyAsync(Func<Command, Task<Observation>> first, Func<Command, Task<Observation>> second,
        bool hasAbsoluteExpiry = false) {
        foreach(Algorithm algorithm in Enum.GetValues<Algorithm>()) {
            const string key = "shared";
            var oversized = await first(new(algorithm, Operation.Acquire, key, Limit + 1));
            Assert.Equal(RateLimitRejectionReason.CostExceedsCapacity, oversized.Reason);
            Assert.True((await second(new(algorithm, Operation.PreCancel, key, 1))).Canceled);
            var uncharged = await first(new(algorithm, Operation.Read, key, 0));
            Assert.Equal(0, uncharged.Value);
            Assert.Null(uncharged.Ttl);

            long authoritativeValue = algorithm == Algorithm.Gcra ? Now.UtcTicks + Window.Ticks : Limit;
            int rounds = algorithm == Algorithm.Weighted ? 1 : 50; // Weighted has its own 50-round rollover scenario.
            for(int round = 0; round < rounds; round++) {
                string raceKey = round == 0 ? key : $"race-{round}";
                Command attempt = new(algorithm, Operation.Acquire, raceKey, Limit);
                TaskCompletionSource<bool> start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<Observation> left = Compete(first), right = Compete(second);
                start.SetResult(true);
                var competing = await Task.WhenAll(left, right);
                Assert.Single(competing, value => value.Allowed == true);
                Assert.Single(competing, value => value.Reason == RateLimitRejectionReason.QuotaExceeded);

                var snapshot = await second(new(algorithm, Operation.Read, raceKey, 0));
                Assert.Equal(authoritativeValue, snapshot.Value);
                Assert.True(snapshot.Ttl > TimeSpan.Zero && snapshot.Ttl <= Window * 2);
                if(hasAbsoluteExpiry) Assert.NotNull(snapshot.ExpiresAt);
                Assert.Equal(RateLimitRejectionReason.QuotaExceeded, (await first(attempt)).Reason);
                var deniedSnapshot = await second(new(algorithm, Operation.Read, raceKey, 0));
                Assert.Equal(authoritativeValue, deniedSnapshot.Value);
                Assert.True(deniedSnapshot.Ttl > TimeSpan.Zero && deniedSnapshot.Ttl <= snapshot.Ttl);
                if(hasAbsoluteExpiry) Assert.Equal(snapshot.ExpiresAt, deniedSnapshot.ExpiresAt);
                else Assert.Equal(snapshot.Ttl, deniedSnapshot.Ttl); // The real in-memory backend uses the frozen clock.

                async Task<Observation> Compete(Func<Command, Task<Observation>> request) {
                    await start.Task;
                    return await request(attempt);
                }
            }

            Command fullCost = new(algorithm, Operation.Acquire, key, Limit);
            Assert.True((await second(fullCost with { Key = "other" })).Allowed == true);
            await first(new(algorithm, Operation.Reset, key, 0));
            var removed = await second(new(algorithm, Operation.Read, key, 0));
            Assert.Equal(0, removed.Value);
            Assert.Null(removed.Ttl);
            Assert.Equal(authoritativeValue, (await first(new(algorithm, Operation.Read, "other", 0))).Value);
            Assert.True((await second(fullCost)).Allowed == true);
            Assert.Equal(authoritativeValue, (await first(new(algorithm, Operation.Read, key, 0))).Value);

        }
    }

    internal static async Task VerifyGcraTimedRecoveryAsync(Func<Command, Task<Observation>> first,
        Func<Command, Task<Observation>> second, bool hasAbsoluteExpiry = false) {
        const string key = "timed-recovery";
        long interval = Window.Ticks / Limit;
        long fullTat = Now.UtcTicks + Window.Ticks;
        Command full = new(Algorithm.Gcra, Operation.Acquire, key, Limit);
        Command read = full with { Operation = Operation.Read };
        Assert.True((await first(full)).Allowed == true);
        var before = await second(read);
        Assert.Equal(fullTat, before.Value);
        Assert.True(before.Ttl > TimeSpan.Zero);
        if(hasAbsoluteExpiry) Assert.NotNull(before.ExpiresAt);

        Command early = full with { Cost = 1, ClockOffsetTicks = interval - 1 };
        var refused = await second(early);
        Assert.True(refused.Allowed == false);
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded, refused.Reason);
        Assert.Equal(TimeSpan.FromTicks(1), refused.RetryAfter);
        var untouched = await first(read);
        Assert.Equal(fullTat, untouched.Value);
        Assert.True(untouched.Ttl > TimeSpan.Zero && untouched.Ttl <= before.Ttl);
        if(hasAbsoluteExpiry) Assert.Equal(before.ExpiresAt, untouched.ExpiresAt);
        else Assert.Equal(before.Ttl, untouched.Ttl);

        Command exact = early with { ClockOffsetTicks = interval };
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<Observation> left = Compete(first), right = Compete(second);
        start.SetResult();
        Observation[] outcomes = await Task.WhenAll(left, right);
        Assert.Single(outcomes, outcome => outcome.Allowed == true);
        var loser = Assert.Single(outcomes, outcome => outcome.Allowed == false);
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded, loser.Reason);
        Assert.Equal(TimeSpan.FromTicks(interval), loser.RetryAfter);
        var spent = await second(read);
        Assert.Equal(fullTat + interval, spent.Value);
        Assert.True(spent.Ttl > TimeSpan.Zero);

        async Task<Observation> Compete(Func<Command, Task<Observation>> acquire) {
            await start.Task;
            return await acquire(exact);
        }
    }

    private static string Policy(Algorithm algorithm) => $"provider-parity-{algorithm}";
}
