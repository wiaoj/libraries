using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Wiaoj.Pagination.Signing;
using Wiaoj.Preconditions;
using Wiaoj.Security;

#pragma warning disable IDE0130 // DI registration extensions live in the standard DI namespace.
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>Registers optional cursor signing policies without an EF or Querying dependency.</summary>
public static class CursorSigningServiceCollectionExtensions {
    /// <summary>Registers a named Security-backed cursor signing policy and validates its configuration at host startup.</summary>
    /// <typeparam name="TContext">The application's explicit Wiaoj.Security key context.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="profileName">The unique service key used when the endpoint requests its signing policy.</param>
    /// <param name="configuration">A section with a non-secret <c>Purpose</c> value.</param>
    /// <returns>The service collection for fluent composition.</returns>
    /// <exception cref="InvalidOperationException">The service key is already in use for a signing policy.</exception>
    /// <remarks>
    /// The host must register an <see cref="ISubkeyDeriver{TContext}"/> for the selected context.
    /// Configuration is fixed at startup; Security still rotates the keys. Endpoints explicitly request the keyed
    /// <see cref="KeysetCursorSigning"/> service and pass it to the signed paging overload.
    /// </remarks>
    public static IServiceCollection AddKeysetCursorSigning<TContext>(
        this IServiceCollection services,
        string profileName,
        IConfigurationSection configuration) where TContext : ISecretContext {
        Preca.ThrowIfNull(services);
        Preca.ThrowIfNullOrWhiteSpace(profileName);
        Preca.ThrowIfNull(configuration);

        return Register<TContext, NamedProfile>(services, profileName, profileName, configuration);
    }

    /// <summary>Registers a Security-backed cursor signing policy that endpoints explicitly inject by profile type.</summary>
    /// <typeparam name="TProfile">An application-defined marker for the endpoint's signing policy.</typeparam>
    /// <typeparam name="TContext">The application's explicit Wiaoj.Security key context.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">A section with a non-secret <c>Purpose</c> value.</param>
    /// <returns>The service collection for fluent composition.</returns>
    /// <exception cref="InvalidOperationException">This marker type already has a signing profile.</exception>
    /// <remarks>
    /// The host must register an <see cref="ISubkeyDeriver{TContext}"/>. The configured purpose is fixed
    /// at startup, but Security still rotates the keys. Inject <see cref="IKeysetCursorSigning{TProfile}"/>
    /// and explicitly pass its policy to the signed paging overload.
    /// </remarks>
    public static IServiceCollection AddKeysetCursorSigning<TProfile, TContext>(
        this IServiceCollection services,
        IConfigurationSection configuration)
        where TProfile : class
        where TContext : ISecretContext {
        Preca.ThrowIfNull(services);
        Preca.ThrowIfNull(configuration);

        Type profileType = typeof(TProfile);
        Register<TContext, TProfile>(services, profileType, profileType.Name, configuration);
        services.AddSingleton<IKeysetCursorSigning<TProfile>>(provider =>
            new TypedProfile<TProfile>(provider.GetRequiredKeyedService<KeysetCursorSigning>(profileType)));
        return services;
    }

    private static IServiceCollection Register<TContext, TProfile>(
        IServiceCollection services, object serviceKey, string profileName, IConfigurationSection configuration)
        where TContext : ISecretContext {
        Preca.ThrowIf<string, InvalidOperationException>(
            condition: services.Any(service => service.ServiceType == typeof(KeysetCursorSigning)
                && Equals(service.ServiceKey, serviceKey)),
            state: profileName,
            exceptionFactory: static name => new InvalidOperationException($"A keyset cursor signing policy is already registered for '{name}'."));

        const string purposeProperty = nameof(ProfileOptions<TProfile>.Purpose);
        services.AddOptions<ProfileOptions<TProfile>>(profileName)
            // Read only the modeled key; no binder or reload-token registration.
            .Configure(options => options.Purpose = configuration[purposeProperty] ?? string.Empty)
            .Validate(options => KeysetCursorSigning.IsValidPurpose(options.Purpose),
                $"{configuration.Path}:{purposeProperty} must contain 1 to {KeysetCursorSigning.MaxPurposeLength} visible ASCII characters.")
            .Validate<IServiceProviderIsService>(
                (_, registered) => registered.IsService(typeof(ISubkeyDeriver<TContext>)),
                $"Keyset cursor signing profile '{profileName}' requires a registered Wiaoj.Security deriver for '{typeof(TContext).Name}'.")
            .ValidateOnStart();

        services.AddKeyedSingleton<KeysetCursorSigning>(serviceKey, (provider, _) => {
            string purpose = provider.GetRequiredService<IOptionsMonitor<ProfileOptions<TProfile>>>().Get(profileName).Purpose;
            return KeysetCursorSigning.FromSecurity(purpose, provider.GetRequiredService<ISubkeyDeriver<TContext>>());
        });
        return services;
    }

    private sealed class NamedProfile;

    private sealed class TypedProfile<TProfile>(KeysetCursorSigning policy) : IKeysetCursorSigning<TProfile> where TProfile : class {
        public KeysetCursorSigning Policy { get; } = policy;
    }

    private sealed class ProfileOptions<TProfile> {
        public string Purpose { get; set; } = string.Empty;
    }
}
