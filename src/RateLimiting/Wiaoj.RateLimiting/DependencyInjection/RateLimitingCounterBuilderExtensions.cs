using Microsoft.Extensions.DependencyInjection;
using Wiaoj.DistributedCounter;
using Wiaoj.Preconditions;
using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting;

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
        return builder;
    }
}
