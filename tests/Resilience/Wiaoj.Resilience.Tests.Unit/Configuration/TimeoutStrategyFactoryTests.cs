using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Resilience.Tests.Unit.Configuration;

public sealed class TimeoutStrategyFactoryTests {
    private sealed class PaymentPolicy;

    [Fact]
    public void Create_ResolvesNamedAndTypedLookupsToOneStrategy_AndKeepsOtherPoliciesSeparate() {
        ServiceCollection services = new();
        services.AddWiaojResilience()
            .AddTimeoutPolicy(nameof(PaymentPolicy), _ => new FixedTimeoutStrategy(TimeSpan.FromSeconds(1)))
            .AddTimeoutPolicy("other", _ => new FixedTimeoutStrategy(TimeSpan.FromSeconds(1)));

        using ServiceProvider provider = services.BuildServiceProvider();
        ITimeoutStrategyFactory factory = provider.GetRequiredService<ITimeoutStrategyFactory>();

        ITimeoutStrategy named = factory.Create(nameof(PaymentPolicy));
        Assert.Same(named, factory.Create<PaymentPolicy>());
        Assert.NotSame(named, factory.Create("other"));
        Assert.Throws<InvalidOperationException>(() => factory.Create("missing"));
    }

    [Fact]
    public void Create_ReusesTheDefaultForAllUnregisteredNames() {
        ServiceCollection services = new();
        services.AddWiaojResilience()
            .UseDefaultTimeoutPolicy(_ => new FixedTimeoutStrategy(TimeSpan.FromSeconds(1)));

        using ServiceProvider provider = services.BuildServiceProvider();
        ITimeoutStrategyFactory factory = provider.GetRequiredService<ITimeoutStrategyFactory>();

        Assert.Same(factory.Create("first"), factory.Create("second"));
    }

    [Fact]
    public async Task Create_InitializesTheNamedPolicyOnceAcrossConcurrentRequests() {
        ServiceCollection services = new();
        int calls = 0;
        services.AddWiaojResilience()
            .AddTimeoutPolicy("shared", _ => {
                Interlocked.Increment(ref calls);
                return new FixedTimeoutStrategy(TimeSpan.FromSeconds(1));
            });

        using ServiceProvider provider = services.BuildServiceProvider();
        ITimeoutStrategyFactory factory = provider.GetRequiredService<ITimeoutStrategyFactory>();
        CancellationToken ct = TestContext.Current.CancellationToken;
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ITimeoutStrategy>[] lookups = Enumerable.Range(0, 32).Select(_ => Task.Run(async () => {
            await start.Task.WaitAsync(ct);
            return factory.Create("shared");
        }, ct)).ToArray();

        start.SetResult();
        ITimeoutStrategy[] strategies = await Task.WhenAll(lookups);
        Assert.Equal(1, calls);
        Assert.All(strategies, strategy => Assert.Same(strategies[0], strategy));
    }

    [Fact]
    public void Create_CanRecoverWhenPolicyInitializationFails() {
        ServiceCollection services = new();
        int attempts = 0;
        services.AddWiaojResilience().UseDefaultTimeoutPolicy(_ =>
            ++attempts == 1
                ? throw new InvalidOperationException("Temporary setup failure.")
                : new FixedTimeoutStrategy(TimeSpan.FromSeconds(1)));

        using ServiceProvider provider = services.BuildServiceProvider();
        ITimeoutStrategyFactory factory = provider.GetRequiredService<ITimeoutStrategyFactory>();

        Assert.Throws<InvalidOperationException>(() => factory.Create("first"));
        Assert.Same(factory.Create("second"), factory.Create("third"));
        Assert.Equal(2, attempts);
    }
}
