using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Wiaoj.RateLimiting.Internal;
using Wiaoj.DistributedCounter;

namespace Wiaoj.RateLimiting.Tests.Unit.DependencyInjection;

[Trait("Category", "Unit")]
[Trait("Component", "DependencyInjection")]
[Trait("Feature", "CounterRegistration")]
public sealed class CounterRegistrationTests {
    [Fact]
    public void Startup_names_named_and_default_policies_missing_a_factory() {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting().ValidateCounterPoliciesOnStart()
            .AddPolicy("login", p => p.UseFixedWindow(2, TimeSpan.FromMinutes(1)))
            .UseDefaultPolicy(p => p.UseGcra(2, TimeSpan.FromMinutes(1)));
        using ServiceProvider provider = services.BuildServiceProvider();
        var error = Assert.Throws<OptionsValidationException>(() => ValidateStartup(provider));
        Assert.Contains("IDistributedCounterFactory", error.Message);
        Assert.Contains("'login'", error.Message);
        Assert.Contains("the default policy", error.Message);
    }

    [Fact]
    public void Startup_names_policy_missing_stock_factory_storage() {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting()
            .AddPolicy("minute", p => p.UseSlidingWindow(2, TimeSpan.FromMinutes(1)));
        services.AddWiaojRateLimiting().ConfigureCounters(_ => { });
        using ServiceProvider provider = services.BuildServiceProvider();
        var error = Assert.Throws<OptionsValidationException>(() => ValidateStartup(provider));
        Assert.Contains("ICounterStorage", error.Message);
        Assert.Contains("'minute'", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Counter_configuration_uses_the_same_existing_in_process_pipeline(bool fluent) {
        ServiceCollection services = new();
        var builder = services.AddWiaojRateLimiting()
            .AddPolicy("login", p => p.UseFixedWindow(1, TimeSpan.FromMinutes(1)));
        if(fluent) Assert.Same(builder, builder.ConfigureCounters(c => c.UseInMemory()));
        else {
            services.AddDistributedCounter(c => c.UseInMemory());
            Assert.Same(builder, builder.ValidateCounterPoliciesOnStart());
        }
        using ServiceProvider provider = services.BuildServiceProvider();
        ValidateStartup(provider);

        IRateLimiter limiter = provider.GetRequiredService<IRateLimiter>();
        CancellationToken ct = TestContext.Current.CancellationToken;
        Assert.True((await limiter.TryAcquireAsync("login", "x", ct)).IsAllowed);
        Assert.False((await limiter.TryAcquireAsync("login", "x", ct)).IsAllowed);
        Assert.Single(services, static s => s.ServiceType == typeof(ICounterStorage));
    }

    [Fact]
    public async Task Replaced_counter_policy_and_token_only_default_need_no_counter() {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting().AddPolicy("x", p => p.UseFixedWindow(1, TimeSpan.FromMinutes(1)));
        services.AddWiaojRateLimiting().ValidateCounterPoliciesOnStart()
            .AddPolicy("x", p => p.UseTokenBucket(1, TimeSpan.FromMinutes(1)))
            .UseDefaultPolicy(p => p.UseFixedWindow(1, TimeSpan.FromMinutes(1)))
            .UseDefaultPolicy(p => p.UseTokenBucket(1, TimeSpan.FromMinutes(1)));
        using ServiceProvider provider = services.BuildServiceProvider();
        ValidateStartup(provider);
        Assert.Null(provider.GetService<IDistributedCounterFactory>());
        IRateLimiter limiter = provider.GetRequiredService<IRateLimiter>();
        Assert.True((await limiter.TryAcquireAsync("x", "client", TestContext.Current.CancellationToken)).IsAllowed);
    }

    [Fact]
    public void External_factory_is_not_activated_or_required_to_use_stock_storage() {
        ServiceCollection services = new();
        services.AddDistributedCounter(); // The later custom registration wins for the factory interface.
        services.AddWiaojRateLimiting().ValidateCounterPoliciesOnStart().AddPolicy("external", p => p.UseFixedWindow(1, TimeSpan.FromMinutes(1)));
        int factoryCalls = 0;
        services.AddSingleton<IDistributedCounterFactory>(_ => {
            factoryCalls++;
            throw new InvalidOperationException("Factory must not be activated at startup.");
        });
        using ServiceProvider provider = services.BuildServiceProvider();
        ValidateStartup(provider);
        Assert.Equal(0, factoryCalls);
        Assert.Null(provider.GetService<ICounterStorage>());
    }

    [Fact]
    public void Keyed_registration_is_checked_without_activating_storage_or_echoing_key() {
        const string key = "named-storage";
        ServiceCollection services = new();
        services.AddWiaojRateLimiting().ConfigureCounters(c => c.UseInMemory())
            .AddPolicy("keyed", p => p.UseFixedWindow(1, TimeSpan.FromMinutes(1)).UseKeyedStorage(key));
        using(ServiceProvider missing = services.BuildServiceProvider()) {
            var error = Assert.Throws<OptionsValidationException>(() => ValidateStartup(missing));
            Assert.Contains("'keyed'", error.Message);
            Assert.Contains("keyed ICounterStorage", error.Message);
            Assert.DoesNotContain(key, error.Message);
        }

        services.AddKeyedSingleton<ICounterStorage>(key, static (_, _) =>
            throw new InvalidOperationException("Storage must not be activated at startup."));
        using ServiceProvider registered = services.BuildServiceProvider();
        ValidateStartup(registered);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Repeated_or_overlapping_configuration_fails_without_overwriting_storage(bool external) {
        ServiceCollection services = new();
        IRateLimitingBuilder builder = services.AddWiaojRateLimiting();
        if(external) services.AddDistributedCounter(c => c.UseInMemory());
        else builder.ConfigureCounters(c => c.UseInMemory());

        var original = Assert.Single(services, static s => s.ServiceType == typeof(ICounterStorage));
        Assert.Throws<InvalidOperationException>(() => builder.ConfigureCounters(_ =>
            throw new Exception("Duplicate callback must not be called.")));
        Assert.Same(original, Assert.Single(services, static s => s.ServiceType == typeof(ICounterStorage)));
    }

    [Fact]
    public void Startup_checks_each_provider_snapshot_after_collection_mutation() {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting().ValidateCounterPoliciesOnStart().AddPolicy("snapshot", p => p.UseFixedWindow(1, TimeSpan.FromMinutes(1)));
        using ServiceProvider missingFactory = services.BuildServiceProvider();

        services.AddWiaojRateLimiting().ConfigureCounters(_ => { });
        using ServiceProvider missingStorage = services.BuildServiceProvider();

        services.AddSingleton<ICounterStorage>(_ => throw new InvalidOperationException("Do not activate storage."));
        using ServiceProvider configured = services.BuildServiceProvider();

        Assert.Contains("IDistributedCounterFactory",
            Assert.Throws<OptionsValidationException>(() => ValidateStartup(missingFactory)).Message);
        Assert.Contains("ICounterStorage",
            Assert.Throws<OptionsValidationException>(() => ValidateStartup(missingStorage)).Message);
        services.Clear();
        ValidateStartup(configured);
    }

    [Fact]
    public async Task Standalone_stock_factory_reports_missing_storage_at_policy_activation() {
        ServiceCollection services = new();
        services.AddDistributedCounter();
        services.AddWiaojRateLimiting().AddPolicy("stock", p => p.UseFixedWindow(1, TimeSpan.FromMinutes(1)));
        using ServiceProvider provider = services.BuildServiceProvider();
        ValidateStartup(provider);
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await limiter.TryAcquireAsync("stock", "client", TestContext.Current.CancellationToken));
        Assert.Contains("ICounterStorage", error.Message);
        Assert.Contains("AddDistributedCounter", error.Message);
    }

    [Fact]
    public async Task Generic_host_fails_before_serving_a_counter_policy() {
        var hostBuilder = Host.CreateApplicationBuilder();
        hostBuilder.Services.AddWiaojRateLimiting(options =>
            options.ValidateCounterPoliciesOnStart().AddPolicy("hosted", policy => policy.UseFixedWindow(1, TimeSpan.FromMinutes(1))));
        using IHost host = hostBuilder.Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("'hosted'", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generic_host_leaves_existing_custom_limiter_registrations_unchanged(bool registeredFirst) {
        var hostBuilder = Host.CreateApplicationBuilder();
        var limiter = new CustomLimiter();
        if(registeredFirst) hostBuilder.Services.AddSingleton<IRateLimiter>(limiter);
        hostBuilder.Services.AddWiaojRateLimiting(options =>
            options.AddPolicy("unused", policy => policy.UseFixedWindow(1, TimeSpan.FromMinutes(1))));
        if(!registeredFirst) hostBuilder.Services.AddSingleton<IRateLimiter>(limiter);

        using IHost host = hostBuilder.Build();
        CancellationToken ct = TestContext.Current.CancellationToken;
        await host.StartAsync(ct);
        Assert.Same(limiter, host.Services.GetRequiredService<IRateLimiter>());
        Assert.Null(host.Services.GetService<IDistributedCounterFactory>());
        await host.StopAsync(ct);
    }

    private sealed class CustomLimiter : IRateLimiter {
        public ValueTask<RateLimitDecision> TryAcquireAsync(string policyName, string key, int cost,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IRateLimitAlgorithm GetPolicy(string policyName) => throw new NotSupportedException();
    }

    [Fact]
    public void Composite_tier_counter_policy_is_validated_at_startup() {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting().ValidateCounterPoliciesOnStart()
            .AddPolicy("composite", p => p.UseComposite(tier => tier.UseFixedWindow(2, TimeSpan.FromMinutes(1))));
        using ServiceProvider provider = services.BuildServiceProvider();
        var error = Assert.Throws<OptionsValidationException>(() => ValidateStartup(provider));
        Assert.Contains("'composite:tier_1'", error.Message);
    }

    [Fact]
    public void Composite_tier_keyed_storage_is_validated() {
        const string key = "missing-tier-storage";
        ServiceCollection services = new();
        services.AddWiaojRateLimiting().ConfigureCounters(counters => counters.UseInMemory())
            .AddPolicy("composite", p => p.UseComposite(
                tier => tier.UseFixedWindow(2, TimeSpan.FromMinutes(1)).UseKeyedStorage(key)));
        using ServiceProvider provider = services.BuildServiceProvider();

        var error = Assert.Throws<OptionsValidationException>(() => ValidateStartup(provider));

        Assert.Contains("'composite:tier_1'", error.Message);
        Assert.Contains("keyed ICounterStorage", error.Message);
        Assert.DoesNotContain(key, error.Message);
    }

    [Fact]
    public void Policy_counter_keeps_storage_configured_before_the_policy() {
        ServiceCollection services = new();
        services.Configure<DistributedCounterOptions>(options =>
            options.AddCounter("earlier", configuration => configuration.UseKeyedStorage("earlier-storage")));
        services.AddWiaojRateLimiting().AddPolicy("earlier", p => p.UseFixedWindow(1, TimeSpan.FromMinutes(1)));

        using ServiceProvider provider = services.BuildServiceProvider();
        CounterConfiguration registration =
            provider.GetRequiredService<IOptions<DistributedCounterOptions>>().Value.Registrations["earlier"];

        Assert.Equal(CounterStrategy.Immediate, registration.Strategy);
        Assert.Equal("earlier-storage", registration.StorageKey);
    }

    [Fact]
    public void ReplacingCounterAlgorithmWithinOneCallbackDropsTheCounterRequirement() {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting().ValidateCounterPoliciesOnStart()
            .AddPolicy("x", p => p.UseFixedWindow(1, TimeSpan.FromMinutes(1)).UseTokenBucket(1, TimeSpan.FromMinutes(1)));
        using ServiceProvider provider = services.BuildServiceProvider();

        ValidateStartup(provider);
    }

    [Fact]
    public void ReRegisteringPolicyDoesNotRemoveSeparateTierLikePolicy() {
        ServiceCollection services = new();
        IRateLimitingBuilder builder = services.AddWiaojRateLimiting().ValidateCounterPoliciesOnStart();
        builder.AddPolicy("x:tier_1", p => p.UseFixedWindow(1, TimeSpan.FromMinutes(1)));
        builder.AddPolicy("x", p => p.UseFixedWindow(1, TimeSpan.FromMinutes(1)));
        builder.AddPolicy("x", p => p.UseTokenBucket(1, TimeSpan.FromMinutes(1)));
        using ServiceProvider provider = services.BuildServiceProvider();

        var error = Assert.Throws<OptionsValidationException>(() => ValidateStartup(provider));
        Assert.Contains("'x:tier_1'", error.Message);
    }

    [Fact]
    public void CompositeDefaultPolicyListsItsLabelOnce() {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting().ValidateCounterPoliciesOnStart().UseDefaultPolicy(p => p.UseComposite(
            first => first.UseFixedWindow(1, TimeSpan.FromMinutes(1)),
            second => second.UseFixedWindow(1, TimeSpan.FromMinutes(1))));
        using ServiceProvider provider = services.BuildServiceProvider();

        var error = Assert.Throws<OptionsValidationException>(() => ValidateStartup(provider));
        Assert.Equal(1, error.Message.Split("the default policy", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void ReplacingDefaultPolicyDirectlyClearsTheCounterRequirement() {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting().ValidateCounterPoliciesOnStart()
            .UseDefaultPolicy(p => p.UseFixedWindow(1, TimeSpan.FromMinutes(1)));
        services.Configure<RateLimitingOptions>(options =>
            options.DefaultPolicy = _ => new TokenBucketRateLimiter(1, TimeSpan.FromMinutes(1)));
        using ServiceProvider provider = services.BuildServiceProvider();

        ValidateStartup(provider);
    }

    private static void ValidateStartup(ServiceProvider provider) =>
        _ = provider.GetRequiredService<IOptions<CounterPolicyStartupOptions>>().Value;
}
