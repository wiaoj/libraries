using Wiaoj.Polling;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Wiaoj.Polling.Internal;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130 // Namespace does not match folder structure

public static class PollingServiceCollectionExtensions {
    /// <summary>
    /// Registers the polling infrastructure. All pollers run under a single hosted service.
    /// </summary>
    public static IServiceCollection AddWiaojPolling(this IServiceCollection services, Action<IPollingBuilder> configure) {
        Preca.ThrowIfNull(services);
        Preca.ThrowIfNull(configure);

        configure(new PollingBuilder(services));

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<PollingMetrics>();
        services.TryAddSingleton<ILeaderElector, InMemoryLeaderElector>();
        services.TryAddSingleton<PollingControl>();
        services.TryAddSingleton<IPollingControl>(sp => sp.GetRequiredService<PollingControl>());
        services.TryAddSingleton<IItemPollingControl>(sp => sp.GetRequiredService<PollingControl>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, PollingHost>());

        return services;
    }
}
