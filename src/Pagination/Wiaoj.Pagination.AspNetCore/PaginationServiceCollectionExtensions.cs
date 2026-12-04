using Microsoft.Extensions.Options;
using Wiaoj.Pagination;
using Wiaoj.Pagination.AspNetCore;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130
namespace Microsoft.Extensions.DependencyInjection;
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

    /// <summary>
    /// Registers ASP.NET Core pagination defaults using the legacy overload.
    /// New host code should use <c>services.AddPagination().AddAspNetCoreDefaults(configure)</c>.
    /// </summary>
    /// <param name="services">The host's service collection.</param>
    /// <param name="configure">An optional configuration callback for the ASP.NET Core defaults.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddPagination(
        this IServiceCollection services, Action<PaginationOptions>? configure = null) =>
        RegisterDefaults(PaginationBuilderServiceCollectionExtensions.AddPagination(services), configure).Services;

    private static IPaginationBuilder RegisterDefaults(IPaginationBuilder builder, Action<PaginationOptions>? configure) {
        Preca.ThrowIfNull(builder);
        OptionsBuilder<PaginationOptions> options = builder.Services.AddOptions<PaginationOptions>();

        if(configure is not null) {
            options.Configure(configure);
        }

        return builder;
    }
}
