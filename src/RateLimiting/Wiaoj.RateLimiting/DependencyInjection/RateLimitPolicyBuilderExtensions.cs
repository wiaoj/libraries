using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.DistributedCounter;
using Wiaoj.Preconditions;
using Wiaoj.RateLimiting.DependencyInjection;

#pragma warning disable IDE0130 // Namespace does not match folder structure - The public builder contract lives in the package root namespace; only its implementation is grouped under DependencyInjection.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Extension methods for configuring built-in algorithms and resilience decorators on <see cref="IRateLimitPolicyBuilder"/>.
/// </summary>
public static class RateLimitPolicyBuilderExtensions {

    /// <summary>Registers an algorithm that owns its admission: no decorator wraps it and composition cannot reuse it.</summary>
    /// <remarks>Use when an in-flight debit may commit without a reply; a decorator cannot synthesize an
    /// admission for that operation. Throws <see cref="NotSupportedException"/> when the builder cannot
    /// provide this invariant, and <see cref="InvalidOperationException"/> when the policy is not top-level named.</remarks>
    /// <param name="builder">The policy builder.</param>
    /// <param name="factory">The algorithm factory delegate.</param>
    /// <returns>The policy builder instance for chaining.</returns>
    public static IRateLimitPolicyBuilder UseNonComposableAlgorithm(
        this IRateLimitPolicyBuilder builder, Func<IServiceProvider, IRateLimitAlgorithm> factory) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(factory);

        if(builder is not INonComposableRateLimitPolicyBuilder nonComposable)
            throw new NotSupportedException("This builder cannot protect an algorithm from policy decorators.");

