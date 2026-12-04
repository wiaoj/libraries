using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Wiaoj.WellKnown.Discovery;

/// <summary>Exposes the optional discovery client's configuration points.</summary>
public interface IWellKnownDiscoveryBuilder {
    /// <summary>Gets the discovery options builder for registration in the host.</summary>
    OptionsBuilder<OAuthDiscoveryOptions> Options { get; }

    /// <summary>Gets the named HTTP client builder used by discovery.</summary>
    /// <remarks>
    /// The default primary handler disables automatic redirects and response draining. A replacement handler
    /// should keep both behaviors and must not follow redirects to an unvalidated destination.
    /// </remarks>
    IHttpClientBuilder HttpClient { get; }
}
