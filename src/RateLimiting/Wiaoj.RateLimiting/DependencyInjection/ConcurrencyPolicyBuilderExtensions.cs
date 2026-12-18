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
        Register<TRequest>(builder, name, _ => policy.Build(name));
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
        policy.Validate();
        Register<TRequest>(builder, name, _ => policy.Build(name));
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
            return policy.Build(name);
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
        Func<IServiceProvider, IConcurrencyLimiter<TRequest>> create) where TRequest : notnull {
        builder.Services.AddKeyedSingleton<IConcurrencyLimiter<TRequest>>(name, (provider, _) => create(provider));
    }
}
