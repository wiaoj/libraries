using System.Collections.Immutable;
using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.RateLimiting;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

public sealed class EndpointQuotaTests {
    private static readonly EndpointId A = EndpointId.From("a");
    private static readonly EndpointId B = EndpointId.From("b");
    private static readonly EndpointId C = EndpointId.From("c");
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task QuotaFallbackKeepsItsContextSnapshotWhenTheCallerAdvancesTheAttemptSet() {
        var clock = new ManualTime();
        var picks = new FirstPolicy();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddLoadBalancing(lb => {
            lb.AddPool<string>([new(A, "excluded"), new(B, "denied"), new(C, "fallback")], _ => picks);
            lb.AddEndpointRateLimiting<string>(1, Window);
        });
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<IEndpointRateLimitedLoadBalancer<string>>();
        using(var initial = (await quota.AcquireAsync(new() { Excluded = ImmutableHashSet.Create(A, C) }, Cancellation)).Lease)
            Assert.Equal(B, initial?.EndpointId);

        var attempted = ImmutableHashSet.Create(A);
        LoadBalancingContext current = new() { Excluded = attempted };
        // Advance the caller variable during B's quota check, before fallback selection.
        clock.BeforeNextRead = () => attempted = attempted.Add(C);
        var fallback = await quota.AcquireAsync(current, Cancellation);
        using(fallback.Lease) {
            Assert.Equal(EndpointQuotaOutcome.Acquired, fallback.Outcome);
            Assert.Equal(C, fallback.Lease?.EndpointId);
        }
        Assert.Equal(A, Assert.Single(current.Excluded!));
        Assert.Contains(C, attempted);
        var next = await quota.AcquireAsync(new() { Excluded = attempted }, Cancellation);
        Assert.Equal(EndpointQuotaOutcome.QuotaDenied, next.Outcome);
        Assert.Equal(new[] { B, B, C, B }, picks.Picks);
        Assert.All(provider.GetRequiredService<IEndpointPool<string>>().Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public async Task ContextExclusionsCombineWithQuotaDenialsWithoutSpendingOnExcludedEndpoints() {
        var picks = new FirstPolicy();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new ManualTime());
        services.AddLoadBalancing(lb => {
            lb.AddPool<string>([new(A, "caller-excluded"), new(B, "quota-denied"), new(C, "fallback")], _ => picks);
            lb.AddEndpointRateLimiting<string>(1, Window);
        });
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<IEndpointRateLimitedLoadBalancer<string>>();
        var pool = provider.GetRequiredService<IEndpointPool<string>>();
        using(var initial = (await quota.AcquireAsync(new() { Excluded = ImmutableHashSet.Create(A, C) }, Cancellation)).Lease)
            Assert.Equal(B, initial?.EndpointId);

        ImmutableHashSet<EndpointId> excluded = ImmutableHashSet.Create(A);
        LoadBalancingContext context = new() { Excluded = excluded };
        var fallback = await quota.AcquireAsync(context, Cancellation);
        using(fallback.Lease) {
            Assert.Equal(EndpointQuotaOutcome.Acquired, fallback.Outcome);
            Assert.Equal(C, fallback.Lease?.EndpointId);
            Assert.Equal(0, pool.Endpoints[1].InFlight);
        }
        Assert.Equal(A, Assert.Single(excluded));
        Assert.Equal(new[] { B, B, C }, picks.Picks);

        var denied = await quota.AcquireAsync(context, Cancellation);
        Assert.Equal(EndpointQuotaOutcome.QuotaDenied, denied.Outcome);
        Assert.Equal(Window, denied.RetryAfter);
        excluded = excluded.Add(B).Add(C);
        var allExcluded = await quota.AcquireAsync(new() { Excluded = excluded }, Cancellation);
        Assert.Equal(EndpointQuotaOutcome.NoEligibleEndpoint, allExcluded.Outcome);
        Assert.Null(allExcluded.Lease);
        Assert.Null(allExcluded.RetryAfter);
        Assert.Equal(new[] { B, B, C, B, C }, picks.Picks);

        // Caller exclusion never spent A's token, despite both other buckets being exhausted.
        using var untouched = (await quota.AcquireAsync(new() { Excluded = ImmutableHashSet.Create(B, C) }, Cancellation)).Lease;
        Assert.Equal(A, untouched?.EndpointId);
    }

    [Fact]
    public async Task ConcurrentCallsSpendExactlyTheAvailablePermitsWithoutWaitingForRefill() {
        var clock = new ManualTime();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddLoadBalancing(lb => {
            lb.AddPool<string>([new(A, "worker")], _ => new RoundRobinPolicy<string>());
            lb.AddEndpointRateLimiting<string>(capacity: 3, Window);
        });
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<IEndpointRateLimitedLoadBalancer<string>>();
        var pool = provider.GetRequiredService<IEndpointPool<string>>();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 50).Select(_ => Task.Run(async () => {
            await start.Task.WaitAsync(Cancellation);
            using var lease = (await quota.AcquireAsync(default, Cancellation)).Lease;
            return lease is not null;
        }, Cancellation)).ToArray();
        start.SetResult();

        Assert.Equal(3, (await Task.WhenAll(tasks)).Count(allowed => allowed));
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
        var denied = await quota.AcquireAsync(default, Cancellation);
        Assert.Equal(EndpointQuotaOutcome.QuotaDenied, denied.Outcome);
        Assert.Null(denied.Lease);
        Assert.True(denied.RetryAfter > TimeSpan.Zero);

        clock.Advance(Window);
        var recovered = await quota.AcquireAsync(default, Cancellation);
        using var recoveredLease = recovered.Lease;
        Assert.Equal(EndpointQuotaOutcome.Acquired, recovered.Outcome);
    }

