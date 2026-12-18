using Microsoft.Extensions.DependencyInjection;
using Wiaoj.RateLimiting.DependencyInjection;
using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting;

/// <summary>Registers standalone partitioned policies as default or keyed singletons.</summary>
public static class PartitionedRateLimitingBuilderExtensions {
    /// <summary>Starts the default policy. The tree is validated at first resolution.</summary>
    public static IPartitionedRateLimitPolicyBuilder<TRequest> AddPartitionedPolicy<TRequest>(
        this IRateLimitingBuilder builder) where TRequest : notnull =>
        Start<TRequest>(builder, null);

    /// <summary>Configures and validates the default policy immediately.</summary>
    public static IRateLimitingBuilder AddPartitionedPolicy<TRequest>(
        this IRateLimitingBuilder builder, Action<IPartitionedRateLimitPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Start(builder, null, configure);
        return builder;
    }

    /// <summary>Configures the default policy once from singleton-safe dependencies.</summary>
    public static IRateLimitingBuilder AddPartitionedPolicy<TRequest>(
        this IRateLimitingBuilder builder, Action<IServiceProvider, IPartitionedRateLimitPolicyBuilder<TRequest>> configure)
        where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        return Configure(builder, null, configure);
    }

    /// <summary>Starts a keyed policy. The tree is validated at first resolution.</summary>
    public static IPartitionedRateLimitPolicyBuilder<TRequest> AddKeyedPartitionedPolicy<TRequest>(
        this IRateLimitingBuilder builder, string name) where TRequest : notnull =>
        Start<TRequest>(builder, StandalonePolicyRegistration<IPartitionedRateLimiter<TRequest>>.Key(name));

    /// <summary>Configures and validates a keyed policy immediately.</summary>
    public static IRateLimitingBuilder AddKeyedPartitionedPolicy<TRequest>(
        this IRateLimitingBuilder builder, string name, Action<IPartitionedRateLimitPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Start(builder, StandalonePolicyRegistration<IPartitionedRateLimiter<TRequest>>.Key(name), configure);
        return builder;
    }

    /// <summary>Configures a keyed policy once from singleton-safe dependencies.</summary>
    public static IRateLimitingBuilder AddKeyedPartitionedPolicy<TRequest>(
        this IRateLimitingBuilder builder, string name, Action<IServiceProvider, IPartitionedRateLimitPolicyBuilder<TRequest>> configure)
        where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        return Configure(builder, StandalonePolicyRegistration<IPartitionedRateLimiter<TRequest>>.Key(name), configure);
    }

    private static IPartitionedRateLimitPolicyBuilder<TRequest> Start<TRequest>(IRateLimitingBuilder builder, string? key,
        Action<IPartitionedRateLimitPolicyBuilder<TRequest>>? configure = null) where TRequest : notnull {
        PartitionedRateLimitPolicyBuilder<TRequest> policy = new();
        PartitionRule<TRequest, BucketSettings>[]? rules = null;
        StandalonePolicyRegistration<IPartitionedRateLimiter<TRequest>>.Register(builder, key,
            provider => Create<TRequest>(key, rules ?? policy.Build(), provider),
            configure is null ? null : () => {
                configure(policy);
                rules = policy.Build();
            });
        return policy;
    }

    private static IRateLimitingBuilder Configure<TRequest>(IRateLimitingBuilder builder, string? key,
        Action<IServiceProvider, IPartitionedRateLimitPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        StandalonePolicyRegistration<IPartitionedRateLimiter<TRequest>>.Register(builder, key, provider => {
            PartitionedRateLimitPolicyBuilder<TRequest> policy = new();
            configure(provider, policy);
            return Create<TRequest>(key, policy.Build(), provider);
        });
        return builder;
    }

    private static IPartitionedRateLimiter<TRequest> Create<TRequest>(string? key, PartitionRule<TRequest, BucketSettings>[] rules,
        IServiceProvider provider) where TRequest : notnull =>
        new PartitionedRateLimiter<TRequest>(key ?? RequestType<TRequest>.StorageName, rules,
            provider.GetRequiredService<TimeProvider>(), key ?? RequestType<TRequest>.ShortName);
}
