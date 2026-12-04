using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Pagination;

/// <summary>Composes explicitly chosen pagination integrations for one service collection.</summary>
public interface IPaginationBuilder {
    /// <summary>Gets the service collection used by pagination integrations.</summary>
    IServiceCollection Services { get; }
}
