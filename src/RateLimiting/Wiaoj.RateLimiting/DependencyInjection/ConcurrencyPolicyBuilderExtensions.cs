using Microsoft.Extensions.DependencyInjection;
using Wiaoj.RateLimiting.DependencyInjection;
using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting;

/// <summary>Registers standalone concurrency policies as default or keyed singletons.</summary>
public static class ConcurrencyPolicyBuilderExtensions {
    /// <summary>Starts the default policy. The tree is validated at first resolution.</summary>
    public static IConcurrencyPolicyBuilder<TRequest> AddConcurrencyPolicy<TRequest>(
        this IRateLimitingBuilder builder) where TRequest : notnull =>
        Start<TRequest>(builder, null);

    /// <summary>Configures and validates the default policy immediately.</summary>
    public static IRateLimitingBuilder AddConcurrencyPolicy<TRequest>(
        this IRateLimitingBuilder builder, Action<IConcurrencyPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Start(builder, null, configure);
        return builder;
    }

    /// <summary>Configures the default policy once from singleton-safe dependencies.</summary>
    public static IRateLimitingBuilder AddConcurrencyPolicy<TRequest>(
        this IRateLimitingBuilder builder, Action<IServiceProvider, IConcurrencyPolicyBuilder<TRequest>> configure)
        where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        return Configure(builder, null, configure);
    }

    /// <summary>Starts a keyed policy. The tree is validated at first resolution.</summary>
    public static IConcurrencyPolicyBuilder<TRequest> AddKeyedConcurrencyPolicy<TRequest>(
        this IRateLimitingBuilder builder, string name) where TRequest : notnull =>
        Start<TRequest>(builder, StandalonePolicyRegistration<IConcurrencyLimiter<TRequest>>.Key(name));

    /// <summary>Configures and validates a keyed policy immediately.</summary>
    public static IRateLimitingBuilder AddKeyedConcurrencyPolicy<TRequest>(
        this IRateLimitingBuilder builder, string name, Action<IConcurrencyPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Start(builder, StandalonePolicyRegistration<IConcurrencyLimiter<TRequest>>.Key(name), configure);
        return builder;
    }

    /// <summary>Configures a keyed policy once from singleton-safe dependencies.</summary>
    public static IRateLimitingBuilder AddKeyedConcurrencyPolicy<TRequest>(
        this IRateLimitingBuilder builder, string name, Action<IServiceProvider, IConcurrencyPolicyBuilder<TRequest>> configure)
        where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        return Configure(builder, StandalonePolicyRegistration<IConcurrencyLimiter<TRequest>>.Key(name), configure);
    }

    private static IConcurrencyPolicyBuilder<TRequest> Start<TRequest>(IRateLimitingBuilder builder, string? key,
        Action<IConcurrencyPolicyBuilder<TRequest>>? configure = null) where TRequest : notnull {
        ConcurrencyPolicyBuilder<TRequest> policy = new();
        PartitionRule<TRequest, ConcurrencySettings>[]? rules = null;
        StandalonePolicyRegistration<IConcurrencyLimiter<TRequest>>.Register(builder, key,
            _ => Create<TRequest>(key, rules ?? policy.Compile()),
            configure is null ? null : () => {
                configure(policy);
                rules = policy.Compile();
            });
        return policy;
    }

    private static IRateLimitingBuilder Configure<TRequest>(IRateLimitingBuilder builder, string? key,
        Action<IServiceProvider, IConcurrencyPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        StandalonePolicyRegistration<IConcurrencyLimiter<TRequest>>.Register(builder, key, provider => {
            ConcurrencyPolicyBuilder<TRequest> policy = new();
            configure(provider, policy);
            return Create<TRequest>(key, policy.Compile());
        });
        return builder;
    }

    private static IConcurrencyLimiter<TRequest> Create<TRequest>(string? key, PartitionRule<TRequest, ConcurrencySettings>[] rules) where TRequest : notnull {
        string name = key ?? RequestType<TRequest>.StorageName;
        if(rules.Length == 1 || (rules.Length == 2 && rules[0].Settings is null && rules[1].Condition is null)) {
            var leaf = rules[^1];
            return new ConcurrencyLimiter<TRequest>(name, leaf.Settings!.Permits, leaf.Settings.MaxActiveKeys, leaf.Select);
        }
        return new AtomicConcurrencyLimiter<TRequest>(name, rules);
    }
}
