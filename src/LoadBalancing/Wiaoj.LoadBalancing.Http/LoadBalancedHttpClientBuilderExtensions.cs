using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>Composes HTTP load balancing with named or typed HTTP clients.</summary>
public static class LoadBalancedHttpClientBuilderExtensions {
    /// <summary>Adds load balancing using the unkeyed URI pool and default adapter options.</summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <returns>The same builder.</returns>
    public static IHttpClientBuilder AddLoadBalancedHandler(this IHttpClientBuilder builder) {
        Preca.ThrowIfNull(builder);

        return AddHandler(builder, static provider => provider.GetRequiredService<ILoadBalancer<Uri>>(),
            LoadBalancedHttpOptions.Default);
    }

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

        return AddHandler(builder, provider => provider.GetRequiredKeyedService<ILoadBalancer<Uri>>(poolKey), options);
    }

    /// <summary>Adds executor admission using the unkeyed asynchronous URI selector.</summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="options">The adapter options for this client.</param>
    /// <returns>The same builder.</returns>
    public static IHttpClientBuilder AddLoadBalancedAsyncHandler(
        this IHttpClientBuilder builder, LoadBalancedHttpOptions options) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(options);

        return AddAsyncHandler(builder, static provider => provider.GetRequiredService<IAsyncLoadBalancer<Uri>>(), options);
    }

    /// <summary>Adds executor admission using the keyed asynchronous URI selector.</summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="poolKey">The service key used to register the URI pool. Register an
    /// <see cref="IAsyncLoadBalancer{Uri}"/> separately at the same key; AddLoadBalancing alone
    /// registers only the synchronous selector.</param>
    /// <param name="options">The adapter options for this client.</param>
    /// <returns>The same builder.</returns>
    public static IHttpClientBuilder AddLoadBalancedAsyncHandler(
        this IHttpClientBuilder builder, object poolKey, LoadBalancedHttpOptions options) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(poolKey);
        Preca.ThrowIfNull(options);

        return AddAsyncHandler(builder,
            provider => provider.GetRequiredKeyedService<IAsyncLoadBalancer<Uri>>(poolKey), options);
    }

    private static IHttpClientBuilder AddHandler(IHttpClientBuilder builder,
        Func<IServiceProvider, ILoadBalancer<Uri>> resolvePool, LoadBalancedHttpOptions options) =>
        builder.AddHttpMessageHandler(provider => new LoadBalancedHttpMessageHandler(
            resolvePool(provider), options, provider.GetRequiredService<ILoggerFactory>()));

    private static IHttpClientBuilder AddAsyncHandler(IHttpClientBuilder builder,
        Func<IServiceProvider, IAsyncLoadBalancer<Uri>> resolvePool, LoadBalancedHttpOptions options) =>
        builder.AddHttpMessageHandler(provider => new LoadBalancedHttpMessageHandler(
            resolvePool(provider), options, provider.GetRequiredService<ILoggerFactory>(),
            provider.GetService<TimeProvider>()));
}
