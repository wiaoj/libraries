using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.RateLimiting;
using Wiaoj.RateLimiting;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class RateLimitingPolicyBindingTests {
    private static readonly EndpointId A = EndpointId.From("a");
    private static readonly EndpointId B = EndpointId.From("b");
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private sealed record LogicalRequest(string Tenant);
    private sealed record EndpointRequest(EndpointId Id);
    private sealed record WorkloadRequest(string Tenant);
    private sealed record MixedRequest(string Tenant);

    [Fact]
    public async Task TwoUriPoolsKeepIndependentQuotasForTheSameEndpointIdAndPolicyName() {
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate =>
            rate.AddPolicy("endpoint", policy => policy.UseTokenBucket(1, Window)));
        services.AddLoadBalancing(lb => {
            lb.AddKeyedPool<Uri>("first", pool => {
                pool.AddEndpoint("shared", new Uri("https://first.example"));
                pool.UseRateLimiting(limits => limits.UseEndpointPolicy("endpoint"));
            });
            lb.AddKeyedPool<Uri>("second", pool => {
                pool.AddEndpoint("shared", new Uri("https://second.example"));
                pool.UseRateLimiting(limits => limits.UseEndpointPolicy("endpoint"));
            });
        });
        using var provider = services.BuildServiceProvider();
        var first = provider.GetRequiredKeyedService<ILoadBalancingRateLimited<Uri>>("first");
        var second = provider.GetRequiredKeyedService<ILoadBalancingRateLimited<Uri>>("second");

        using(var lease = (await first.AcquireAsync(new LoadBalancingContext(), Cancellation)).Lease)
            Assert.Equal(new Uri("https://first.example"), lease?.Endpoint);

        var denied = await first.AcquireAsync(new LoadBalancingContext(), Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.EndpointDenied, denied.Outcome);
        Assert.Null(denied.Lease);

        using(var lease = (await second.AcquireAsync(new LoadBalancingContext(), Cancellation)).Lease)
            Assert.Equal(new Uri("https://second.example"), lease?.Endpoint);
    }

    [Fact]
    public async Task LogicalDenialReturnsBeforeEndpointSelection() {
        var picks = new FirstPolicy();
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy("logical", policy => policy.UseTokenBucket(1, Window));
            rate.AddPolicy("endpoint", policy => policy.UseTokenBucket(10, Window));
        });
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => {
            pool.AddEndpoint(A, "first");
            pool.AddEndpoint(B, "second");
            pool.UsePolicy(_ => picks);
            pool.UseRateLimiting(limits => limits.UseLogicalPolicy("logical").UseEndpointPolicy("endpoint"));
        }));
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<ILoadBalancingRateLimited<string>>();
        var pool = provider.GetRequiredService<IEndpointPool<string>>();

        using(var lease = (await quota.AcquireAsync("tenant", new LoadBalancingContext(), Cancellation)).Lease)
            Assert.Equal(A, lease?.EndpointId);
        Assert.Equal(new[] { A }, picks.Picks);

        var denied = await quota.AcquireAsync("tenant", new LoadBalancingContext(), Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.LogicalDenied, denied.Outcome);
        Assert.NotNull(denied.LogicalRejection);
        Assert.Null(denied.Lease);
        // No reselection after a global (logical) refusal.
        Assert.Equal(new[] { A }, picks.Picks);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public async Task EndpointRefusalReleasesTheLeaseAndMayReselectWhileExhaustionStops() {
        var picks = new FirstPolicy();
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate =>
            rate.AddPolicy("endpoint", policy => policy.UseTokenBucket(1, Window)));
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => {
            pool.AddEndpoint(A, "first");
            pool.AddEndpoint(B, "second");
            pool.UsePolicy(_ => picks);
            pool.UseRateLimiting(limits => limits.UseEndpointPolicy("endpoint"));
        }));
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<ILoadBalancingRateLimited<string>>();
        var pool = provider.GetRequiredService<IEndpointPool<string>>();

        using(var first = (await quota.AcquireAsync(new LoadBalancingContext(), Cancellation)).Lease)
            Assert.Equal(A, first?.EndpointId);

        var second = await quota.AcquireAsync(new LoadBalancingContext(), Cancellation);
        using(second.Lease) {
            Assert.Equal(LoadBalancingRateLimitOutcome.Acquired, second.Outcome);
            Assert.Equal(B, second.Lease?.EndpointId);
        }
        Assert.Equal(new[] { A, A, B }, picks.Picks);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));

        var exhausted = await quota.AcquireAsync(new LoadBalancingContext(), Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.EndpointDenied, exhausted.Outcome);
        Assert.NotNull(exhausted.EndpointRejection);
        Assert.Null(exhausted.Lease);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public async Task TypedLogicalAndEndpointPolicyReferencesUseTheirOwnRequestTypes() {
        var picks = new FirstPolicy();
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy<LogicalRequest>(policy => policy.UseTokenBucket(1, Window));
            rate.AddPolicy<EndpointRequest>(policy => policy
                .PartitionBy(request => request.Id.Value).UseTokenBucket(1, Window));
        });
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => {
            pool.AddEndpoint(A, "first");
            pool.AddEndpoint(B, "second");
            pool.UsePolicy(_ => picks);
            pool.UseRateLimiting(limits => limits
                .UseLogicalPolicy<LogicalRequest>(context => new((string)context.State!))
                .UseEndpointPolicy<EndpointRequest>((_, id) => new(id)));
        }));
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<ILoadBalancingRateLimited<string>>();

        var context = new LoadBalancingContext { State = "tenant" };
        using((await quota.AcquireAsync(context, Cancellation)).Lease) { }
        Assert.Equal(new[] { A }, picks.Picks);
        var logicalDenied = await quota.AcquireAsync(context, Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.LogicalDenied, logicalDenied.Outcome);
        Assert.Equal(new[] { A }, picks.Picks);
    }

    [Fact]
    public async Task WorkloadDenialSelectsNoEndpointAndLeaseDisposalReleasesThePermit() {
        // Existing LogicalDenialReturnsBeforeEndpointSelection covers the logical slot, not the workload concurrency slot.
        var picks = new FirstPolicy();
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate =>
            rate.AddConcurrencyPolicy<WorkloadRequest>(policy => policy.PartitionBy(x => x.Tenant).MaxConcurrency(1)));
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => {
            pool.AddEndpoint(A, "first");
            pool.AddEndpoint(B, "second");
            pool.UsePolicy(_ => picks);
            pool.UseRateLimiting(limits => limits
                .UseConcurrencyPolicy<WorkloadRequest>(context => new((string)context.State!)));
        }));
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<ILoadBalancingRateLimited<string>>();
        var context = new LoadBalancingContext { State = "tenant" };

        var first = await quota.AcquireAsync(context, Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.Acquired, first.Outcome);
        Assert.Equal(A, first.Lease?.EndpointId);
        var denied = await quota.AcquireAsync(context, Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.WorkloadDenied, denied.Outcome);
        Assert.Equal(RateLimitRejectionReason.ConcurrencyLimitReached, denied.WorkloadRejection?.Reason);
        Assert.Equal(new[] { A }, picks.Picks);

        first.Lease!.Dispose();
        first.Lease.Dispose();
        var afterRelease = await quota.AcquireAsync(context, Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.Acquired, afterRelease.Outcome);
        afterRelease.Lease!.Dispose();
    }

    [Fact]
    public async Task LogicalDenialReleasesTheWorkloadPermit() {
        // WorkloadDenialSelectsNoEndpointAndLeaseDisposalReleasesThePermit covers workload denial,
        // not workload release when the later logical policy refuses.
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy("logical-release", policy => policy.UseTokenBucket(1, Window));
            rate.AddConcurrencyPolicy<WorkloadRequest>(policy => policy.PartitionBy(x => x.Tenant).MaxConcurrency(1));
        });
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => {
            pool.AddEndpoint(A, "only");
            pool.UsePolicy(_ => new FirstPolicy());
            pool.UseRateLimiting(limits => limits
                .UseLogicalPolicy("logical-release")
                .UseConcurrencyPolicy<WorkloadRequest>(context => new((string)context.State!)));
        }));
        using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var quota = provider.GetRequiredService<ILoadBalancingRateLimited<string>>();
        var context = new LoadBalancingContext { State = "tenant" };
        Assert.True((await limiter.TryAcquireAsync("logical-release", "tenant", 1, Cancellation)).IsAllowed);

        Assert.Equal(LoadBalancingRateLimitOutcome.LogicalDenied,
            (await quota.AcquireAsync("tenant", context, Cancellation)).Outcome);
        // If the workload permit leaked on the logical refusal, this would be WorkloadDenied.
        Assert.Equal(LoadBalancingRateLimitOutcome.LogicalDenied,
            (await quota.AcquireAsync("tenant", context, Cancellation)).Outcome);
    }

    [Fact]
    public async Task WorkloadTenantPartitionIsSharedAcrossPoolsWhileOtherTenantsRemainIndependent() {
        // Existing TwoUriPoolsKeepIndependentQuotasForTheSameEndpointIdAndPolicyName covers endpoint quotas, not workload tenant partitions.
        // The workload limiter is one typed policy: a tenant is shared across pools, while different tenants stay independent.
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate =>
            rate.AddConcurrencyPolicy<WorkloadRequest>(policy => policy.PartitionBy(x => x.Tenant).MaxConcurrency(1)));
        services.AddLoadBalancing(lb => {
            lb.AddKeyedPool<string>("first", pool => {
                pool.AddEndpoint(A, "shared");
                pool.UsePolicy(_ => new FirstPolicy());
                pool.UseRateLimiting(limits => limits
                    .UseConcurrencyPolicy<WorkloadRequest>(context => new((string)context.State!)));
            });
            lb.AddKeyedPool<string>("second", pool => {
                pool.AddEndpoint(A, "shared");
                pool.UsePolicy(_ => new FirstPolicy());
                pool.UseRateLimiting(limits => limits
                    .UseConcurrencyPolicy<WorkloadRequest>(context => new((string)context.State!)));
            });
        });
        using var provider = services.BuildServiceProvider();
        var first = provider.GetRequiredKeyedService<ILoadBalancingRateLimited<string>>("first");
        var second = provider.GetRequiredKeyedService<ILoadBalancingRateLimited<string>>("second");
        var tenantA = new LoadBalancingContext { State = "tenant-a" };
        var tenantB = new LoadBalancingContext { State = "tenant-b" };

        var held = await first.AcquireAsync(tenantA, Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.Acquired, held.Outcome);
        var otherTenant = await second.AcquireAsync(tenantB, Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.Acquired, otherTenant.Outcome);
        var sameTenantOtherPool = await second.AcquireAsync(tenantA, Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.WorkloadDenied, sameTenantOtherPool.Outcome);

        held.Lease!.Dispose();
        otherTenant.Lease!.Dispose();
    }

    [Fact]
    public async Task MixedWorkloadPolicyComposesWithEndpointQuotaAndReleasesPermitsOnDenial() {
        // AcquireAsyncPath_EndpointDenialReleasesTheLogicalConcurrencyPermit covers the logical permit;
        // this covers the workload permit and the non-refundable time debit of a mixed policy.
        bool deny = true;
        var endpoint = new RecordingAlgorithm(_ => deny);
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy<MixedRequest>(policy => policy
                .PartitionBy(x => x.Tenant).MaxConcurrency(1).UseTokenBucket(2, Window));
            rate.AddPolicy("mixed-endpoint", policy => policy.UseAlgorithm(_ => endpoint));
        });
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => {
            pool.AddEndpoint(A, "only");
            pool.UsePolicy(_ => new FirstPolicy());
            pool.UseRateLimiting(limits => limits
                .UseWorkloadPolicy<MixedRequest>(context => new((string)context.State!))
                .UseEndpointPolicy("mixed-endpoint"));
        }));
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<ILoadBalancingRateLimited<string>>();
        var context = new LoadBalancingContext { State = "tenant" };

        var denied = await quota.AcquireAsync(context, Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.EndpointDenied, denied.Outcome);
        Assert.Null(denied.Lease);

        deny = false;
        var acquired = await quota.AcquireAsync(context, Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.Acquired, acquired.Outcome);
        // The acquired lease holds the workload permit: a concurrent request cannot enter.
        var concurrent = await quota.AcquireAsync(context, Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.WorkloadDenied, concurrent.Outcome);
        Assert.Equal(RateLimitRejectionReason.ConcurrencyLimitReached, concurrent.WorkloadRejection?.Reason);
        acquired.Lease!.Dispose();

        // Both admitted attempts spent one time token, including the endpoint-denied first attempt.
        var exhausted = await quota.AcquireAsync(context, Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.WorkloadDenied, exhausted.Outcome);
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded, exhausted.WorkloadRejection?.Reason);
    }

    [Fact]
    public async Task AcquireAsyncPath_ChargesLogicalOnceAcrossTwoEndpointAttempts() {
        // Characterization of ILoadBalancingRateLimited.AcquireAsync; EndpointRefusalReleasesTheLeaseAndMayReselectWhileExhaustionStops covers the lease side.
        var services = new ServiceCollection();
        var endpoint = new RecordingAlgorithm(deny: key => key.EndsWith(":a", StringComparison.Ordinal));
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy("logical", policy => policy.UseTokenBucket(2, Window));
            rate.AddPolicy("endpoint", policy => policy.UseAlgorithm(_ => endpoint));
        });
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => {
            pool.AddEndpoint(A, "first");
            pool.AddEndpoint(B, "second");
            pool.UsePolicy(_ => new FirstPolicy());
            pool.UseRateLimiting(limits => limits.UseLogicalPolicy("logical").UseEndpointPolicy("endpoint"));
        }));
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<ILoadBalancingRateLimited<string>>();
        var logical = Assert.IsAssignableFrom<IRateLimitHeadroom>(
            provider.GetRequiredService<IRateLimiter>().GetPolicy("logical"));

        var result = await quota.AcquireAsync("tenant", new LoadBalancingContext(), Cancellation);

        Assert.Equal(LoadBalancingRateLimitOutcome.Acquired, result.Outcome);
        Assert.Equal(B, result.Lease?.EndpointId);
        // One logical request debited the tenant bucket once, not once per endpoint attempt.
        Assert.Equal(1, (await logical.PeekAsync("tenant", Cancellation)).Remaining);
        Assert.Equal(2, endpoint.Keys.Count);
        Assert.EndsWith(":a", endpoint.Keys[0], StringComparison.Ordinal);
        Assert.EndsWith(":b", endpoint.Keys[1], StringComparison.Ordinal);
        result.Lease!.Dispose();
    }

    [Fact]
    public async Task AcquireAsyncPath_EndpointDenialReleasesTheLogicalConcurrencyPermit() {
        // Characterization of ILoadBalancingRateLimited.AcquireAsync; EndpointRefusalReleasesTheLeaseAndMayReselectWhileExhaustionStops covers the lease side.
        var services = new ServiceCollection();
        int endpointCalls = 0;
        var endpoint = new RecordingAlgorithm(deny: _ => endpointCalls++ == 0);
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy<LogicalRequest>(policy => policy.MaxConcurrency(1));
            rate.AddPolicy("endpoint", policy => policy.UseAlgorithm(_ => endpoint));
        });
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => {
            pool.AddEndpoint(A, "only");
            pool.UsePolicy(_ => new FirstPolicy());
            pool.UseRateLimiting(limits => limits
                .UseLogicalPolicy<LogicalRequest>(context => new((string)context.State!))
                .UseEndpointPolicy("endpoint"));
        }));
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<ILoadBalancingRateLimited<string>>();
        var context = new LoadBalancingContext { State = "tenant" };

        var denied = await quota.AcquireAsync(context, Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.EndpointDenied, denied.Outcome);
        Assert.Null(denied.Lease);

        // The logical permit is released when endpoint admission refuses, so the next request can enter.
        var acquired = await quota.AcquireAsync(context, Cancellation);
        Assert.Equal(LoadBalancingRateLimitOutcome.Acquired, acquired.Outcome);
        Assert.Equal(A, acquired.Lease?.EndpointId);
        acquired.Lease!.Dispose();
    }

    [Fact]
    public async Task RetryKeepsOneLogicalDebitAcrossTwoIndependentEndpointDebits() {
        // Existing ComposedNamedQuotaChargesLogicalOnce... covers one endpoint attempt, not a retry that charges two endpoints under one logical debit.
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy("logical-retry", policy => policy.UseTokenBucket(2, Window));
            rate.AddPolicy("endpoint-retry", policy => policy.UseTokenBucket(1, Window));
        });
        await using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();
        const string poolId = "retry-pool";
        var pool = new EndpointPool<string>([new(A, "first"), new(B, "second")],
            new EndpointPoolOptions { RequireExternalCapacity = true });
        var executor = new NamedEndpointRateLimitedExecutor<string>(
            new(pool, new FirstPolicy(), new(poolId), new GrantingCapacity()), limiter, "endpoint-retry");
        int attempts = 0;
        var logical = Assert.IsAssignableFrom<IRateLimitHeadroom>(limiter.GetPolicy("logical-retry"));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => executor.ExecuteWithLogicalQuotaAsync(
            "logical-retry", "tenant", 1, default, new("invalid-deadline"), TimeSpan.Zero,
            static (_, _) => throw new InvalidOperationException("Invalid deadline cannot dispatch."),
            new LoadBalancingRetryPolicy<int>(maxAttempts: 2, TimeSpan.Zero), Cancellation).AsTask());
        Assert.Equal(2, (await logical.PeekAsync("tenant", Cancellation)).Remaining);

        var result = await executor.ExecuteWithLogicalQuotaAsync(
            "logical-retry", "tenant", 1, default, new("retry-attempt"), TimeSpan.FromSeconds(30),
            (_, _) => ValueTask.FromResult(new LoadBalancingWorkResult<int>(
                ++attempts, replaySafety: LoadBalancingReplaySafety.ReplaySafe)),
            new LoadBalancingRetryPolicy<int>(maxAttempts: 2, TimeSpan.Zero), Cancellation);

        var execution = Assert.IsType<LoadBalancingExecutionResult<int>>(result.Value);
        Assert.Equal(2, execution.Value);
        Assert.Equal(2, attempts);
        Assert.Equal(1, (await logical.PeekAsync("tenant", Cancellation)).Remaining);
        var endpoint = Assert.IsAssignableFrom<IRateLimitHeadroom>(limiter.GetPolicy("endpoint-retry"));
        string prefix = $"wiaoj-lb:endpoint:v1:{poolId.Length}:{poolId}";
        Assert.Equal(0, (await endpoint.PeekAsync(prefix + A.Value, Cancellation)).Remaining);
        Assert.Equal(0, (await endpoint.PeekAsync(prefix + B.Value, Cancellation)).Remaining);
        Assert.Equal(0, Assert.Single(pool.Endpoints, state => state.Id == A).InFlight);
        Assert.Equal(0, Assert.Single(pool.Endpoints, state => state.Id == B).InFlight);
    }

    [Fact]
    public async Task ExecuteWithLogicalQuotaReportsEndpointDenialAndReleasesTheLease() {
        // Existing EndpointQuotaExceptionIsPreservedAndAuthorityRefusalNeverDebits covers the endpoint-only executor, not the logical+retry overload.
        var services = new ServiceCollection();
        var endpoint = new RecordingAlgorithm(_ => true);
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy("logical-denial", policy => policy.UseTokenBucket(2, Window));
            rate.AddPolicy("endpoint-denial", policy => policy.UseAlgorithm(_ => endpoint));
        });
        await using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var pool = new EndpointPool<string>([new(A, "only")], new EndpointPoolOptions { RequireExternalCapacity = true });
        var executor = new NamedEndpointRateLimitedExecutor<string>(
            new(pool, new FirstPolicy(), new("denial-pool"), new GrantingCapacity()), limiter, "endpoint-denial");
        int dispatched = 0;

        var result = await executor.ExecuteWithLogicalQuotaAsync(
            "logical-denial", "tenant", 1, default, new("endpoint-denial"), TimeSpan.FromSeconds(30),
            (_, _) => ValueTask.FromResult(new LoadBalancingWorkResult<int>(++dispatched)),
            new LoadBalancingRetryPolicy<int>(maxAttempts: 2, TimeSpan.Zero), Cancellation);

        Assert.IsType<EndpointRateLimitRejected>(result.Value);
        Assert.Equal(0, dispatched);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
        // The endpoint refusal does not refund the confirmed logical debit.
        var logical = Assert.IsAssignableFrom<IRateLimitHeadroom>(limiter.GetPolicy("logical-denial"));
        Assert.Equal(1, (await logical.PeekAsync("tenant", Cancellation)).Remaining);
    }

    [Fact]
    public async Task RetryStopsAfterANonReplaySafeResult() {
        // Existing RetryKeepsOneLogicalDebitAcrossTwoIndependentEndpointDebits only covers a replay-safe result.
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy("logical-noreplay", policy => policy.UseTokenBucket(2, Window));
            rate.AddPolicy("endpoint-noreplay", policy => policy.UseTokenBucket(1, Window));
        });
        await using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();
        const string poolId = "noreplay-pool";
        var pool = new EndpointPool<string>([new(A, "first"), new(B, "second")],
            new EndpointPoolOptions { RequireExternalCapacity = true });
        var executor = new NamedEndpointRateLimitedExecutor<string>(
            new(pool, new FirstPolicy(), new(poolId), new GrantingCapacity()), limiter, "endpoint-noreplay");
        int attempts = 0;

        var result = await executor.ExecuteWithLogicalQuotaAsync(
            "logical-noreplay", "tenant", 1, default, new("noreplay-attempt"), TimeSpan.FromSeconds(30),
            (_, _) => ValueTask.FromResult(new LoadBalancingWorkResult<int>(
                ++attempts, replaySafety: LoadBalancingReplaySafety.NotReplayable)),
            new LoadBalancingRetryPolicy<int>(maxAttempts: 2, TimeSpan.Zero), Cancellation);

        Assert.Equal(1, Assert.IsType<LoadBalancingExecutionResult<int>>(result.Value).Value);
        Assert.Equal(1, attempts);
        var logical = Assert.IsAssignableFrom<IRateLimitHeadroom>(limiter.GetPolicy("logical-noreplay"));
        Assert.Equal(1, (await logical.PeekAsync("tenant", Cancellation)).Remaining);
        var endpoint = Assert.IsAssignableFrom<IRateLimitHeadroom>(limiter.GetPolicy("endpoint-noreplay"));
        string prefix = $"wiaoj-lb:endpoint:v1:{poolId.Length}:{poolId}";
        Assert.Equal(0, (await endpoint.PeekAsync(prefix + A.Value, Cancellation)).Remaining);
        Assert.Equal(1, (await endpoint.PeekAsync(prefix + B.Value, Cancellation)).Remaining);
    }

    [Fact]
    public async Task RetryDelayCannotOutliveTheOperationDeadline() {
        // Existing RetryKeepsOneLogicalDebitAcrossTwoIndependentEndpointDebits uses a zero delay and never reaches the backoff.
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy("logical-delay", policy => policy.UseTokenBucket(2, Window));
            rate.AddPolicy("endpoint-delay", policy => policy.UseTokenBucket(1, Window));
        });
        await using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();
        const string poolId = "delay-pool";
        var pool = new EndpointPool<string>([new(A, "first"), new(B, "second")],
            new EndpointPoolOptions { RequireExternalCapacity = true });
        var executor = new NamedEndpointRateLimitedExecutor<string>(
            new(pool, new FirstPolicy(), new(poolId), new GrantingCapacity()), limiter, "endpoint-delay");
        int attempts = 0;
        long started = Stopwatch.GetTimestamp();

        var result = await executor.ExecuteWithLogicalQuotaAsync(
            "logical-delay", "tenant", 1, default, new("delay-attempt"), TimeSpan.FromMilliseconds(100),
            (_, _) => ValueTask.FromResult(new LoadBalancingWorkResult<int>(
                ++attempts, replaySafety: LoadBalancingReplaySafety.ReplaySafe)),
            new LoadBalancingRetryPolicy<int>(maxAttempts: 2, TimeSpan.FromSeconds(30)), Cancellation);

        Assert.Equal(LoadBalancingExecutionStatus.DeadlineExceeded,
            Assert.IsType<LoadBalancingExecutionResult<int>>(result.Value).Status);
        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(5));
        Assert.Equal(1, attempts);
        var logical = Assert.IsAssignableFrom<IRateLimitHeadroom>(limiter.GetPolicy("logical-delay"));
        Assert.Equal(1, (await logical.PeekAsync("tenant", Cancellation)).Remaining);
        var endpoint = Assert.IsAssignableFrom<IRateLimitHeadroom>(limiter.GetPolicy("endpoint-delay"));
        string prefix = $"wiaoj-lb:endpoint:v1:{poolId.Length}:{poolId}";
        Assert.Equal(0, (await endpoint.PeekAsync(prefix + A.Value, Cancellation)).Remaining);
        Assert.Equal(1, (await endpoint.PeekAsync(prefix + B.Value, Cancellation)).Remaining);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SubMillisecondRemainingReturnsDeadlineAndCancellationKeepsPrecedence(bool callerCancels) {
        // Existing invalid-deadline coverage only checks a zero timeout; it does not cover a positive sub-millisecond remainder.
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy("logical-short", policy => policy.UseTokenBucket(2, Window));
            rate.AddPolicy("endpoint-short", policy => policy.UseTokenBucket(1, Window));
        });
        await using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var pool = new EndpointPool<string>([new(A, "only")], new EndpointPoolOptions { RequireExternalCapacity = true });
        var executor = new NamedEndpointRateLimitedExecutor<string>(
            new(pool, new FirstPolicy(), new("short-pool"), new GrantingCapacity()),
            limiter, "endpoint-short", new AdvanceOnceClock(TimeSpan.FromMilliseconds(1.5)));
        using var caller = new CancellationTokenSource();
        if(callerCancels) await caller.CancelAsync();

        var task = executor.ExecuteWithLogicalQuotaAsync(
            "logical-short", "tenant", 1, default, new("short-attempt"), TimeSpan.FromMilliseconds(2),
            (_, _) => ValueTask.FromResult(new LoadBalancingWorkResult<int>(1)),
            new LoadBalancingRetryPolicy<int>(maxAttempts: 2, TimeSpan.Zero), caller.Token).AsTask();

        if(callerCancels) {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        } else {
            Assert.Equal(LoadBalancingExecutionStatus.DeadlineExceeded,
                Assert.IsType<LoadBalancingExecutionResult<int>>((await task).Value).Status);
        }
        var logical = Assert.IsAssignableFrom<IRateLimitHeadroom>(limiter.GetPolicy("logical-short"));
        Assert.Equal(2, (await logical.PeekAsync("tenant", Cancellation)).Remaining);
    }

    [Fact]
    public void ConflictingReferencesAreRejectedWithoutAddingDescriptors() {
        var services = new ServiceCollection();
        var builder = services.AddLoadBalancing();
        builder.AddKeyedPool<string>("orders", pool => {
            Assert.Equal("orders", pool.ServiceKey);
            ILoadBalancingEndpointBuilder<string>? endpointBuilder = null;
            Func<LoadBalancingContext, LogicalRequest> workload = _ => new("tenant");
            pool.AddEndpoint("a", "first", endpoint => {
                endpointBuilder = endpoint;
                endpoint.UseRateLimiting(limits => {
                    Assert.Equal("orders", limits.ServiceKey);
                    Assert.Equal(A, limits.EndpointId);
                    limits.UseEndpointPolicy("endpoint-a");
                });
            });
            pool.UseRateLimiting(limits => {
                Assert.Equal("orders", limits.ServiceKey);
                Assert.Null(limits.EndpointId);
                limits.UseLogicalPolicy("logical-one");
                limits.UseEndpointPolicy("endpoint-one");
                limits.UseConcurrencyPolicy(workload);
            });

            var before = services.ToArray();
            Assert.Throws<InvalidOperationException>(() =>
                pool.UseRateLimiting(limits => limits.UseLogicalPolicy("logical-two")));
            Assert.Equal(before, services.ToArray());
            Assert.Throws<InvalidOperationException>(() =>
                pool.UseRateLimiting(limits => limits.UseEndpointPolicy("endpoint-two")));
            Assert.Equal(before, services.ToArray());
            Assert.Throws<InvalidOperationException>(() =>
                pool.UseRateLimiting(limits => limits.UseLogicalPolicy<LogicalRequest>(_ => new("tenant"))));
            Assert.Equal(before, services.ToArray());
            Assert.Throws<InvalidOperationException>(() =>
                endpointBuilder!.UseRateLimiting(limits => limits.UseEndpointPolicy("endpoint-b")));
            Assert.Equal(before, services.ToArray());
            Assert.Throws<InvalidOperationException>(() =>
                endpointBuilder!.UseRateLimiting(limits => limits.UseLogicalPolicy("pool-only")));
            Assert.Equal(before, services.ToArray());
            Assert.Throws<InvalidOperationException>(() =>
                pool.UseRateLimiting(limits => limits.UseConcurrencyPolicy<LogicalRequest>(_ => new("other"))));
            Assert.Equal(before, services.ToArray());
            var endpointWorkload = Assert.Throws<InvalidOperationException>(() =>
                endpointBuilder!.UseRateLimiting(limits => limits.UseConcurrencyPolicy(workload)));
            Assert.Contains("workload concurrency", endpointWorkload.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(before, services.ToArray());

            // Repeating the exact reference is a no-op.
            pool.UseRateLimiting(limits => limits.UseLogicalPolicy("logical-one").UseEndpointPolicy("endpoint-one")
                .UseConcurrencyPolicy(workload));
            Assert.Equal(before, services.ToArray());
        });
    }

    [Fact]
    public async Task CancellationAfterEndpointPermitIsGranted_ReleasesThePermit() {
        // No existing test cancels between the endpoint limiter granting and the post-acquire check.
        var services = new ServiceCollection();
        using var stop = new CancellationTokenSource();
        var permit = new CountingPermit();
        services.AddSingleton<IRequestLimiter<EndpointRequest>>(new CancelingLimiter(stop, permit));
        services.AddLoadBalancing(lb => lb.AddPool<string>(pool => {
            pool.AddEndpoint(A, "only");
            pool.UsePolicy(_ => new FirstPolicy());
            pool.UseRateLimiting(limits => limits
                .UseEndpointPolicy<EndpointRequest>((_, id) => new(id)));
        }));
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<ILoadBalancingRateLimited<string>>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            quota.AcquireAsync(new LoadBalancingContext(), stop.Token).AsTask());

        Assert.Equal(1, permit.DisposeCount);
    }

    private sealed class CountingPermit : IConcurrencyPermit {
        private int _disposed;
        public int DisposeCount => Volatile.Read(ref this._disposed);
        public void Dispose() => Interlocked.Increment(ref this._disposed);
    }

    private sealed class CancelingLimiter(CancellationTokenSource stop, IConcurrencyPermit permit) : IRequestLimiter<EndpointRequest> {
        public ValueTask<ConcurrencyAcquisition> TryAcquireAsync(EndpointRequest request, int cost = 1,
            CancellationToken cancellationToken = default) {
            stop.Cancel();
            return ValueTask.FromResult(new ConcurrencyAcquisition(permit));
        }

        public int PruneIdle() => 0;
    }

    private sealed class GrantingCapacity : ILoadBalancingCapacityProvider {
        public ValueTask<LoadBalancingCapacityResult> ReserveAsync(LoadBalancingCapacityRequest request,
            CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(LoadBalancingCapacityResult.Granted(new Reservation()));
        }

        private sealed class Reservation : IAsyncDisposable {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class AdvanceOnceClock(TimeSpan step) : TimeProvider {
        private long _now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() {
            long value = _now;
            _now += step.Ticks;
            return value;
        }
    }

    private sealed class RecordingAlgorithm(Func<string, bool> deny) : IRateLimitAlgorithm {
        internal List<string> Keys { get; } = [];

        public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost,
            CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            Keys.Add(key);
            return ValueTask.FromResult(deny(key)
                ? RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(1))
                : RateLimitDecision.Allowed());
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
}
