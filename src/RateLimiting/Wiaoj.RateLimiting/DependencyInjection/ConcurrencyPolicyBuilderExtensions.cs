using Microsoft.Extensions.DependencyInjection;
using Wiaoj.RateLimiting.DependencyInjection;
using Wiaoj.RateLimiting.Internal;

#pragma warning disable IDE0130 // Namespace does not match folder structure - The public builder contract lives in the package root namespace; only its implementation is grouped under DependencyInjection.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Registers standalone concurrency policies as unkeyed singletons.</summary>
public static class ConcurrencyPolicyBuilderExtensions {
    /// <summary>Starts the default policy. The tree is validated at first resolution.</summary>
    public static IConcurrencyPolicyBuilder<TRequest> AddConcurrencyPolicy<TRequest>(
        this IRateLimitingBuilder builder) where TRequest : notnull =>
        Start<TRequest>(builder);

    /// <summary>Configures and validates the default policy immediately.</summary>
    public static IRateLimitingBuilder AddConcurrencyPolicy<TRequest>(
        this IRateLimitingBuilder builder, Action<IConcurrencyPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Start(builder, configure);
        return builder;
    }

    /// <summary>Configures the default policy once from singleton-safe dependencies.</summary>
    public static IRateLimitingBuilder AddConcurrencyPolicy<TRequest>(
        this IRateLimitingBuilder builder, Action<IServiceProvider, IConcurrencyPolicyBuilder<TRequest>> configure)
        where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        return Configure(builder, configure);
    }

    private static IConcurrencyPolicyBuilder<TRequest> Start<TRequest>(IRateLimitingBuilder builder,
        Action<IConcurrencyPolicyBuilder<TRequest>>? configure = null) where TRequest : notnull {
        ConcurrencyPolicyBuilder<TRequest> policy = new();
        PartitionRule<TRequest, ConcurrencySettings>[]? rules = null;
        StandalonePolicyRegistration<IConcurrencyLimiter<TRequest>>.Register(builder,
            _ => Create<TRequest>(rules ?? policy.Compile()),
            configure is null ? null : () => {
                configure(policy);
                rules = policy.Compile();
            });
        return policy;
    }

    private static IRateLimitingBuilder Configure<TRequest>(IRateLimitingBuilder builder,
        Action<IServiceProvider, IConcurrencyPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        StandalonePolicyRegistration<IConcurrencyLimiter<TRequest>>.Register(builder, provider => {
            ConcurrencyPolicyBuilder<TRequest> policy = new();
            configure(provider, policy);
            return Create<TRequest>(policy.Compile());
        });
        return builder;
    }

    private static IConcurrencyLimiter<TRequest> Create<TRequest>(PartitionRule<TRequest, ConcurrencySettings>[] rules) where TRequest : notnull {
        string name = RequestType<TRequest>.StorageName;
        if(rules.Length == 1 || (rules.Length == 2 && rules[0].Settings is null && rules[1].Condition is null)) {
            var leaf = rules[^1];
            return new ConcurrencyLimiter<TRequest>(name, leaf.Settings!.Permits, leaf.Settings.MaxActiveKeys, leaf.Select);
        }
        return new AtomicConcurrencyLimiter<TRequest>(name, rules);
    }
}
