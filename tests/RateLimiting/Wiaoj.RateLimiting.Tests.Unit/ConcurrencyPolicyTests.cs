using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.RateLimiting.Tests.Unit;

[Trait("Category", "Unit")]
[Trait("Component", "RateLimiting")]
[Trait("Feature", "ConcurrencyPolicy")]
public sealed class ConcurrencyPolicyTests {
    private sealed record Request(string Tenant, int Catalog = 1, string Locale = "en");
    private sealed record Settings(int Capacity);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ServiceProvider Create(Action<IConcurrencyPolicyBuilder<Request>> configure) {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting().AddConcurrencyPolicy(configure);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private static IConcurrencyLimiter<Request> Resolve(IServiceProvider provider) =>
        provider.GetRequiredService<IConcurrencyLimiter<Request>>();

    private static IConcurrencyPermit Granted(ConcurrencyAcquisition result) =>
        result is IConcurrencyPermit permit ? permit : throw new InvalidOperationException("Expected a permit.");

    private static void Refused(ConcurrencyAcquisition result, RateLimitRejectionReason expected) {
        Assert.False(result.TryGetValue(out IConcurrencyPermit? _));
        Assert.True(result.TryGetValue(out RateLimitRejection rejection));
        Assert.Equal(expected, rejection.Reason);
        Assert.Null(rejection.RetryAdvice?.Delay);
    }

    [Fact]
    public void RootSharesOneLimitAcrossRequestsAndScopesButNotProviders() {
        ServiceCollection services = new();
        var rate = services.AddWiaojRateLimiting();
        rate.AddConcurrencyPolicy<Request>().MaxConcurrency(1);
        rate.AddPartitionedPolicy<Request>(p => p.UseTokenBucket(1, TimeSpan.FromMinutes(1)));
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var limiter = Resolve(provider);
        Assert.Same(limiter, Resolve(scope.ServiceProvider));
        using var first = Granted(limiter.TryAcquire(new("A"), Ct));
        Refused(limiter.TryAcquire(new("B"), Ct), RateLimitRejectionReason.ConcurrencyLimitReached);
        using var second = services.BuildServiceProvider();
        using var independent = Granted(Resolve(second).TryAcquire(new("A"), Ct));
        Assert.NotNull(provider.GetRequiredService<IPartitionedRateLimiter<Request>>());
    }

    [Fact]
    public void ActiveKeyCapKeepsLiveKeysUntilLastReleaseAndIgnoresDuplicateDisposal() {
        using var provider = Create(p => p.PartitionBy(r => r.Tenant, child => child.MaxConcurrency(2, 1)));
        var limiter = Resolve(provider);
        var result = limiter.TryAcquire(new("A"), Ct);
        var copy = result;
        var first = Granted(result);
        Assert.Same(first, Granted(copy));
        using var second = Granted(limiter.TryAcquire(new("A"), Ct));
        Refused(limiter.TryAcquire(new("A"), Ct), RateLimitRejectionReason.ConcurrencyLimitReached);
        Refused(limiter.TryAcquire(new("B"), Ct), RateLimitRejectionReason.PartitionLimitReached);
        first.Dispose();
        Granted(copy).Dispose();
        Refused(limiter.TryAcquire(new("B"), Ct), RateLimitRejectionReason.PartitionLimitReached);
        second.Dispose();
        using var replacement = Granted(limiter.TryAcquire(new("B"), Ct));
        Refused(limiter.TryAcquire(new("A"), Ct), RateLimitRejectionReason.PartitionLimitReached);
        Refused(default, RateLimitRejectionReason.Unspecified);
    }

