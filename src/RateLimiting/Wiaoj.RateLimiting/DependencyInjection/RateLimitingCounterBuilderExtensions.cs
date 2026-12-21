using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wiaoj.DistributedCounter;
using Wiaoj.Preconditions;
using Wiaoj.RateLimiting.Internal;

#pragma warning disable IDE0130 // Namespace does not match folder structure - The public builder contract lives in the package root namespace; only its implementation is grouped under DependencyInjection.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Explicit counter setup for counter-backed rate limiting policies.</summary>
public static class RateLimitingCounterBuilderExtensions {
    /// <summary>Configures the application's existing distributed-counter infrastructure from the rate limiting builder.</summary>
    /// <remarks>Call once, or use standalone AddDistributedCounter. Does not replace an already
    /// configured default storage or counter factory. No storage is selected implicitly.</remarks>
    public static IRateLimitingBuilder ConfigureCounters(this IRateLimitingBuilder builder, Action<IDistributedCounterBuilder> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);

        IServiceCollection services = builder.Services;
        if(services.Any(static service => !service.IsKeyedService &&
            (service.ServiceType == typeof(ICounterStorage) || service.ServiceType == typeof(IDistributedCounterFactory)))) {
            throw new InvalidOperationException(
                "Counter services are already registered. Configure counters once, either with ConfigureCounters or through the existing registration.");
        }

        services.AddDistributedCounter(configure);
        services.AddSingleton(new ExplicitCounterConfiguration());
        return builder.ValidateCounterPoliciesOnStart();
    }

    /// <summary>Opts into host startup checks for the built-in counter-backed policies.</summary>
    /// <remarks>Use when the application intends to run its configured built-in policies.
    /// ConfigureCounters already enables this. The check does not activate custom algorithms or storage.</remarks>
    public static IRateLimitingBuilder ValidateCounterPoliciesOnStart(this IRateLimitingBuilder builder) {
        Preca.ThrowIfNull(builder);

        IServiceCollection services = builder.Services;
        if(!services.Any(static service => service.ServiceType == typeof(IValidateOptions<CounterPolicyStartupOptions>))) {
            services.AddOptions<CounterPolicyStartupOptions>().ValidateOnStart();
            services.AddSingleton<IValidateOptions<CounterPolicyStartupOptions>, CounterPolicyStartupValidator>();
        }

        return builder;
    }
}
