using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.WellKnown;

/// <summary>Composes explicitly selected WellKnown registrations without depending on a client or server.</summary>
public interface IWellKnownBuilder {
    /// <summary>Gets the service collection being configured.</summary>
    IServiceCollection Services { get; }
}
