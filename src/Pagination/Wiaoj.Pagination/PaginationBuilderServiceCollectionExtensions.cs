using Wiaoj.Pagination;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // DI registration extensions live in the standard DI namespace.
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>Starts transport-neutral pagination registration.</summary>
public static class PaginationBuilderServiceCollectionExtensions {
    /// <summary>Creates a builder without opting into a transport, signing, or global defaults.</summary>
    /// <param name="services">The host's service collection.</param>
    /// <returns>A builder over the same service collection.</returns>
    public static IPaginationBuilder AddPagination(this IServiceCollection services) {
        Preca.ThrowIfNull(services);
        return new PaginationBuilder(services);
    }

    /// <summary>Configures explicitly selected pagination integrations and returns the original service collection.</summary>
    /// <param name="services">The host's service collection.</param>
    /// <param name="configure">The callback that composes pagination integrations.</param>
    /// <returns>The original service collection for further registration.</returns>
    public static IServiceCollection AddPagination(
        this IServiceCollection services, Action<IPaginationBuilder> configure) {
        Preca.ThrowIfNull(configure);
        configure(services.AddPagination());
        return services;
    }

    private sealed class PaginationBuilder(IServiceCollection services) : IPaginationBuilder {
        public IServiceCollection Services { get; } = services;
    }
}