        return nonComposable.UseNonComposableAlgorithm(factory);
    }

    /// <summary>Chooses how the policy handles a classified counter-store failure. Unguarded policies propagate it.</summary>
    /// <remarks>For fail-open or fail-closed, call after selecting a store-backed algorithm and before adding
    /// decorators that do not expose its store boundary. Does not retry a debit or use a local quota.</remarks>
    public static IRateLimitPolicyBuilder OnStoreFailure(this IRateLimitPolicyBuilder builder,
        StoreFailureBehavior behavior, Predicate<Exception> isStoreFailure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(isStoreFailure);
        if(behavior == StoreFailureBehavior.Propagate) return builder;
        if(behavior is not (StoreFailureBehavior.FailOpen or StoreFailureBehavior.FailClosed))
            throw new ArgumentOutOfRangeException(nameof(behavior));

        string policyName = builder.PolicyName;
        var decideFailure = StoreFailureDecisions.Create(policyName, null, behavior, isStoreFailure);
        return builder.AddDecorator((_, inner) => StoreFailurePolicyRateLimiter.Create(inner, policyName, decideFailure));
    }

    /// <summary>
    /// Enables Fail-Open resilience on this policy. If the underlying storage fails, requests are allowed through.
    /// </summary>
    /// <param name="builder">The policy builder.</param>
    /// <returns>The policy builder instance for chaining.</returns>
    public static IRateLimitPolicyBuilder WithFailOpen(this IRateLimitPolicyBuilder builder) {
        Preca.ThrowIfNull(builder);
        return builder.AddDecorator(static (sp, inner) => {
            ILogger<ResilientRateLimiter> logger = sp.GetService<ILogger<ResilientRateLimiter>>()
                ?? NullLogger<ResilientRateLimiter>.Instance;
            return new ResilientRateLimiter(inner, logger);
        });
    }

    /// <summary>Bounds asynchronous store waits and allows requests during a shared store cooldown.</summary>
    /// <param name="builder">The policy builder.</param>
    /// <param name="guard">The shared guard that classifies store failures.</param>
    /// <returns>The policy builder instance for chaining.</returns>
    public static IRateLimitPolicyBuilder WithStoreFailureGuard(
        this IRateLimitPolicyBuilder builder, RateLimitStoreGuard guard) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(guard);
        string policy = builder.PolicyName;
        return builder.AddDecorator((_, inner) => guard.Protect(inner, policy));
    }

    /// <summary>
    /// Enables in-memory L1 negative caching to short-circuit denied requests without querying remote storage.
    /// </summary>
    /// <param name="builder">The policy builder.</param>
    /// <returns>The policy builder instance for chaining.</returns>
    public static IRateLimitPolicyBuilder WithNegativeCaching(this IRateLimitPolicyBuilder builder) =>
        builder.WithNegativeCaching(NegativeCacheRateLimiter.DefaultMaxEntries);

    /// <summary>Enables L1 denial caching with a fixed maximum number of entries per limiter.</summary>
    /// <param name="builder">The policy builder.</param>
    /// <param name="maxEntries">Positive maximum number of cached denials.</param>
    /// <returns>The policy builder instance for chaining.</returns>
    public static IRateLimitPolicyBuilder WithNegativeCaching(this IRateLimitPolicyBuilder builder, int maxEntries) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNegativeOrZero(maxEntries);
        return builder.AddDecorator((sp, inner) => {
            TimeProvider timeProvider = sp.GetRequiredService<TimeProvider>();
            ILogger<NegativeCacheRateLimiter> logger = sp.GetService<ILogger<NegativeCacheRateLimiter>>()
                ?? NullLogger<NegativeCacheRateLimiter>.Instance;
            return new NegativeCacheRateLimiter(inner, timeProvider, logger, maxEntries);
        });
    }

    /// <summary>
    /// Configures a fixed-window algorithm backed by distributed counters.
    /// </summary>
    public static IRateLimitPolicyBuilder UseFixedWindow(
        this IRateLimitPolicyBuilder builder,
        int limit,
        TimeSpan window) {
        Preca.ThrowIfNull(builder);
        EnsureImmediateCounter(builder);

        return UseCounterAlgorithm(builder, sp => {
            IDistributedCounterFactory factory = sp.GetRequiredService<IDistributedCounterFactory>();
            ILogger<FixedWindowRateLimiter> logger = sp.GetService<ILogger<FixedWindowRateLimiter>>()
                ?? NullLogger<FixedWindowRateLimiter>.Instance;
            return new FixedWindowRateLimiter(factory, builder.PolicyName, limit, window, logger);
        });
    }

    /// <summary>
    /// Configures a weighted sliding-window algorithm backed by distributed counters.
    /// </summary>
    public static IRateLimitPolicyBuilder UseSlidingWindow(
        this IRateLimitPolicyBuilder builder,
        int limit,
        TimeSpan window) {
        Preca.ThrowIfNull(builder);
        EnsureImmediateCounter(builder);

        return UseCounterAlgorithm(builder, sp => {
            IDistributedCounterFactory factory = sp.GetRequiredService<IDistributedCounterFactory>();
            TimeProvider timeProvider = sp.GetRequiredService<TimeProvider>();
            ILogger<SlidingWindowRateLimiter> logger = sp.GetService<ILogger<SlidingWindowRateLimiter>>()
                ?? NullLogger<SlidingWindowRateLimiter>.Instance;
            return new SlidingWindowRateLimiter(factory, builder.PolicyName, limit, window, timeProvider, logger);
        });
    }

    /// <summary>
    /// Configures a Generic Cell Rate Algorithm (GCRA) backed by distributed counters with atomic CAS.
    /// </summary>
    public static IRateLimitPolicyBuilder UseGcra(
        this IRateLimitPolicyBuilder builder,
        int limit,
        TimeSpan period) {
        Preca.ThrowIfNull(builder);
        EnsureImmediateCounter(builder);

        return UseCounterAlgorithm(builder, sp => {
            IDistributedCounterFactory factory = sp.GetRequiredService<IDistributedCounterFactory>();
            TimeProvider timeProvider = sp.GetRequiredService<TimeProvider>();
            ILogger<GcraRateLimiter> logger = sp.GetService<ILogger<GcraRateLimiter>>()
                ?? NullLogger<GcraRateLimiter>.Instance;
            return new GcraRateLimiter(factory, builder.PolicyName, builder.PolicyName, limit, period, timeProvider, logger);
        });
    }

    /// <summary>
    /// Configures an in-memory token bucket algorithm.
    /// </summary>
    public static IRateLimitPolicyBuilder UseTokenBucket(
        this IRateLimitPolicyBuilder builder,
        int capacity,
        TimeSpan window) {
        Preca.ThrowIfNull(builder);

        return builder.UseAlgorithm(sp => {
            TimeProvider timeProvider = sp.GetRequiredService<TimeProvider>();
            ILogger<TokenBucketRateLimiter> logger = sp.GetService<ILogger<TokenBucketRateLimiter>>()
                ?? NullLogger<TokenBucketRateLimiter>.Instance;
            return new TokenBucketRateLimiter(capacity, window, timeProvider, logger);
        });
    }

    /// <summary>
    /// Configures an in-memory exact sliding-window log algorithm.
    /// </summary>
    public static IRateLimitPolicyBuilder UseSlidingWindowLog(
        this IRateLimitPolicyBuilder builder,
        int limit,
        TimeSpan window) {
        Preca.ThrowIfNull(builder);

        return builder.UseAlgorithm(sp => {
            TimeProvider timeProvider = sp.GetRequiredService<TimeProvider>();
            ILogger<SlidingWindowLogRateLimiter> logger = sp.GetService<ILogger<SlidingWindowLogRateLimiter>>()
                ?? NullLogger<SlidingWindowLogRateLimiter>.Instance;
            return new SlidingWindowLogRateLimiter(limit, window, timeProvider, logger);
        });
    }

    /// <summary>Configures an exact sliding-window log with a hard bound on retained keys.</summary>
    /// <param name="builder">The policy builder.</param>
    /// <param name="limit">The maximum cost within the rolling window.</param>
    /// <param name="window">The duration of the rolling window.</param>
    /// <param name="maxTrackedKeys">Positive maximum number of retained logs. New keys are rejected while full.</param>
    /// <returns>The policy builder.</returns>
    public static IRateLimitPolicyBuilder UseSlidingWindowLog(this IRateLimitPolicyBuilder builder, int limit,
        TimeSpan window, int maxTrackedKeys) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNegativeOrZero(maxTrackedKeys);
        return builder.UseAlgorithm(sp => {
            var timeProvider = sp.GetRequiredService<TimeProvider>();
            var logger = sp.GetService<ILogger<SlidingWindowLogRateLimiter>>() ?? NullLogger<SlidingWindowLogRateLimiter>.Instance;
            return new SlidingWindowLogRateLimiter(limit, window, maxTrackedKeys, timeProvider, logger, builder.PolicyName);
        });
    }

    /// <summary>
    /// Configures an in-memory leaky-bucket queue traffic shaping algorithm.
    /// </summary>
    public static IRateLimitPolicyBuilder UseLeakyBucketQueue(
        this IRateLimitPolicyBuilder builder,
        int capacity,
        TimeSpan period) {
        Preca.ThrowIfNull(builder);

        return builder.UseAlgorithm(sp => {
            TimeProvider timeProvider = sp.GetRequiredService<TimeProvider>();
            ILogger<LeakyBucketQueueRateLimiter> logger = sp.GetService<ILogger<LeakyBucketQueueRateLimiter>>()
                ?? NullLogger<LeakyBucketQueueRateLimiter>.Instance;
            return new LeakyBucketQueueRateLimiter(capacity, period, timeProvider, logger);
        });
    }

    /// <summary>Configures a leaky-bucket queue with an opt-in bound on retained queue states.</summary>
    /// <param name="builder">The policy builder.</param>
    /// <param name="capacity">The maximum backlog before requests are rejected.</param>
    /// <param name="period">How long a full backlog takes to drain.</param>
    /// <param name="maxTrackedKeys">Positive maximum tracked keys, including detached queues with pending waits.</param>
    /// <returns>The policy builder.</returns>
    public static IRateLimitPolicyBuilder UseLeakyBucketQueue(this IRateLimitPolicyBuilder builder, int capacity,
        TimeSpan period, int maxTrackedKeys) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNegativeOrZero(maxTrackedKeys);
        return builder.UseAlgorithm(sp => {
            var timeProvider = sp.GetRequiredService<TimeProvider>();
            var logger = sp.GetService<ILogger<LeakyBucketQueueRateLimiter>>() ?? NullLogger<LeakyBucketQueueRateLimiter>.Instance;
            return new LeakyBucketQueueRateLimiter(capacity, period, maxTrackedKeys, timeProvider, logger, builder.PolicyName);
        });
    }

    /// <summary>
    /// Configures a custom rate limiting algorithm implementation from dependency injection.
    /// </summary>
    public static IRateLimitPolicyBuilder UseAlgorithm<TAlgorithm>(this IRateLimitPolicyBuilder builder)
        where TAlgorithm : class, IRateLimitAlgorithm {
        Preca.ThrowIfNull(builder);
        return builder.UseAlgorithm(static sp => ActivatorUtilities.GetServiceOrCreateInstance<TAlgorithm>(sp));
    }

    /// <summary>
    /// Configures a multi-tier composite rate limiting policy by evaluating multiple algorithms in sequence.
    /// All configured tiers must permit the request for it to be allowed.
    /// </summary>
    /// <param name="builder">The policy builder.</param>
    /// <param name="tierConfigurators">The sequence of child policy configurations representing each tier.</param>
    /// <returns>The policy builder instance for fluent chaining.</returns>
    public static IRateLimitPolicyBuilder UseComposite(
        this IRateLimitPolicyBuilder builder,
        params Action<IRateLimitPolicyBuilder>[] tierConfigurators) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(tierConfigurators);

        if(tierConfigurators.Length == 0) {
            throw new ArgumentException("At least one rate limiting tier must be configured for a composite policy.", nameof(tierConfigurators));
        }

        // Tiers are configured and validated now, while the service collection is still writable.
        // Deferring this into the algorithm factory would run tier configuration after the provider is built.
        Func<IServiceProvider, IRateLimitAlgorithm>[] tierFactories = new Func<IServiceProvider, IRateLimitAlgorithm>[tierConfigurators.Length];
        bool requiresCounterFactory = false;
        HashSet<string> tierCounterNames = new(StringComparer.Ordinal);

        for(int i = 0; i < tierConfigurators.Length; i++) {
            Action<IRateLimitPolicyBuilder> configureTier = tierConfigurators[i]
                ?? throw new ArgumentException("A composite tier configurator cannot be null.", nameof(tierConfigurators));

            // Creates a sub-builder for each tier sharing the same policy namespace
            RateLimitPolicyBuilder tierBuilder = new(builder.Services, $"{builder.PolicyName}:tier_{i + 1}");
            configureTier(tierBuilder);
            tierFactories[i] = tierBuilder.Build();
            requiresCounterFactory |= tierBuilder.RequiresCounterFactory;
            tierCounterNames.UnionWith(tierBuilder.CounterNames);
        }

        builder.UseAlgorithm(sp => {
            IRateLimitAlgorithm[] algorithms = new IRateLimitAlgorithm[tierFactories.Length];
            for(int i = 0; i < tierFactories.Length; i++) {
                algorithms[i] = tierFactories[i](sp);
            }

            ILogger<CompositeRateLimiter> logger = sp.GetService<ILogger<CompositeRateLimiter>>()
                ?? NullLogger<CompositeRateLimiter>.Instance;

            return new CompositeRateLimiter(algorithms, logger);
        });

        if(requiresCounterFactory && builder is RateLimitPolicyBuilder builtIn) {
            builtIn.RequireCounterFactory();
            builtIn.CounterNames.UnionWith(tierCounterNames);
        }

        return builder;
    }

    /// <summary>
    /// Configures this rate limit policy to use a dedicated keyed storage instance from dependency injection (e.g. a specific Redis cluster).
    /// </summary>
    /// <remarks>Call after selecting the counter-backed algorithm. Counter options are applied with
    /// <c>Configure</c>; the last storage call for a policy wins.</remarks>
    /// <param name="builder">The policy builder.</param>
    /// <param name="serviceKey">The keyed service identifier for the storage.</param>
    /// <returns>The policy builder instance for fluent chaining.</returns>
    public static IRateLimitPolicyBuilder UseKeyedStorage(
        this IRateLimitPolicyBuilder builder,
        object serviceKey) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(serviceKey);

        return ConfigureCounterStorage(builder, configuration => configuration.UseKeyedStorage(serviceKey));
    }

    /// <summary>
    /// Configures this rate limit policy to use a custom storage implementation type resolved from dependency injection.
    /// </summary>
    /// <remarks>Call after selecting the counter-backed algorithm. Counter options are applied with
    /// <c>Configure</c>; the last storage call for a policy wins.</remarks>
    /// <typeparam name="TStorage">The type of counter storage.</typeparam>
    /// <param name="builder">The policy builder.</param>
    /// <returns>The policy builder instance for fluent chaining.</returns>
    public static IRateLimitPolicyBuilder UseStorage<TStorage>(
        this IRateLimitPolicyBuilder builder) where TStorage : ICounterStorage {
        Preca.ThrowIfNull(builder);

        return ConfigureCounterStorage(builder, configuration => configuration.UseStorage<TStorage>());
    }

    /// <summary>
    /// Configures this rate limit policy to use a custom storage factory delegate.
    /// </summary>
    /// <remarks>Call after selecting the counter-backed algorithm. Counter options are applied with
    /// <c>Configure</c>; the last storage call for a policy wins.</remarks>
    /// <param name="builder">The policy builder.</param>
    /// <param name="factory">The storage factory delegate.</param>
    /// <returns>The policy builder instance for fluent chaining.</returns>
    public static IRateLimitPolicyBuilder UseStorage(
        this IRateLimitPolicyBuilder builder,
        Func<IServiceProvider, ICounterStorage> factory) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(factory);

        return ConfigureCounterStorage(builder, configuration => configuration.UseStorage(factory));
    }

    private static IRateLimitPolicyBuilder ConfigureCounterStorage(
        IRateLimitPolicyBuilder builder, Action<CounterConfiguration> configure) {
        if(builder is RateLimitPolicyBuilder builtIn) {
            builtIn.ConfigureCounterStorage(configure);
            return builder;
        }

        // A foreign builder cannot share the policy's deferred storage slot; configure it directly.
        builder.Services.Configure<DistributedCounterOptions>(options =>
            options.AddImmediateCounter(builder.PolicyName, configure));
        return builder;
    }

    private static IRateLimitPolicyBuilder UseCounterAlgorithm(
        IRateLimitPolicyBuilder builder, Func<IServiceProvider, IRateLimitAlgorithm> factory) =>
        builder is RateLimitPolicyBuilder builtIn ? builtIn.UseCounterAlgorithm(factory) : builder.UseAlgorithm(factory);

    private static void EnsureImmediateCounter(IRateLimitPolicyBuilder builder) {
        if(builder is RateLimitPolicyBuilder builtIn) {
            builtIn.EnsureImmediateCounter();
            return;
        }

        // A foreign builder has no deferred slot, so register the same counter configuration directly.
        builder.Services.Configure<DistributedCounterOptions>(options => {
            options.Registrations.TryGetValue(builder.PolicyName, out CounterConfiguration? existing);
            CounterConfiguration? previous = existing?.DeepClone();
            options.AddImmediateCounter(builder.PolicyName, configuration => {
                if(previous?.StorageKey is { } key) configuration.UseKeyedStorage(key);
                else if(previous?.StorageFactory is { } factory) configuration.UseStorage(factory);
                else if(previous?.StorageType is { } type) {
                    // No UseStorage(Type) overload exists on CounterConfiguration.
                    configuration.StorageType = type;
                }
            });
        });
    }
}