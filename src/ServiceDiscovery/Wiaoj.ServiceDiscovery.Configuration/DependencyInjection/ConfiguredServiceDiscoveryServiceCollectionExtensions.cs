using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Wiaoj.ServiceDiscovery;
using Wiaoj.ServiceDiscovery.Configuration;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>Registers a named configuration-backed Service Discovery source.</summary>
public static class ConfiguredServiceDiscoveryServiceCollectionExtensions {
    /// <summary>
    /// Registers one keyed <see cref="IServiceEndpointSource"/> and validates its
    /// <see cref="ConfiguredServiceDiscoveryOptions"/> on .NET host startup.
    /// </summary>
    /// <remarks>The configured addresses are trusted operator input. Changes require a host restart.</remarks>
    public static IServiceCollection AddConfiguredServiceDiscovery(this IServiceCollection services,
            string name, IConfigurationSection section) {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if(name.Length > 128 || name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw new ArgumentException("A service scope must be a nonempty, bounded name without whitespace.", nameof(name));
        if(services.Any(x => x.ServiceType == typeof(IServiceEndpointSource) && Equals(x.ServiceKey, name)))
            throw new ArgumentException("A source is already registered for this exact scope.", nameof(name));

        services.TryAddEnumerable(ServiceDescriptor.Singleton<
            IValidateOptions<ConfiguredServiceDiscoveryOptions>, ConfiguredMembershipValidator>());
        services.AddOptions<ConfiguredServiceDiscoveryOptions>(name)
            // Bind only during normal named options creation; do not subscribe to section changes.
            .Configure(options => {
                // A later provider cannot erase indexed children with an empty array.
                // An explicit disabled state takes precedence without reading inherited entries.
                options.Disabled = section.GetValue<bool>(nameof(ConfiguredServiceDiscoveryOptions.Disabled));
                if(!options.Disabled)
                    section.Bind(options, binder => binder.ErrorOnUnknownConfiguration = true);
            })
            .ValidateOnStart();
        services.AddKeyedSingleton<IServiceEndpointSource>(name, (sp, _) =>
            new StaticConfiguredEndpointSource(
                ConfiguredMembership.Create(name, sp.GetRequiredService<IOptionsMonitor<ConfiguredServiceDiscoveryOptions>>().Get(name)),
                sp.GetService<TimeProvider>() ?? TimeProvider.System));
        return services;
    }
}
