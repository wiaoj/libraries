using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.RateLimiting.Tests.Unit.DependencyInjection;

[Trait("Category", "Unit")]
[Trait("Component", "RateLimiting")]
[Trait("Feature", "NonComposablePolicies")]
public sealed class NonComposablePolicyTests {

    private sealed class NoopAlgorithm : IRateLimitAlgorithm {
        public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(RateLimitDecision.Allowed());
    }

    [Fact]
    public void TheDefaultPolicyCannotHostANonComposableAlgorithm() {
        ServiceCollection services = new();

        services.AddWiaojRateLimiting(rate =>
            Assert.Throws<InvalidOperationException>(() =>
                rate.UseDefaultPolicy(policy => policy.UseNonComposableAlgorithm(_ => new NoopAlgorithm()))));
    }

    [Fact]
    public void ADecoratorOnANonComposablePolicyIsRejectedWhenOptionsResolve() {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        services.AddWiaojRateLimiting(rate => rate.AddPolicy("non-composable", policy => policy
            .UseNonComposableAlgorithm(_ => new NoopAlgorithm())
            .WithFailOpen()));

        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<IOptions<RateLimitingOptions>>().Value);
    }

    [Fact]
    public void ANonComposablePolicyWithoutDecoratorsResolvesItsAlgorithm() {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        services.AddWiaojRateLimiting(rate => rate.AddPolicy("non-composable",
            policy => policy.UseNonComposableAlgorithm(_ => new NoopAlgorithm())));

        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<NoopAlgorithm>(provider.GetRequiredService<IRateLimiter>().GetPolicy("non-composable"));
    }
}
