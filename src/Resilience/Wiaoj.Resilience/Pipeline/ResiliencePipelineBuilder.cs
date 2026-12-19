using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.Resilience.Internal;

namespace Wiaoj.Resilience;

/// <summary>
/// Fluent builder for composing ordered resilience layers into an <see cref="IResiliencePipeline"/>.
/// </summary>
public sealed class ResiliencePipelineBuilder : IResiliencePipelineBuilder {
    private readonly IServiceProvider? _serviceProvider;
    private readonly List<IResiliencePipelineStep> _steps = [];

    /// <summary>
    /// Initializes a new standalone instance of the <see cref="ResiliencePipelineBuilder"/> class.
    /// </summary>
    public ResiliencePipelineBuilder() { }

    internal ResiliencePipelineBuilder(IServiceProvider serviceProvider) {
        Preca.ThrowIfNull(serviceProvider);
        this._serviceProvider = serviceProvider;
    }

    /// <summary>Adds a fixed timeout layer with the specified deadline.</summary>
    public ResiliencePipelineBuilder AddTimeout(TimeSpan timeout) {
        Preca.ThrowIfNegativeOrZero(timeout);

        TimeProvider timeProvider = this._serviceProvider?.GetService<TimeProvider>() ?? TimeProvider.System;
        ILogger<FixedTimeoutStrategy> logger = this._serviceProvider?.GetService<ILogger<FixedTimeoutStrategy>>()
            ?? NullLogger<FixedTimeoutStrategy>.Instance;

        this._steps.Add(new TimeoutPipelineStep(new FixedTimeoutStrategy(timeout, timeProvider, logger), ResiliencePipelineStepBinding.Configured));
        return this;
    }

    /// <summary>Adds a custom <see cref="ITimeoutStrategy"/> layer.</summary>
    public ResiliencePipelineBuilder AddTimeout(ITimeoutStrategy timeoutStrategy) {
        Preca.ThrowIfNull(timeoutStrategy);

        this._steps.Add(new TimeoutPipelineStep(timeoutStrategy, ResiliencePipelineStepBinding.Instance));
        return this;
    }

