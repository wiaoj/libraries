using Microsoft.Extensions.DependencyInjection;

using Wiaoj.Preconditions;
namespace Wiaoj.RateLimiting.DependencyInjection;

internal static class StandalonePolicyRegistration<TService> where TService : class {
    private sealed class Pending;

    internal static void Register(IRateLimitingBuilder builder, Func<IServiceProvider, TService> factory,
        Action? configure = null) {
        Preca.ThrowIfNull(builder);
        var services = builder.Services;
        if(services.Any(d => (d.ServiceType == typeof(TService) || d.ServiceType == typeof(Pending))
            && !d.IsKeyedService))
            throw new InvalidOperationException("This request type already has a policy for this limiter.");

        if(configure is not null) {
            var reservation = ServiceDescriptor.Singleton(new Pending());
            services.Add(reservation);
            try { configure(); }
            finally { services.Remove(reservation); }
        }
        services.AddSingleton(factory);
    }
}
