namespace Wiaoj.Resilience;

/// <summary>
/// Builder contract for composing ordered resilience layers into an <see cref="IResiliencePipeline"/>.
/// Layers execute in registration order (first added is outermost).
/// </summary>
public interface IResiliencePipelineBuilder {
    /// <summary>Adds a fixed timeout layer with the specified deadline.</summary>
    IResiliencePipelineBuilder AddTimeout(TimeSpan timeout);

    /// <summary>Adds a custom <see cref="ITimeoutStrategy"/> layer.</summary>
    IResiliencePipelineBuilder AddTimeout(ITimeoutStrategy timeoutStrategy);

    /// <summary>Adds a named timeout layer resolved from <see cref="ITimeoutStrategyFactory"/>.</summary>
    IResiliencePipelineBuilder AddTimeout(string policyName);

    /// <summary>Adds a strongly-typed timeout layer resolved from <see cref="ITimeoutStrategy{TPolicy}"/>.</summary>
    IResiliencePipelineBuilder AddTimeout<TPolicy>() where TPolicy : notnull;

    /// <summary>Adds a retry layer using default <see cref="RetryOptions"/>.</summary>
    IResiliencePipelineBuilder AddRetry();

    /// <summary>Adds a retry layer configured via the provided delegate.</summary>
    IResiliencePipelineBuilder AddRetry(Action<RetryOptions> configure);

    /// <summary>Adds a retry layer using the specified <see cref="RetryOptions"/> instance.</summary>
    IResiliencePipelineBuilder AddRetry(RetryOptions options);

    /// <summary>Adds a custom <see cref="IRetryStrategy"/> layer.</summary>
    IResiliencePipelineBuilder AddRetry(IRetryStrategy retryStrategy);

    /// <summary>Adds a named retry layer resolved from <see cref="IRetryStrategyFactory"/>.</summary>
    IResiliencePipelineBuilder AddRetry(string policyName);

    /// <summary>Adds a strongly-typed retry layer resolved from <see cref="IRetryStrategy{TPolicy}"/>.</summary>
    IResiliencePipelineBuilder AddRetry<TPolicy>() where TPolicy : notnull;

    /// <summary>Adds a custom <see cref="ICircuitBreaker"/> layer.</summary>
    IResiliencePipelineBuilder AddCircuitBreaker(ICircuitBreaker circuitBreaker);

    /// <summary>Adds the default circuit breaker layer resolved from <see cref="ICircuitBreakerFactory"/>.</summary>
    IResiliencePipelineBuilder AddCircuitBreaker();

    /// <summary>Adds a named circuit breaker layer resolved from <see cref="ICircuitBreakerFactory"/>.</summary>
    IResiliencePipelineBuilder AddCircuitBreaker(string policyName);

    /// <summary>Adds a strongly-typed circuit breaker layer resolved from <see cref="ICircuitBreaker{TPolicy}"/>.</summary>
    IResiliencePipelineBuilder AddCircuitBreaker<TPolicy>() where TPolicy : notnull;
}