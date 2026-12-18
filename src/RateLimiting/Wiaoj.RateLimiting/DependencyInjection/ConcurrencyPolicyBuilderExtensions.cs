using Microsoft.Extensions.DependencyInjection;
using Wiaoj.RateLimiting.DependencyInjection;
using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting;

/// <summary>Registers named, process-local concurrency policies with independent permit ownership.</summary>
public static class ConcurrencyPolicyBuilderExtensions {
    /// <summary>Returns the policy builder. The completed configuration is validated on resolution.</summary>
    public static IConcurrencyPolicyBuilder<TRequest> AddConcurrencyPolicy<TRequest>(
        this IRateLimitingBuilder builder, string name) where TRequest : notnull {
        Validate<TRequest>(builder, name);
        ConcurrencyPolicyBuilder<TRequest> policy = new();
        Register<TRequest>(builder, name, _ => policy.Compile());
        return policy;
    }

    /// <summary>Configures and validates a policy immediately.</summary>
    public static IRateLimitingBuilder AddConcurrencyPolicy<TRequest>(
        this IRateLimitingBuilder builder, string name, Action<IConcurrencyPolicyBuilder<TRequest>> configure)
        where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Validate<TRequest>(builder, name);
        ConcurrencyPolicyBuilder<TRequest> policy = new();
        configure(policy);
        var rules = policy.Compile();
        Register<TRequest>(builder, name, _ => rules);
        return builder;
    }

    /// <summary>Configures once at singleton activation. Resolve only application-wide dependencies.</summary>
    public static IRateLimitingBuilder AddConcurrencyPolicy<TRequest>(
        this IRateLimitingBuilder builder, string name, Action<IServiceProvider, IConcurrencyPolicyBuilder<TRequest>> configure)
        where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Validate<TRequest>(builder, name);
        Register<TRequest>(builder, name, provider => {
            ConcurrencyPolicyBuilder<TRequest> policy = new();
            configure(provider, policy);
            return policy.Compile();
        });
        return builder;
    }

    private static void Validate<TRequest>(IRateLimitingBuilder builder, string name) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(builder);
        PartitionKey.ValidateName(name);
        if(builder.Services.Any(x => x.ServiceType == typeof(IConcurrencyLimiter<TRequest>) && name.Equals(x.ServiceKey))) {
            throw new InvalidOperationException("A concurrency policy with this name and request type is already registered.");
        }
    }

    private static void Register<TRequest>(IRateLimitingBuilder builder, string name,
        Func<IServiceProvider, PartitionRule<TRequest, ConcurrencySettings>[]> compile) where TRequest : notnull {
        builder.Services.AddKeyedSingleton<IConcurrencyLimiter<TRequest>>(name, (provider, _) => {
            var rules = compile(provider);
            if(rules.Length == 1 || (rules.Length == 2 && rules[0].Settings is null && rules[1].Condition is null)) {
                var leaf = rules[^1];
                return new ConcurrencyLimiter<TRequest>(name, leaf.Settings!.Permits, leaf.Settings.MaxActiveKeys, leaf.Select);
            }
            return new AtomicConcurrencyLimiter<TRequest>(name, rules);
        });
    }
}
