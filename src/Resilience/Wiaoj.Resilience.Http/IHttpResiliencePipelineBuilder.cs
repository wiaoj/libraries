namespace Wiaoj.Resilience.Http;

/// <summary>
/// Builder contract for composing ordered resilience middlewares inside an <see cref="HttpClient"/> message handler pipeline.
/// Middlewares execute in registration order (first added is outermost).
/// </summary>
public interface IHttpResiliencePipelineBuilder {
    /// <summary>Gets the name of the HTTP resilience pipeline.</summary>
    string PipelineName { get; }

    /// <summary>Gets the resilience key associated with the HTTP client pipeline.</summary>
    string Key { get; }

    /// <summary>Gets the application service provider.</summary>
    IServiceProvider ServiceProvider { get; }

    /// <summary>Adds a fixed timeout layer with the specified deadline.</summary>
    IHttpResiliencePipelineBuilder AddTimeout(TimeSpan timeout);

    /// <summary>Adds a custom <see cref="ITimeoutStrategy"/> layer.</summary>
    IHttpResiliencePipelineBuilder AddTimeout(ITimeoutStrategy timeoutStrategy);

    /// <summary>Adds a named timeout layer resolved from <see cref="ITimeoutStrategyFactory"/>.</summary>
    IHttpResiliencePipelineBuilder AddTimeout(string policyName);

    /// <summary>Adds a strongly-typed timeout layer resolved from <see cref="ITimeoutStrategy{TPolicy}"/>.</summary>
    IHttpResiliencePipelineBuilder AddTimeout<TPolicy>() where TPolicy : notnull;

    /// <summary>Adds an HTTP retry layer using default <see cref="HttpRetryOptions"/>.</summary>
    IHttpResiliencePipelineBuilder AddRetry();

    /// <summary>Adds an HTTP retry layer configured via the provided delegate.</summary>
    IHttpResiliencePipelineBuilder AddRetry(Action<HttpRetryOptions> configure);

    /// <summary>Adds an HTTP retry layer using the specified <see cref="HttpRetryOptions"/> instance.</summary>
    IHttpResiliencePipelineBuilder AddRetry(HttpRetryOptions options);

    /// <summary>Adds a custom <see cref="ICircuitBreaker"/> layer.</summary>
    IHttpResiliencePipelineBuilder AddCircuitBreaker(ICircuitBreaker circuitBreaker);

    /// <summary>Adds a custom <see cref="ICircuitBreaker"/> layer configured via <see cref="HttpCircuitBreakerOptions"/>.</summary>
    IHttpResiliencePipelineBuilder AddCircuitBreaker(ICircuitBreaker circuitBreaker, Action<HttpCircuitBreakerOptions> configure);

    /// <summary>Adds the default circuit breaker layer resolved from <see cref="ICircuitBreakerFactory"/>.</summary>
    IHttpResiliencePipelineBuilder AddCircuitBreaker();

    /// <summary>Adds the default circuit breaker layer configured via <see cref="HttpCircuitBreakerOptions"/>.</summary>
    IHttpResiliencePipelineBuilder AddCircuitBreaker(Action<HttpCircuitBreakerOptions> configure);

    /// <summary>Adds the default circuit breaker layer with a custom HTTP response failure predicate.</summary>
    IHttpResiliencePipelineBuilder AddCircuitBreaker(Func<HttpResponseMessage, bool> isFailureResponse);

    /// <summary>Adds a named circuit breaker layer resolved from <see cref="ICircuitBreakerFactory"/>.</summary>
    IHttpResiliencePipelineBuilder AddCircuitBreaker(string policyName);

    /// <summary>Adds a named circuit breaker layer configured via <see cref="HttpCircuitBreakerOptions"/>.</summary>
    IHttpResiliencePipelineBuilder AddCircuitBreaker(string policyName, Action<HttpCircuitBreakerOptions> configure);

    /// <summary>Adds a named circuit breaker layer with a custom HTTP response failure predicate.</summary>
    IHttpResiliencePipelineBuilder AddCircuitBreaker(string policyName, Func<HttpResponseMessage, bool> isFailureResponse);

    /// <summary>Adds a strongly-typed circuit breaker layer resolved from <see cref="ICircuitBreaker{TPolicy}"/>.</summary>
    IHttpResiliencePipelineBuilder AddCircuitBreaker<TPolicy>() where TPolicy : notnull;

    /// <summary>Adds a strongly-typed circuit breaker layer configured via <see cref="HttpCircuitBreakerOptions"/>.</summary>
    IHttpResiliencePipelineBuilder AddCircuitBreaker<TPolicy>(Action<HttpCircuitBreakerOptions> configure) where TPolicy : notnull;

    /// <summary>Adds a strongly-typed circuit breaker layer with a custom HTTP response failure predicate.</summary>
    IHttpResiliencePipelineBuilder AddCircuitBreaker<TPolicy>(Func<HttpResponseMessage, bool> isFailureResponse) where TPolicy : notnull;
}