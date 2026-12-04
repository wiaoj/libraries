using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wiaoj.Preconditions;
using Wiaoj.Querying;
using Wiaoj.Security;

namespace Wiaoj.Samples.Querying.CursorSigning;

// Application composition code; the Querying package does not register signing implicitly.
internal static class CursorSigningProfiles {
    public static IServiceCollection AddCursorSigningProfile<TContext>(this IServiceCollection services, string profileName)
        where TContext : ISecretContext {
        Preca.ThrowIfNull(services);
        Preca.ThrowIfNullOrWhiteSpace(profileName);
        string sectionPath = $"CursorSigning:{profileName}";

        services.AddOptions<ProfileOptions>(profileName)
            // Bind once through startup validation; no configuration change-token registration.
            .Configure<IConfiguration>((options, configuration) => configuration.GetSection(sectionPath).Bind(options))
            .Validate(options => options.Purpose is { Length: >= 1 and <= 64 } purpose
                && purpose.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'),
                $"{sectionPath}:Purpose must be a stable label of 1–64 ASCII letters, digits, dots, hyphens or underscores.")
            .Validate<IServiceProviderIsService>(
                (_, registered) => registered.IsService(typeof(ISubkeyDeriver<TContext>)),
                $"{sectionPath} requires the registered Wiaoj.Security deriver for {typeof(TContext).Name}.")
            .ValidateOnStart();

        return services.AddKeyedSingleton<KeysetCursorSigning>(profileName, (provider, _) => {
            string purpose = provider.GetRequiredService<IOptionsMonitor<ProfileOptions>>().Get(profileName).Purpose!;
            return KeysetCursorSigning.FromSecurity(purpose, provider.GetRequiredService<ISubkeyDeriver<TContext>>());
        });
    }

    private sealed class ProfileOptions {
        public string? Purpose { get; set; }
    }
}