    [Fact]
    public void NestedActiveKeysAreReclaimedOnlyAfterTheLastChildReleaseAcrossRepeatedRounds() {
        for(int round = 0; round < 50; round++) {
            using var provider = Create(p => {
                p.MaxConcurrency(8);
                p.PartitionBy(r => r.Tenant, tenant => {
                    tenant.MaxConcurrency(10, maxActiveKeys: 2);
                    tenant.PartitionBy(r => r.Catalog, child => child.MaxConcurrency(1, maxActiveKeys: 4));
                });
            });
            var limiter = Resolve(provider);
            var first = Granted(limiter.TryAcquire(new("A", 1), Ct));
            var second = Granted(limiter.TryAcquire(new("A", 2), Ct));
            var third = Granted(limiter.TryAcquire(new("B", 3), Ct));
            Refused(limiter.TryAcquire(new("C", 4), Ct), RateLimitRejectionReason.PartitionLimitReached);

            first.Dispose();
            // A still owns the second child, so its empty branch must not be reclaimed yet.
            Refused(limiter.TryAcquire(new("C", 4), Ct), RateLimitRejectionReason.PartitionLimitReached);
            second.Dispose();
            using var fourth = Granted(limiter.TryAcquire(new("C", 4), Ct));
            third.Dispose();
            using var fifth = Granted(limiter.TryAcquire(new("D", 5), Ct));
        }
    }

    [Fact]
    public void TupleKeysValidateBeforeGrantAndExceptionsReleaseTheSlot() {
        using var provider = Create(p => p.PartitionBy(r => (r.Catalog, r.Locale)).MaxConcurrency(1, 2));
        var limiter = Resolve(provider);
        Assert.ThrowsAny<ArgumentNullException>(() => limiter.TryAcquire(null!, Ct));
        Assert.ThrowsAny<ArgumentException>(() => limiter.TryAcquire(new("A", 1, " "), Ct));
        Assert.ThrowsAny<ArgumentException>(() => limiter.TryAcquire(new("A", 1, new string('x', 257)), Ct));
        using var en = Granted(limiter.TryAcquire(new("A"), Ct));
        Refused(limiter.TryAcquire(new("B"), Ct), RateLimitRejectionReason.ConcurrencyLimitReached);
        var tr = new Request("A", 1, "tr");
        Assert.Throws<FormatException>((Action)(() => {
            using var permit = Granted(limiter.TryAcquire(tr, Ct));
            throw new FormatException();
        }));
        using var next = Granted(limiter.TryAcquire(tr, Ct));
    }

    [Fact]
    public void CancellationBeforeAndDuringSelectionNeverAdmitsAndAfterGrantDoesNotRelease() {
        using CancellationTokenSource canceled = new();
        int calls = 0;
        using var provider = Create(p => p.PartitionBy(r => {
            calls++;
            if(r.Tenant == "cancel") canceled.Cancel();
            return r.Tenant;
        }).MaxConcurrency(1, 1));
        var limiter = Resolve(provider);
        Assert.Throws<OperationCanceledException>(() => limiter.TryAcquire(new("A"), new(true)));
        Assert.Equal(0, calls);
        Assert.Throws<OperationCanceledException>(() => limiter.TryAcquire(new("cancel"), canceled.Token));
        using CancellationTokenSource active = new();
        var permit = Granted(limiter.TryAcquire(new("A"), active.Token));
        active.Cancel();
        Refused(limiter.TryAcquire(new("A"), Ct), RateLimitRejectionReason.ConcurrencyLimitReached);
        permit.Dispose();
        using var next = Granted(limiter.TryAcquire(new("B"), Ct));
    }

