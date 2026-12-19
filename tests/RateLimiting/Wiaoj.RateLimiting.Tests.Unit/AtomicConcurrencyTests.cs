using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.RateLimiting.Tests.Unit;

[Trait("Category", "Unit")]
[Trait("Component", "RateLimiting")]
[Trait("Feature", "AtomicConcurrency")]
public sealed class AtomicConcurrencyTests {
    private sealed record Write(string Namespace, int Catalog, string Locale = "tr", bool Pause = false);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IConcurrencyLimiter<Write> Create(Action<IConcurrencyPolicyBuilder<Write>> configure) {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting().AddConcurrencyPolicy(configure);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        return provider.GetRequiredService<IConcurrencyLimiter<Write>>();
    }

    private static IConcurrencyPermit Grant(ConcurrencyAcquisition result) =>
        result is IConcurrencyPermit permit ? permit : throw new InvalidOperationException("Expected admission.");

    private static void Refused(ConcurrencyAcquisition result,
        RateLimitRejectionReason reason = RateLimitRejectionReason.ConcurrencyLimitReached) {
        Assert.True(result is RateLimitRejection { RetryAdvice: null });
        Assert.True(result.TryGetValue(out RateLimitRejection rejection));
        Assert.Equal(reason, rejection.Reason);
    }

    private static void Configure(IConcurrencyPolicyBuilder<Write> root) {
        root.MaxConcurrency(8);
        root.PartitionBy(x => x.Namespace, ns => {
            ns.MaxConcurrency(2, maxActiveKeys: 4);
            ns.PartitionBy(x => (x.Catalog, x.Locale)).MaxConcurrency(1, maxActiveKeys: 8);
        });
    }

    [Fact]
    public void NestedPathsAreIndependentAndEveryCeilingApplies() {
        var limiter = Create(Configure);
        using var a = Grant(limiter.TryAcquire(new("A", 1), Ct));
        Refused(limiter.TryAcquire(new("A", 1), Ct));
        using var b = Grant(limiter.TryAcquire(new("B", 1), Ct));
        using var otherLocale = Grant(limiter.TryAcquire(new("A", 1, "en"), Ct));
        Refused(limiter.TryAcquire(new("A", 2), Ct));
        using var b2 = Grant(limiter.TryAcquire(new("B", 2), Ct));
        using var c = Grant(limiter.TryAcquire(new("C", 1), Ct));
        using var c2 = Grant(limiter.TryAcquire(new("C", 2), Ct));
        using var d = Grant(limiter.TryAcquire(new("D", 1), Ct));
        Refused(limiter.TryAcquire(new("E", 1), Ct), RateLimitRejectionReason.PartitionLimitReached);
        using var d2 = Grant(limiter.TryAcquire(new("D", 2), Ct));
        Refused(limiter.TryAcquire(new("E", 1), Ct));
        a.Dispose();
        using var replacement = Grant(limiter.TryAcquire(new("A", 1), Ct));
    }

    [Fact]
    public void StructuralParentsAndLateSiblingDenialLeaveNoKeyOrPermitBehind() {
        var limiter = Create(root => {
            root.MaxConcurrency(2);
            root.PartitionBy(r => r.Namespace).PartitionBy(r => r.Catalog).MaxConcurrency(1, 2);
            root.PartitionBy(r => r.Locale).MaxConcurrency(1, 2);
        });
        using var first = Grant(limiter.TryAcquire(new("A", 1), Ct));
        Refused(limiter.TryAcquire(new("B", 1), Ct));
        using var second = Grant(limiter.TryAcquire(new("C", 1, "en"), Ct));
        first.Dispose();
        Refused(limiter.TryAcquire(new("C", 1, "de"), Ct));
        using var next = Grant(limiter.TryAcquire(new("B", 1), Ct));
    }

    [Fact]
    public void InvalidOrCanceledSelectionAndWorkExceptionsNeverLeakCapacity() {
        using CancellationTokenSource canceled = new();
        int calls = 0;
        var limiter = Create(root => {
            root.MaxConcurrency(1);
            root.PartitionBy(r => r.Namespace, ns => {
                ns.MaxConcurrency(1, 1);
                ns.PartitionBy(r => {
                    calls++;
                    if(r.Locale == "throw") throw new FormatException();
                    if(r.Locale == "cancel") canceled.Cancel();
                    return r.Locale;
                }).MaxConcurrency(1, 1);
            });
        });
        Assert.Throws<OperationCanceledException>(() => limiter.TryAcquire(new("A", 1), new(true)));
        Assert.Equal(0, calls);
        Assert.Throws<FormatException>(() => limiter.TryAcquire(new("A", 1, "throw"), Ct));
        Assert.Throws<ArgumentException>(() => limiter.TryAcquire(new("A", 1, " "), Ct));
        Assert.Throws<OperationCanceledException>(() => limiter.TryAcquire(new("A", 1, "cancel"), canceled.Token));
        using CancellationTokenSource granted = new();
        Assert.Throws<FormatException>((Action)(() => {
            using var permit = Grant(limiter.TryAcquire(new("B", 2), granted.Token));
            granted.Cancel();
            Refused(limiter.TryAcquire(new("C", 3), Ct));
            throw new FormatException();
        }));
        Assert.Equal(5, calls);
        using var next = Grant(limiter.TryAcquire(new("C", 3), Ct));
    }

