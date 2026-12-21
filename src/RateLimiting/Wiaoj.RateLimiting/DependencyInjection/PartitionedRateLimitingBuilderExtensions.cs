using Microsoft.Extensions.DependencyInjection;
using Wiaoj.RateLimiting.DependencyInjection;
using Wiaoj.RateLimiting.Internal;

#pragma warning disable IDE0130 // Namespace does not match folder structure - The public builder contract lives in the package root namespace; only its implementation is grouped under DependencyInjection.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Registers standalone partitioned policies as unkeyed singletons.</summary>
public static class PartitionedRateLimitingBuilderExtensions {
    /// <summary>Starts the default policy. The tree is validated at first resolution.</summary>
    public static IPartitionedRateLimitPolicyBuilder<TRequest> AddPartitionedPolicy<TRequest>(
        this IRateLimitingBuilder builder) where TRequest : notnull =>
        Start<TRequest>(builder);

    /// <summary>Configures and validates the default policy immediately.</summary>
    public static IRateLimitingBuilder AddPartitionedPolicy<TRequest>(
        this IRateLimitingBuilder builder, Action<IPartitionedRateLimitPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Start(builder, configure);
        return builder;
    }

    /// <summary>Configures the default policy once from singleton-safe dependencies.</summary>
    public static IRateLimitingBuilder AddPartitionedPolicy<TRequest>(
        this IRateLimitingBuilder builder, Action<IServiceProvider, IPartitionedRateLimitPolicyBuilder<TRequest>> configure)
        where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        return Configure(builder, configure);
    }

    private static IPartitionedRateLimitPolicyBuilder<TRequest> Start<TRequest>(IRateLimitingBuilder builder,
        Action<IPartitionedRateLimitPolicyBuilder<TRequest>>? configure = null) where TRequest : notnull {
        PartitionedRateLimitPolicyBuilder<TRequest> policy = new();
        PartitionRule<TRequest, BucketSettings>[]? rules = null;
        StandalonePolicyRegistration<IPartitionedRateLimiter<TRequest>>.Register(builder,
            provider => Create<TRequest>(rules ?? policy.Build(), provider),
            configure is null ? null : () => {
                configure(policy);
                rules = policy.Build();
            });
        return policy;
    }

    private static IRateLimitingBuilder Configure<TRequest>(IRateLimitingBuilder builder,
        Action<IServiceProvider, IPartitionedRateLimitPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        StandalonePolicyRegistration<IPartitionedRateLimiter<TRequest>>.Register(builder, provider => {
            PartitionedRateLimitPolicyBuilder<TRequest> policy = new();
            configure(provider, policy);
            return Create<TRequest>(policy.Build(), provider);
        });
        return builder;
    }

    private static IPartitionedRateLimiter<TRequest> Create<TRequest>(PartitionRule<TRequest, BucketSettings>[] rules,
        IServiceProvider provider) where TRequest : notnull =>
        new PartitionedRateLimiter<TRequest>(RequestType<TRequest>.StorageName, rules,
            provider.GetRequiredService<TimeProvider>(), RequestType<TRequest>.ShortName);
}