    [Fact]
    public async Task DeniedCandidateIsReleasedExactlyBeforeSelectingADistinctEligibleFallback() {
        var picks = new FirstPolicy();
        var clock = new ManualTime();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddLoadBalancing(lb => {
            lb.AddPool<string>([new(A, "first"), new(B, "second"), new(C, "disabled", isEnabled: false)], _ => picks,
                options => options.Pool = new() { PassiveHealth = new() { FailureThreshold = 1 } });
            lb.AddEndpointRateLimiting<string>(1, Window);
        });
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<IEndpointRateLimitedLoadBalancer<string>>();
        var unwrapped = provider.GetRequiredService<ILoadBalancer<string>>();
        var pool = provider.GetRequiredService<IEndpointPool<string>>();
        using(var initial = (await quota.AcquireAsync(default, Cancellation)).Lease)
            Assert.Equal(A, initial?.EndpointId);

        using(var fallback = (await quota.AcquireAsync(default, Cancellation)).Lease) {
            Assert.Equal(B, fallback?.EndpointId);
            Assert.Equal(0, pool.Endpoints[0].InFlight);
        }

        var denied = await quota.AcquireAsync(default, Cancellation);
        Assert.Equal(EndpointQuotaOutcome.QuotaDenied, denied.Outcome);
        Assert.Equal(Window, denied.RetryAfter);
        Assert.Equal(new[] { A, A, B, A, B }, picks.Picks);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));

        // Denial did not feed passive backend failure or change ordinary admission.
        Assert.True(unwrapped.TryAcquire(default, out var raw));
        using(raw) Assert.Equal(A, raw.EndpointId);
        Assert.True(pool.SetEnabled(A, false));
        Assert.True(pool.SetEnabled(B, false));
        var noEligible = await quota.AcquireAsync(default, Cancellation);
        Assert.Equal(EndpointQuotaOutcome.NoEligibleEndpoint, noEligible.Outcome);
        Assert.Null(noEligible.RetryAfter);
    }

    [Fact]
    public async Task EqualRefreshKeepsTheBudgetReplacementStartsFreshAndExplicitKeysAreIsolated() {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new ManualTime());
        services.AddLoadBalancing(lb => {
            lb.AddKeyedPool<string>("orders", [new(A, "same")], _ => new RoundRobinPolicy<string>());
            lb.AddKeyedPool<string>("payments", [new(A, "same")], _ => new RoundRobinPolicy<string>());
            lb.AddKeyedEndpointRateLimiting<string>("orders", 1, Window);
            int count = services.Count;
            Assert.Same(lb, lb.AddKeyedEndpointRateLimiting<string>("orders", 100, Window));
            Assert.Equal(count, services.Count);
            lb.AddKeyedEndpointRateLimiting<string>("payments", 1, Window);
        });
        using var provider = services.BuildServiceProvider();
        var orders = provider.GetRequiredKeyedService<IEndpointRateLimitedLoadBalancer<string>>("orders");
        var payments = provider.GetRequiredKeyedService<IEndpointRateLimitedLoadBalancer<string>>("payments");
        var pool = provider.GetRequiredKeyedService<IEndpointPool<string>>("orders");
        Assert.Null(provider.GetService<IEndpointRateLimitedLoadBalancer<string>>());

        using(var old = (await orders.AcquireAsync(default, Cancellation)).Lease) {
            Assert.NotNull(old);
            pool.UpdateEndpoints([new(A, new string("same".ToCharArray()))]);
            Assert.Equal(EndpointQuotaOutcome.QuotaDenied, (await orders.AcquireAsync(default, Cancellation)).Outcome);
            pool.UpdateEndpoints([new(A, "replacement")]);
            using var current = (await orders.AcquireAsync(default, Cancellation)).Lease;
            Assert.Equal("replacement", current?.Endpoint);
            Assert.Equal("same", old.Endpoint);
        }
        using var payment = (await payments.AcquireAsync(default, Cancellation)).Lease;
        Assert.Equal("same", payment?.Endpoint);
    }

    [Fact]
    public async Task AChangedSnapshotStopsFallbackRatherThanSpendingOnANewRegistration() {
        var services = new ServiceCollection();
        var clock = new ManualTime();
        var picks = new FirstPolicy();
        services.AddSingleton<TimeProvider>(clock);
        services.AddLoadBalancing(lb => {
            lb.AddPool<string>([new(A, "first"), new(B, "second")], _ => picks);
            lb.AddEndpointRateLimiting<string>(1, Window);
        });
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<IEndpointRateLimitedLoadBalancer<string>>();
        var pool = provider.GetRequiredService<IEndpointPool<string>>();
        using(var lease = (await quota.AcquireAsync(default, Cancellation)).Lease)
            Assert.Equal(A, lease?.EndpointId);

        clock.BeforeNextRead = () => pool.UpdateEndpoints([new(C, "replacement")]);
        var interrupted = await quota.AcquireAsync(default, Cancellation);
        Assert.Equal(EndpointQuotaOutcome.NoEligibleEndpoint, interrupted.Outcome);
        Assert.Null(interrupted.Lease);
        Assert.Null(interrupted.RetryAfter);
        Assert.Equal(new[] { A, A }, picks.Picks);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);

        using var next = (await quota.AcquireAsync(default, Cancellation)).Lease;
        Assert.Equal(C, next?.EndpointId);
    }

    [Fact]
    public async Task CanceledCallDoesNotReserveOrSpend() {
        var services = new ServiceCollection();
        services.AddLoadBalancing(lb => {
            lb.AddPool<string>([new(A, "worker")], _ => new RoundRobinPolicy<string>());
            lb.AddEndpointRateLimiting<string>(1, Window);
        });
        using var provider = services.BuildServiceProvider();
        var pool = provider.GetRequiredService<IEndpointPool<string>>();
        var quota = provider.GetRequiredService<IEndpointRateLimitedLoadBalancer<string>>();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => quota.AcquireAsync(default, cancellation.Token).AsTask());
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
        using var allowed = (await quota.AcquireAsync(default, Cancellation)).Lease;
        Assert.NotNull(allowed);
    }

    [Fact]
    public void RegistrationRequiresAnExactExistingSelectorAndRejectsCompetitionWithoutMutation() {
        var services = new ServiceCollection();
        services.AddLoadBalancing(lb => {
            lb.AddPool<string>([new(A, "worker")], _ => new RoundRobinPolicy<string>());
            var before = services.ToArray();
            Assert.Throws<InvalidOperationException>(() => lb.AddKeyedEndpointRateLimiting<string>("missing", 1, Window));
            Assert.Equal(before, services.ToArray());

            services.AddSingleton<IEndpointRateLimitedLoadBalancer<string>>(_ => throw new InvalidOperationException("Not activated."));
            before = services.ToArray();
            Assert.Throws<InvalidOperationException>(() => lb.AddEndpointRateLimiting<string>(1, Window));
            Assert.Equal(before, services.ToArray());
        });
    }

    [Fact]
    public async Task IndependentImplementationCanReturnEveryValidOutcome() {
        var pool = new EndpointPool<string>([new(A, "worker")]);
        var loadBalancer = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());

        Assert.True(loadBalancer.TryAcquire(default, out var reserved));
        using(reserved) {
            IEndpointRateLimitedLoadBalancer<string> adapter = new ExternalQuota(EndpointQuotaResult<string>.Acquired(reserved));
            var acquired = await adapter.AcquireAsync(default, Cancellation);
            Assert.Equal(EndpointQuotaOutcome.Acquired, acquired.Outcome);
            Assert.Same(reserved, acquired.Lease);
            Assert.Null(acquired.RetryAfter);
        }
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);

        IEndpointRateLimitedLoadBalancer<string> options = new ExternalQuota(EndpointQuotaResult<string>.QuotaDenied(Window));
        var delayed = await options.AcquireAsync(default, Cancellation);
        Assert.Equal(EndpointQuotaOutcome.QuotaDenied, delayed.Outcome);
        Assert.Null(delayed.Lease);
        Assert.Equal(Window, delayed.RetryAfter);

        options = new ExternalQuota(EndpointQuotaResult<string>.QuotaDenied());
        var denied = await options.AcquireAsync(default, Cancellation);
        Assert.Equal(EndpointQuotaOutcome.QuotaDenied, denied.Outcome);
        Assert.Null(denied.Lease);
        Assert.Null(denied.RetryAfter);

        options = new ExternalQuota(EndpointQuotaResult<string>.NoEligibleEndpoint());
        var unavailable = await options.AcquireAsync(default, Cancellation);
        Assert.Equal(EndpointQuotaOutcome.NoEligibleEndpoint, unavailable.Outcome);
        Assert.Null(unavailable.Lease);
        Assert.Null(unavailable.RetryAfter);
        Assert.Equal(default(EndpointQuotaResult<string>), unavailable);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ExternalImplementationCannotOfferNonpositiveRetryAdvice(int seconds) {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() =>
            EndpointQuotaResult<string>.QuotaDenied(TimeSpan.FromSeconds(seconds)));
        Assert.Equal("retryAfter", error.ParamName);
    }

    // This test assembly is outside the adapter; it only uses its public API.
    private sealed class ExternalQuota(EndpointQuotaResult<string> result) : IEndpointRateLimitedLoadBalancer<string> {
        public ValueTask<EndpointQuotaResult<string>> AcquireAsync(LoadBalancingContext context,
            CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(result);
        }
    }

    private sealed class FirstPolicy : ILoadBalancingPolicy<string> {
        private readonly ConcurrentQueue<EndpointId> _picks = new();
        public EndpointId[] Picks => _picks.ToArray();
        public string Name => "First";

        public IEndpointState<string>? Select(ReadOnlySpan<IEndpointState<string>> candidates, in LoadBalancingContext context) {
            if(candidates.IsEmpty)
                return null;
            _picks.Enqueue(candidates[0].Id);
            return candidates[0];
        }
    }

    private sealed class ManualTime : TimeProvider {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        internal Action? BeforeNextRead;
        public override long GetTimestamp() {
            Interlocked.Exchange(ref BeforeNextRead, null)?.Invoke();
            return Volatile.Read(ref _ticks);
        }
        public void Advance(TimeSpan amount) => Interlocked.Add(ref _ticks, amount.Ticks);
    }
}