    [Fact]
    public void KeyCapAtLastLevelDoesNotReserveAnAncestorKey() {
        var limiter = Create(root => {
            root.PartitionBy(r => r.Namespace).MaxConcurrency(2, 2)
                .PartitionBy(r => r.Catalog).MaxConcurrency(1, 2);
        });
        using var a = Grant(limiter.TryAcquire(new("A", 1), Ct));
        using var held = Grant(limiter.TryAcquire(new("A", 2), Ct));
        Refused(limiter.TryAcquire(new("B", 2), Ct), RateLimitRejectionReason.PartitionLimitReached);
        a.Dispose();
        using var c = Grant(limiter.TryAcquire(new("C", 3), Ct));
    }

    [Fact]
    public void DisposalUsesTheOriginalPathWithoutReevaluatingSelectors() {
        string selected = "first";
        var limiter = Create(root => {
            root.MaxConcurrency(1);
            root.PartitionBy(_ => selected).MaxConcurrency(1, 1);
        });
        var original = Grant(limiter.TryAcquire(new("A", 1), Ct));
        selected = "second";
        original.Dispose();
        using var replacement = Grant(limiter.TryAcquire(new("A", 1), Ct));
        original.Dispose();
        Refused(limiter.TryAcquire(new("A", 1), Ct));
    }

    [Fact]
    public async Task PausedLateSelectorCannotExposeAPartialReservation() {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim resume = new();
        var limiter = Create(root => {
            root.MaxConcurrency(2);
            root.PartitionBy(r => r.Namespace).MaxConcurrency(1);
            root.PartitionBy(r => {
                if(r.Pause) {
                    entered.SetResult();
                    if(!resume.Wait(TimeSpan.FromSeconds(10), Ct)) throw new TimeoutException();
                }
                return r.Catalog;
            }).MaxConcurrency(1);
        });
        using var occupied = Grant(limiter.TryAcquire(new("owner", 1), Ct));
        for(int round = 0; round < 50; round++) {
            entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            resume.Reset();
            CancellationToken ct = Ct;
            // The synchronous selector parks here while the controller tries the competing reservation.
            var pending = Task.Factory.StartNew(() => limiter.TryAcquire(new("B", 1, Pause: true), ct),
                ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            try {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                Assert.False(pending.IsCompleted);
                using var competitor = Grant(limiter.TryAcquire(new("B", 2), ct));
            }
            finally {
                resume.Set();
            }
            Refused(await pending.WaitAsync(TimeSpan.FromSeconds(10), Ct));
            using var after = Grant(limiter.TryAcquire(new("B", 2), Ct));
        }
    }

    [Fact]
    public async Task BarrierContentionPeaksAtEightTwoOneAndReclaimsAllKeys() {
        var limiter = Create(Configure);
        for(int round = 0; round < 50; round++) {
            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var requests = Enumerable.Range(0, 32).Select(i => new Write($"{round}-{i % 4}", (i / 4) % 4)).ToArray();
            var attempts = requests.Select(async request => {
                await start.Task;
                return (request, result: limiter.TryAcquire(request, Ct));
            }).ToArray();
            start.SetResult();
            // No permit is released until every contender has observed the same wave.
            var results = await Task.WhenAll(attempts);
            var admitted = results.Where(x => x.result is IConcurrencyPermit).ToArray();
            Assert.Equal(8, admitted.Length);
            Assert.Equal(4, admitted.GroupBy(x => x.request.Namespace).Count());
            Assert.All(admitted.GroupBy(x => x.request.Namespace), group => Assert.Equal(2, group.Count()));
            Assert.All(admitted.GroupBy(x => x.request), group => Assert.Single(group));
            foreach(var attempt in results.Where(x => x.result is RateLimitRejection)) Refused(attempt.result);
            await Parallel.ForAsync(0, 32, Ct, (index, _) => {
                Grant(admitted[index % 8].result).Dispose();
                return ValueTask.CompletedTask;
            });
        }
    }

    [Fact]
    public void CompletedTreesAreSealedAndRejectExcessDepthOrWidth() {
        IConcurrencyPartitionBuilder<Write>? saved = null;
        Create(p => saved = p.PartitionBy(x => x.Namespace).MaxConcurrency(1));
        Assert.Throws<InvalidOperationException>(() => saved!.PartitionBy(x => x.Locale));
        Assert.Throws<InvalidOperationException>(() => Create(p => {
            var scope = p.PartitionBy(x => x.Namespace);
            for(int i = 0; i < 8; i++) scope = scope.PartitionBy(x => x.Locale);
            scope.MaxConcurrency(1);
        }));
        Assert.Throws<InvalidOperationException>(() => Create(p => {
            for(int i = 0; i < 64; i++) p.PartitionBy(x => x.Locale).MaxConcurrency(1);
        }));
    }
}
