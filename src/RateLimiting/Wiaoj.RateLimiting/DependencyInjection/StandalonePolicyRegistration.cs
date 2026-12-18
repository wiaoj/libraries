using Microsoft.Extensions.DependencyInjection;
using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting.DependencyInjection;

internal static class StandalonePolicyRegistration<TService> where TService : class {
    private sealed class Pending;

    internal static string Key(string name) {
        PartitionKey.ValidateName(name);
        return name;
    }

    internal static void Register(IRateLimitingBuilder builder, string? key, Func<IServiceProvider, TService> factory,
        Action? configure = null) {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        if(services.Any(d => (d.ServiceType == typeof(TService) || d.ServiceType == typeof(Pending))
            && Equals(d.ServiceKey, key)))
            throw new InvalidOperationException("This request type already has a policy for the selected service key.");

        if(configure is not null) {
            var reservation = ServiceDescriptor.KeyedSingleton(key, new Pending());
            services.Add(reservation);
            try { configure(); }
            finally { services.Remove(reservation); }
        }
        if(key is null) services.AddSingleton(factory);
        else services.AddKeyedSingleton<TService>(key, (provider, _) => factory(provider));
    }
}
