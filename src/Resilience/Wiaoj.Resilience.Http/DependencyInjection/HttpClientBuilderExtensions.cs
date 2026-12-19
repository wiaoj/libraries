using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Wiaoj.Resilience;
using Wiaoj.Resilience.Http;
using Wiaoj.Resilience.Http.Internal;

#pragma warning disable IDE0130
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>
/// Extension methods for attaching <see cref="Wiaoj.Resilience"/> message handler pipelines to <see cref="IHttpClientBuilder"/>.
/// </summary>
public static class HttpClientBuilderExtensions {
    /// <summary>
    /// Validates that this named client has at most one active Wiaoj HTTP retry layer.
    /// Validation runs before the first request reaches the transport.
    /// </summary>
    /// <remarks>Application loops, other packages' retry handlers, and retries in the primary transport are not inspected.</remarks>
    public static IHttpClientBuilder RequireSingleWiaojRetryOwner(this IHttpClientBuilder builder) {
        Preca.ThrowIfNull(builder);
        builder.Services.Configure<HttpRetryOwnershipOptions>(builder.Name, static options => options.Required = true);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHttpMessageHandlerBuilderFilter, HttpRetryOwnershipFilter>());
        return builder;
    }
    /// <summary>
    /// Adds a <see cref="Wiaoj.Resilience"/> message handler pipeline to the <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="configure">Configures the resilience pipeline layers in execution order.</param>
    /// <returns>The <see cref="IHttpClientBuilder"/> for chaining.</returns>
    public static IHttpClientBuilder AddWiaojResilienceHandler(
        this IHttpClientBuilder builder,
        Action<IHttpResiliencePipelineBuilder> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);

        string pipelineName = string.IsNullOrWhiteSpace(builder.Name) ? "default" : builder.Name;
        return builder.AddWiaojResilienceHandler(pipelineName, configure);
    }

    /// <summary>
    /// Adds a named <see cref="Wiaoj.Resilience"/> message handler pipeline to the <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="pipelineName">The resilience pipeline name.</param>
    /// <param name="configure">Configures the resilience pipeline layers in execution order.</param>
    /// <returns>The <see cref="IHttpClientBuilder"/> for chaining.</returns>
    public static IHttpClientBuilder AddWiaojResilienceHandler(
        this IHttpClientBuilder builder,
        string pipelineName,
        Action<IHttpResiliencePipelineBuilder> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNullOrWhiteSpace(pipelineName);
        Preca.ThrowIfNull(configure);

        string key = string.IsNullOrWhiteSpace(builder.Name) ? pipelineName : builder.Name;
        return builder.AddWiaojResilienceHandler(pipelineName, key, configure);
    }

    /// <summary>
    /// Adds a named <see cref="Wiaoj.Resilience"/> message handler pipeline with an explicit resilience key.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="pipelineName">The resilience pipeline name.</param>
    /// <param name="key">The resilience key used for diagnostics, metrics, and circuit breaker state isolation.</param>
    /// <param name="configure">Configures the resilience pipeline layers in execution order.</param>
    /// <returns>The <see cref="IHttpClientBuilder"/> for chaining.</returns>
    public static IHttpClientBuilder AddWiaojResilienceHandler(
        this IHttpClientBuilder builder,
        string pipelineName,
        string key,
        Action<IHttpResiliencePipelineBuilder> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNullOrWhiteSpace(pipelineName);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(configure);

        return builder.AddHttpMessageHandler(sp => {
            HttpResiliencePipelineBuilder pipelineBuilder = new(pipelineName, key, sp);
            configure(pipelineBuilder);
            return pipelineBuilder.BuildHandler();
        });
    }

    /// <summary>
    /// Adds a retry-only <see cref="Wiaoj.Resilience"/> message handler using default <see cref="HttpRetryOptions"/>.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <returns>The <see cref="IHttpClientBuilder"/> for chaining.</returns>
    public static IHttpClientBuilder AddWiaojRetryHandler(this IHttpClientBuilder builder) {
        Preca.ThrowIfNull(builder);
        return builder.AddWiaojResilienceHandler(static pipeline => pipeline.AddRetry());
    }

    /// <summary>
    /// Adds a retry-only <see cref="Wiaoj.Resilience"/> message handler configured via <see cref="HttpRetryOptions"/>.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="configure">Configures the retry options.</param>
    /// <returns>The <see cref="IHttpClientBuilder"/> for chaining.</returns>
    public static IHttpClientBuilder AddWiaojRetryHandler(
        this IHttpClientBuilder builder,
        Action<HttpRetryOptions> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);

        return builder.AddWiaojResilienceHandler(pipeline => pipeline.AddRetry(configure));
    }
}