    [Fact]
    public void ConfigurationRejectsInvalidIncompleteOrDuplicateLimits() {
        var rate = new ServiceCollection().AddWiaojRateLimiting();
        void Add(Action<IConcurrencyPolicyBuilder<Request>> configure) => rate.AddConcurrencyPolicy(configure);
        Assert.Throws<InvalidOperationException>(() => Add(_ => { }));
        Assert.Throws<InvalidOperationException>(() => Add(p => p.PartitionBy(r => r.Tenant)));
        Assert.ThrowsAny<ArgumentException>(() => Add(p => p.PartitionBy(r => r)));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => Add(p => p.MaxConcurrency(0)));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => Add(p => p.PartitionBy(r => r.Tenant).MaxConcurrency(1, 0)));
        Assert.Throws<InvalidOperationException>(() => Add(p => p.MaxConcurrency(1).PartitionBy(r => r.Tenant)));
        Assert.Throws<InvalidOperationException>(() => Add(p => p.MaxConcurrency(1).MaxConcurrency(2)));
        Assert.Throws<InvalidOperationException>(() => Add(p => p.PartitionBy(r => r.Tenant).MaxConcurrency(1).MaxConcurrency(2)));
        Add(p => p.MaxConcurrency(1));
        Assert.Throws<InvalidOperationException>(() => rate.AddConcurrencyPolicy<Request>());
        var empty = new ServiceCollection().AddWiaojRateLimiting();
        empty.AddConcurrencyPolicy<Request>();
        using var provider = empty.Services.BuildServiceProvider();
        Assert.Throws<InvalidOperationException>(() => Resolve(provider));
    }

    [Fact]
    public void InvalidRegistrationDoesNotRunConfigurationOrLeakPartialPolicies() {
        var rate = new ServiceCollection().AddWiaojRateLimiting();
        int calls = 0;
        void Configure(IConcurrencyPolicyBuilder<Request> policy) {
            calls++;
            policy.MaxConcurrency(1);
        }
        rate.AddConcurrencyPolicy<Request>(Configure);
        Assert.Throws<InvalidOperationException>(() => rate.AddConcurrencyPolicy<Request>(Configure));
        Assert.Equal(1, calls);
        var retry = new ServiceCollection().AddWiaojRateLimiting();
        Assert.Throws<FormatException>(() => retry.AddConcurrencyPolicy<Request>(p => {
            p.MaxConcurrency(1);
            throw new FormatException();
        }));
        retry.AddConcurrencyPolicy<Request>(Configure);
    }

    [Fact]
    public void ProviderCallbackUsesSingletonsOnceAndHonorsScopeValidation() {
        ServiceCollection services = new();
        services.AddSingleton(new Settings(1));
        services.AddScoped<Request>(_ => new("A"));
        int calls = 0;
        services.AddWiaojRateLimiting()
            .AddConcurrencyPolicy<Request>((sp, p) => {
                calls++;
                p.MaxConcurrency(sp.GetRequiredService<Settings>().Capacity);
            });
        services.AddWiaojRateLimiting().AddConcurrencyPolicy<string>((sp, _) => sp.GetRequiredService<Request>());
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        Assert.Equal(0, calls);
        var limiter = Resolve(scope.ServiceProvider);
        Assert.Same(limiter, Resolve(provider));
        Assert.Equal(1, calls);
        Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IConcurrencyLimiter<string>>());
    }

    [Fact]
    public async Task ConcurrentAcquisitionsAndDuplicateReleasesRespectLimitsUnderKeyChurn() {
        using var provider = Create(p => p.PartitionBy(r => r.Tenant).MaxConcurrency(3, 1));
        var limiter = Resolve(provider);
        for(int round = 0; round < 50; round++) {
            var request = new Request($"tenant-{round}");
            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<ConcurrencyAcquisition>[] contenders = [.. Enumerable.Range(0, 32).Select(async _ => {
                await start.Task;
                return limiter.TryAcquire(request, Ct);
            })];
            start.SetResult();
            var results = await Task.WhenAll(contenders);
            var permits = results.Where(r => r is IConcurrencyPermit).Select(Granted).ToArray();
            Assert.Equal(3, permits.Length);
            foreach(var result in results.Where(r => r is RateLimitRejection)) {
                Refused(result, RateLimitRejectionReason.ConcurrencyLimitReached);
            }
            Refused(limiter.TryAcquire(new("other"), Ct), RateLimitRejectionReason.PartitionLimitReached);
            await Parallel.ForAsync(0, 32, Ct, (_, _) => {
                permits[0].Dispose();
                return ValueTask.CompletedTask;
            });
            using var replacement = Granted(limiter.TryAcquire(request, Ct));
            Refused(limiter.TryAcquire(request, Ct), RateLimitRejectionReason.ConcurrencyLimitReached);
            permits[1].Dispose();
            permits[2].Dispose();
        }
    }
}
