using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wiaoj.Preconditions;
using Wiaoj.Security;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.Querying;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Registers optional EF keyset cursor signing policies on the application's Querying builder.</summary>
public static class KeysetCursorSigningBuilderExtensions {
    /// <summary>Registers a named Security-backed cursor signing policy and validates its configuration at host startup.</summary>
    /// <typeparam name="TContext">The application's explicit Wiaoj.Security key context.</typeparam>
    /// <param name="builder">The Querying builder.</param>
    /// <param name="profileName">The unique service key used when the endpoint requests its signing policy.</param>
    /// <param name="configuration">A section with a non-secret <c>Purpose</c> value.</param>
    /// <returns>The same Querying builder for fluent composition.</returns>
    /// <exception cref="InvalidOperationException">The service key is already in use for a signing policy.</exception>
    /// <remarks>
    /// The host must register an <see cref="ISubkeyDeriver{TContext}"/> for the selected context.
    /// Configuration is fixed at startup; Security still rotates the keys. Endpoints explicitly request the keyed
    /// <see cref="KeysetCursorSigning"/> service and pass it to the signed paging overload.
    /// </remarks>
    public static IQueryingBuilder AddKeysetCursorSigning<TContext>(
        this IQueryingBuilder builder,
        string profileName,
        IConfigurationSection configuration) where TContext : ISecretContext {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNullOrWhiteSpace(profileName);
        Preca.ThrowIfNull(configuration);

        IServiceCollection services = builder.Services;
        Preca.ThrowIf<string, InvalidOperationException>(
            condition: services.Any(service => service.ServiceType == typeof(KeysetCursorSigning)
                && service.ServiceKey is string key && string.Equals(key, profileName, StringComparison.Ordinal)),
            state: profileName,
            exceptionFactory: static name => new InvalidOperationException($"A keyset cursor signing policy is already registered for '{name}'."));

        const string purposeProperty = nameof(ProfileOptions.Purpose);
        services.AddOptions<ProfileOptions>(profileName)
            // Read only the modeled key; no binder or reload-token registration.
            .Configure(options => options.Purpose = configuration[purposeProperty] ?? string.Empty)
            .Validate(options => KeysetCursorSigning.IsValidPurpose(options.Purpose),
                $"{configuration.Path}:{purposeProperty} must contain 1 to {KeysetCursorSigning.MaxPurposeLength} visible ASCII characters.")
            .Validate<IServiceProviderIsService>(
                (_, registered) => registered.IsService(typeof(ISubkeyDeriver<TContext>)),
                $"Keyset cursor signing profile '{profileName}' requires a registered Wiaoj.Security deriver for '{typeof(TContext).Name}'.")
            .ValidateOnStart();

        services.AddKeyedSingleton<KeysetCursorSigning>(profileName, (provider, _) => {
            string purpose = provider.GetRequiredService<IOptionsMonitor<ProfileOptions>>().Get(profileName).Purpose;
            return KeysetCursorSigning.FromSecurity(purpose, provider.GetRequiredService<ISubkeyDeriver<TContext>>());
        });
        return builder;
    }

    private sealed class ProfileOptions {
        public string Purpose { get; set; } = string.Empty;
    }
}
