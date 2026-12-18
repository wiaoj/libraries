using Microsoft.Extensions.DependencyInjection;
using Wiaoj.RateLimiting.DependencyInjection;
using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting;

/// <summary>Registers typed mixed policies independently of named rate algorithms.</summary>
public static class AdmissionPolicyBuilderExtensions {
    /// <summary>Starts a fluent policy. Configuration is finalized at first resolution.</summary>
    public static IAdmissionPolicyBuilder<TRequest> AddAdmissionPolicy<TRequest>(
        this IRateLimitingBuilder builder, string name) where TRequest : notnull {
        Validate(builder, name);
        AdmissionPolicyBuilder<TRequest> policy = new();
        Register<TRequest>(builder, name, _ => policy.Compile());
        return policy;
    }

    /// <summary>Validates the structure immediately. Named algorithms resolve at singleton activation.</summary>
    public static IRateLimitingBuilder AddAdmissionPolicy<TRequest>(this IRateLimitingBuilder builder, string name,
        Action<IAdmissionPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Validate(builder, name);
        AdmissionPolicyBuilder<TRequest> policy = new();
        // Reserve the shared counter path while user code can re-enter any registration overload.
        var reservation = ServiceDescriptor.KeyedSingleton(name, new PendingAdmission());
        builder.Services.Add(reservation);
        try {
            configure(policy);
            var rules = policy.Compile();
            Register<TRequest>(builder, name, _ => rules);
        }
        finally {
            builder.Services.Remove(reservation);
        }
        return builder;
    }

    /// <summary>Configures once per singleton using the root provider. Use application-wide dependencies only.</summary>
    public static IRateLimitingBuilder AddAdmissionPolicy<TRequest>(this IRateLimitingBuilder builder, string name,
        Action<IServiceProvider, IAdmissionPolicyBuilder<TRequest>> configure) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(configure);
        Validate(builder, name);
        Register<TRequest>(builder, name, provider => {
            AdmissionPolicyBuilder<TRequest> policy = new();
            configure(provider, policy);
            return policy.Compile();
        });
        return builder;
    }

    private sealed class PendingAdmission;

    private static void Validate(IRateLimitingBuilder builder, string name) {
        ArgumentNullException.ThrowIfNull(builder);
        PartitionKey.ValidateName(name);
        // Policy names identify shared counter paths independently of CLR type names.
        if(builder.Services.Any(d => name.Equals(d.ServiceKey) && (d.ServiceType == typeof(PendingAdmission)
            || d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IAdmissionLimiter<>)))) {
            throw new InvalidOperationException("Admission policy names must be unique across request types.");
        }
    }

    private static void Register<TRequest>(IRateLimitingBuilder builder, string name,
        Func<IServiceProvider, PartitionRule<TRequest, AdmissionSettings>[]> compile) where TRequest : notnull {
        builder.Services.AddKeyedSingleton<IAdmissionLimiter<TRequest>>(name, (provider, _) =>
            new AdmissionLimiter<TRequest>(name, compile(provider), provider.GetRequiredService<IRateLimiter>(),
                provider.GetRequiredService<TimeProvider>()));
    }
}
