using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wiaoj.Pagination;
using Wiaoj.Pagination.AspNetCore;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.Pagination;
#pragma warning restore IDE0130

/// <summary>Registers application-wide ASP.NET Core pagination settings.</summary>
public static class PaginationServiceCollectionExtensions {
    /// <summary>Registers the ASP.NET Core pagination adapter's built-in defaults.</summary>
    public static IPaginationBuilder AddAspNetCoreDefaults(this IPaginationBuilder builder) =>
        RegisterDefaults(builder, configure: null);

    /// <summary>Configures the defaults used by ASP.NET Core pagination endpoints.</summary>
    /// <remarks>
    /// Options apply over the library defaults and before the endpoint's own configuration.
    /// Multiple callbacks are applied in registration order.
    /// </remarks>
    public static IPaginationBuilder AddAspNetCoreDefaults(
        this IPaginationBuilder builder, Action<PaginationOptions> configure) {
        Preca.ThrowIfNull(configure);
        return RegisterDefaults(builder, configure);
    }

    private static IPaginationBuilder RegisterDefaults(IPaginationBuilder builder, Action<PaginationOptions>? configure) {
        Preca.ThrowIfNull(builder);
        OptionsBuilder<PaginationOptions> options = builder.Services.AddOptions<PaginationOptions>();

        if(configure is not null) {
            options.Configure(configure);
        }

        return builder;
    }
}
