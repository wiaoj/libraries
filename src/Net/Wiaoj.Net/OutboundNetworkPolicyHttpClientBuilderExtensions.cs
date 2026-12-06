using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Wiaoj.Net;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Enforces an <see cref="OutboundNetworkPolicy"/> on a client registered with <c>AddHttpClient</c>.
/// </summary>
public static class OutboundNetworkPolicyHttpClientBuilderExtensions {
    /// <summary>
    /// Enforces <paramref name="policy"/> on every connection the client opens.
    /// </summary>
    /// <param name="builder">The client builder.</param>
    /// <param name="policy">The policy.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <remarks>
    /// <para>
    /// The policy is applied after all of the client's handler configuration has run, whatever order it was registered
    /// in — a <c>ConfigurePrimaryHttpMessageHandler</c> call made later still gets it, rather than silently replacing a
    /// protected handler with an unprotected one. It keeps that handler's own settings, such as
    /// <c>AllowAutoRedirect = false</c>.
    /// </para>
    /// <para>
    /// The primary handler must be a <see cref="SocketsHttpHandler"/> (the default) with no proxy; otherwise creating the
    /// client throws <see cref="InvalidOperationException"/> instead of connecting unprotected.
    /// </para>
    /// <para>
    /// Host names are resolved with the <see cref="DnsResolver"/> registered in the container, or
    /// <see cref="DnsResolver.System"/> when there is none.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// services.AddHttpClient&lt;PartnerClient&gt;()
    ///     .AddOutboundNetworkPolicy(OutboundNetworkPolicy.PublicOnly with {
    ///         AllowedNetworks = [IPNetwork.Parse("10.20.0.0/16")]
    ///     });
    /// </code>
    /// </example>
    public static IHttpClientBuilder AddOutboundNetworkPolicy(this IHttpClientBuilder builder, OutboundNetworkPolicy policy) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(policy);

        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHttpMessageHandlerBuilderFilter, OutboundNetworkPolicyFilter>());
        builder.Services.Configure<OutboundNetworkPolicyRegistry>(registry => registry.Policies[builder.Name] = policy);
        return builder;
    }

    /// <summary>
    /// Checks each request's destination against <paramref name="policy"/> before it is sent — for a client whose
    /// connections go through a proxy, where <see cref="AddOutboundNetworkPolicy(IHttpClientBuilder, OutboundNetworkPolicy)"/>
    /// cannot be used.
    /// </summary>
    /// <param name="builder">The client builder.</param>
    /// <param name="policy">The policy.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <remarks>
    /// Best effort: the proxy resolves host names again, so it must still enforce egress rules. See
    /// <see cref="ProxiedDestinationCheckHandler"/>. Host names are resolved with the <see cref="DnsResolver"/> registered
    /// in the container, or <see cref="DnsResolver.System"/> when there is none.
    /// Creating the named client requires a <see cref="SocketsHttpHandler"/> or the framework
    /// <see cref="HttpClientHandler"/> with automatic redirects disabled. Send an approved redirect as a new
    /// request through the same client. Custom primary handlers are not supported by this registration.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown by the client factory when the named client's primary
    /// transport does not establish that automatic redirects are disabled.</exception>
    public static IHttpClientBuilder AddProxiedDestinationCheck(this IHttpClientBuilder builder, OutboundNetworkPolicy policy) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(policy);

        // The first filter wraps the other filters as well as the builder's configuration actions.
        // Run validation after that composed chain returns, rather than relying on client registration order.
        if(!builder.Services.Any(descriptor =>
            descriptor.ServiceType == typeof(IHttpMessageHandlerBuilderFilter) &&
            descriptor.ImplementationType == typeof(ProxiedDestinationCheckFilter))) {
            builder.Services.Insert(0, ServiceDescriptor.Singleton<IHttpMessageHandlerBuilderFilter, ProxiedDestinationCheckFilter>());
        }
        builder.Services.Configure<ProxiedDestinationCheckRegistry>(registry => registry.ClientNames.Add(builder.Name));

        return builder.AddHttpMessageHandler(services =>
            new ProxiedDestinationCheckHandler(policy, (DnsResolver?)services.GetService(typeof(DnsResolver)) ?? DnsResolver.System));
    }

    /// <summary>
    /// Enforces <see cref="OutboundNetworkPolicy.PublicOnly"/>, adjusted by <paramref name="configure"/>, on every
    /// connection the client opens.
    /// </summary>
    /// <param name="builder">The client builder.</param>
    /// <param name="configure">Derives the policy from <see cref="OutboundNetworkPolicy.PublicOnly"/>.</param>
    /// <returns>The builder, for chaining.</returns>
    public static IHttpClientBuilder AddOutboundNetworkPolicy(this IHttpClientBuilder builder, Func<OutboundNetworkPolicy, OutboundNetworkPolicy> configure) {
        Preca.ThrowIfNull(configure);
        return builder.AddOutboundNetworkPolicy(configure(OutboundNetworkPolicy.PublicOnly));
    }
}