    /// <summary>Adds a named timeout layer resolved from <see cref="ITimeoutStrategyFactory"/>.</summary>
    public ResiliencePipelineBuilder AddTimeout(string policyName) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);

        IServiceProvider sp = this.RequireServiceProvider();
        ITimeoutStrategy strategy = sp.GetRequiredService<ITimeoutStrategyFactory>().Create(policyName);
        this._steps.Add(new TimeoutPipelineStep(strategy, ResiliencePipelineStepBinding.Named));
        return this;
    }

    /// <summary>Adds a strongly-typed timeout layer resolved from <see cref="ITimeoutStrategy{TPolicy}"/>.</summary>
    public ResiliencePipelineBuilder AddTimeout<TPolicy>() where TPolicy : notnull {
        IServiceProvider sp = this.RequireServiceProvider();
        ITimeoutStrategy strategy = sp.GetRequiredService<ITimeoutStrategy<TPolicy>>();
        this._steps.Add(new TimeoutPipelineStep(strategy, ResiliencePipelineStepBinding.Typed));
        return this;
    }

    /// <summary>Adds a retry layer using default <see cref="RetryOptions"/>.</summary>
    public ResiliencePipelineBuilder AddRetry() {
        return this.AddRetry(new RetryOptions());
    }

    /// <summary>Adds a retry layer configured via the provided delegate.</summary>
    public ResiliencePipelineBuilder AddRetry(Action<RetryOptions> configure) {
        Preca.ThrowIfNull(configure);

        RetryOptions options = new();
        configure(options);
        return this.AddRetry(options);
    }

    /// <summary>Adds a retry layer using the specified <see cref="RetryOptions"/> instance.</summary>
    public ResiliencePipelineBuilder AddRetry(RetryOptions options) {
        Preca.ThrowIfNull(options);
        options.Validate();

        TimeProvider timeProvider = this._serviceProvider?.GetService<TimeProvider>() ?? TimeProvider.System;
        ILogger<RetryStrategy> logger = this._serviceProvider?.GetService<ILogger<RetryStrategy>>()
            ?? NullLogger<RetryStrategy>.Instance;

        this._steps.Add(new RetryPipelineStep(new RetryStrategy(options, timeProvider, logger), ResiliencePipelineStepBinding.Configured));
        return this;
    }

    /// <summary>Adds a custom <see cref="IRetryStrategy"/> layer.</summary>
    public ResiliencePipelineBuilder AddRetry(IRetryStrategy retryStrategy) {
        Preca.ThrowIfNull(retryStrategy);

        this._steps.Add(new RetryPipelineStep(retryStrategy, ResiliencePipelineStepBinding.Instance));
        return this;
    }

    /// <summary>Adds a named retry layer resolved from <see cref="IRetryStrategyFactory"/>.</summary>
    public ResiliencePipelineBuilder AddRetry(string policyName) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);

        IServiceProvider sp = this.RequireServiceProvider();
        IRetryStrategy strategy = sp.GetRequiredService<IRetryStrategyFactory>().Create(policyName);
        this._steps.Add(new RetryPipelineStep(strategy, ResiliencePipelineStepBinding.Named));
        return this;
    }

    /// <summary>Adds a strongly-typed retry layer resolved from <see cref="IRetryStrategy{TPolicy}"/>.</summary>
    public ResiliencePipelineBuilder AddRetry<TPolicy>() where TPolicy : notnull {
        IServiceProvider sp = this.RequireServiceProvider();
        IRetryStrategy strategy = sp.GetRequiredService<IRetryStrategy<TPolicy>>();
        this._steps.Add(new RetryPipelineStep(strategy, ResiliencePipelineStepBinding.Typed));
        return this;
    }

    /// <summary>Adds a custom <see cref="ICircuitBreaker"/> layer.</summary>
    public ResiliencePipelineBuilder AddCircuitBreaker(ICircuitBreaker circuitBreaker) {
        Preca.ThrowIfNull(circuitBreaker);

        this._steps.Add(new CircuitBreakerPipelineStep(circuitBreaker, ResiliencePipelineStepBinding.Instance));
        return this;
    }

    /// <summary>Adds the default circuit breaker layer resolved from <see cref="ICircuitBreakerFactory"/>.</summary>
    public ResiliencePipelineBuilder AddCircuitBreaker() {
        IServiceProvider sp = this.RequireServiceProvider();
        ICircuitBreaker breaker = sp.GetRequiredService<ICircuitBreakerFactory>().Create();
        this._steps.Add(new CircuitBreakerPipelineStep(breaker, ResiliencePipelineStepBinding.Default));
        return this;
    }

    /// <summary>Adds a named circuit breaker layer resolved from <see cref="ICircuitBreakerFactory"/>.</summary>
    public ResiliencePipelineBuilder AddCircuitBreaker(string policyName) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);

        IServiceProvider sp = this.RequireServiceProvider();
        ICircuitBreaker breaker = sp.GetRequiredService<ICircuitBreakerFactory>().Create(policyName);
        this._steps.Add(new CircuitBreakerPipelineStep(breaker, ResiliencePipelineStepBinding.Named));
        return this;
    }

    /// <summary>Adds a strongly-typed circuit breaker layer resolved from <see cref="ICircuitBreaker{TPolicy}"/>.</summary>
    public ResiliencePipelineBuilder AddCircuitBreaker<TPolicy>() where TPolicy : notnull {
        IServiceProvider sp = this.RequireServiceProvider();
        ICircuitBreaker breaker = sp.GetRequiredService<ICircuitBreaker<TPolicy>>();
        this._steps.Add(new CircuitBreakerPipelineStep(breaker, ResiliencePipelineStepBinding.Typed));
        return this;
    }

    /// <summary>
    /// Builds the configured <see cref="IResiliencePipeline"/> instance.
    /// </summary>
    /// <returns>An <see cref="IResiliencePipeline"/> executing the configured layers in order.</returns>
    public IResiliencePipeline Build() {
        return new CompositeResiliencePipeline(this._steps.ToArray());
    }

    private IServiceProvider RequireServiceProvider() {
        if(this._serviceProvider is null) {
            throw new InvalidOperationException(
                "Resolving named or typed policies requires dependency injection. Pass an explicit strategy instance or register via AddWiaojResilience.");
        }

        return this._serviceProvider;
    }

    IResiliencePipelineBuilder IResiliencePipelineBuilder.AddTimeout(TimeSpan timeout) => this.AddTimeout(timeout);
    IResiliencePipelineBuilder IResiliencePipelineBuilder.AddTimeout(ITimeoutStrategy timeoutStrategy) => this.AddTimeout(timeoutStrategy);
    IResiliencePipelineBuilder IResiliencePipelineBuilder.AddTimeout(string policyName) => this.AddTimeout(policyName);
    IResiliencePipelineBuilder IResiliencePipelineBuilder.AddTimeout<TPolicy>() => this.AddTimeout<TPolicy>();
    IResiliencePipelineBuilder IResiliencePipelineBuilder.AddRetry() => this.AddRetry();
    IResiliencePipelineBuilder IResiliencePipelineBuilder.AddRetry(Action<RetryOptions> configure) => this.AddRetry(configure);
    IResiliencePipelineBuilder IResiliencePipelineBuilder.AddRetry(RetryOptions options) => this.AddRetry(options);
    IResiliencePipelineBuilder IResiliencePipelineBuilder.AddRetry(IRetryStrategy retryStrategy) => this.AddRetry(retryStrategy);
    IResiliencePipelineBuilder IResiliencePipelineBuilder.AddRetry(string policyName) => this.AddRetry(policyName);
    IResiliencePipelineBuilder IResiliencePipelineBuilder.AddRetry<TPolicy>() => this.AddRetry<TPolicy>();
    IResiliencePipelineBuilder IResiliencePipelineBuilder.AddCircuitBreaker(ICircuitBreaker circuitBreaker) => this.AddCircuitBreaker(circuitBreaker);
    IResiliencePipelineBuilder IResiliencePipelineBuilder.AddCircuitBreaker() => this.AddCircuitBreaker();
    IResiliencePipelineBuilder IResiliencePipelineBuilder.AddCircuitBreaker(string policyName) => this.AddCircuitBreaker(policyName);
    IResiliencePipelineBuilder IResiliencePipelineBuilder.AddCircuitBreaker<TPolicy>() => this.AddCircuitBreaker<TPolicy>();
}