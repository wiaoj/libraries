using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Wiaoj.DistributedCounter;
using Xunit;

namespace Wiaoj.RateLimiting.Tests.RedisComposition;

internal static class CounterParityScenario {
    internal const int Limit = 4;
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    internal static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    internal enum Algorithm { Fixed, Weighted, Gcra }
    internal enum Operation { Acquire, PreCancel, Read, Reset }
    internal sealed record Command(Algorithm Algorithm, Operation Operation, string Key, int Cost);
    internal sealed record Observation(bool? Allowed = null, RateLimitRejectionReason? Reason = null,
        long? Value = null, TimeSpan? Ttl = null, bool Canceled = false);

    internal sealed class Clock : TimeProvider {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static void Register(IRateLimitingBuilder rate) {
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

    internal static async Task<Observation> ExecuteAsync(IServiceProvider services, string tenant, Command command, CancellationToken ct) {
        string policy = Policy(command.Algorithm);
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
            return new(Value: value.Value, Ttl: ttl);
        }

        var token = command.Operation == Operation.PreCancel ? new CancellationToken(canceled: true) : ct;
        try {
            var result = await services.GetRequiredService<IRateLimiter>().TryAcquireAsync(policy, key, command.Cost, token);
            return new(Allowed: result.IsAllowed, Reason: result.IsAllowed ? null : result.RejectionReason);
        }
        catch(OperationCanceledException) when(command.Operation == Operation.PreCancel) {
            return new(Canceled: true);
        }
    }

    internal static async Task VerifyAsync(Func<Command, Task<Observation>> first, Func<Command, Task<Observation>> second) {
        foreach(Algorithm algorithm in Enum.GetValues<Algorithm>()) {
            const string key = "shared";
            var oversized = await first(new(algorithm, Operation.Acquire, key, Limit + 1));
            Assert.Equal(RateLimitRejectionReason.CostExceedsCapacity, oversized.Reason);
            Assert.True((await second(new(algorithm, Operation.PreCancel, key, 1))).Canceled);
            var uncharged = await first(new(algorithm, Operation.Read, key, 0));
            Assert.Equal(0, uncharged.Value);
            Assert.Null(uncharged.Ttl);

            Command fullCost = new(algorithm, Operation.Acquire, key, Limit);
            TaskCompletionSource<bool> start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<Observation> left = Compete(first), right = Compete(second);
            start.SetResult(true);
            var competing = await Task.WhenAll(left, right);
            Assert.Single(competing, value => value.Allowed == true);
            Assert.Single(competing, value => value.Reason == RateLimitRejectionReason.QuotaExceeded);

            long authoritativeValue = algorithm == Algorithm.Gcra ? Now.UtcTicks + Window.Ticks : Limit;
            var snapshot = await second(new(algorithm, Operation.Read, key, 0));
            Assert.Equal(authoritativeValue, snapshot.Value);
            Assert.True(snapshot.Ttl > TimeSpan.Zero && snapshot.Ttl <= Window * 2);
            Assert.Equal(RateLimitRejectionReason.QuotaExceeded, (await first(fullCost)).Reason);
            var deniedSnapshot = await second(new(algorithm, Operation.Read, key, 0));
            Assert.Equal(authoritativeValue, deniedSnapshot.Value);
            Assert.True(deniedSnapshot.Ttl > TimeSpan.Zero && deniedSnapshot.Ttl <= snapshot.Ttl);

            Assert.True((await second(fullCost with { Key = "other" })).Allowed == true);
            await first(new(algorithm, Operation.Reset, key, 0));
            var removed = await second(new(algorithm, Operation.Read, key, 0));
            Assert.Equal(0, removed.Value);
            Assert.Null(removed.Ttl);
            Assert.Equal(authoritativeValue, (await first(new(algorithm, Operation.Read, "other", 0))).Value);
            Assert.True((await second(fullCost)).Allowed == true);
            Assert.Equal(authoritativeValue, (await first(new(algorithm, Operation.Read, key, 0))).Value);

            async Task<Observation> Compete(Func<Command, Task<Observation>> attempt) {
                await start.Task;
                return await attempt(fullCost);
            }
        }
    }

    private static string Policy(Algorithm algorithm) => $"provider-parity-{algorithm}";
}
