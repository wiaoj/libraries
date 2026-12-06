using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing.Http;

/// <summary>Composes HTTP load balancing with named or typed HTTP clients.</summary>
public static class LoadBalancedHttpClientBuilderExtensions {
    /// <summary>Adds load balancing using the keyed URI pool and default adapter options.</summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="poolKey">The service key used to register the URI pool.</param>
    /// <returns>The same builder.</returns>
    public static IHttpClientBuilder AddLoadBalancedHandler(this IHttpClientBuilder builder, object poolKey) =>
        builder.AddLoadBalancedHandler(poolKey, LoadBalancedHttpOptions.Default);

    /// <summary>Adds load balancing using the keyed URI pool and specified adapter options.</summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="poolKey">The service key used to register the URI pool.</param>
    /// <param name="options">The adapter options for this client.</param>
    /// <returns>The same builder.</returns>
    public static IHttpClientBuilder AddLoadBalancedHandler(
        this IHttpClientBuilder builder, object poolKey, LoadBalancedHttpOptions options) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(poolKey);
        Preca.ThrowIfNull(options);

        return builder.AddHttpMessageHandler(provider => new LoadBalancedHttpMessageHandler(
            provider.GetRequiredKeyedService<ILoadBalancer<Uri>>(poolKey),
            options,
            provider.GetRequiredService<ILoggerFactory>()));
    }
}
