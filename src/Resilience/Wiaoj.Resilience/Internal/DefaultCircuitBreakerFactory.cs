using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using Wiaoj.Resilience.DependencyInjection;

namespace Wiaoj.Resilience.Internal;

internal sealed class DefaultCircuitBreakerFactory : ICircuitBreakerFactory {
    private readonly IServiceProvider _serviceProvider;
    private readonly ResilienceOptions _options;
    private readonly ConcurrentDictionary<string, Lazy<ICircuitBreaker>> _resolvedBreakers = new(StringComparer.Ordinal);
    private readonly Lazy<ICircuitBreaker?> _defaultBreaker;

    public DefaultCircuitBreakerFactory(
        IServiceProvider serviceProvider,
        IOptions<ResilienceOptions> options) {
        Preca.ThrowIfNull(serviceProvider);
        Preca.ThrowIfNull(options);

        this._serviceProvider = serviceProvider;
        this._options = options.Value;
        this._defaultBreaker = new Lazy<ICircuitBreaker?>(() => this._options.DefaultPolicy?.Invoke(this._serviceProvider) is { } breaker
            ? this.Guard(breaker)
            : null);
    }

    public ICircuitBreaker Create(string policyName) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);

        if(this._resolvedBreakers.TryGetValue(policyName, out Lazy<ICircuitBreaker>? published)) {
            return published.Value;
        }

        if(!this._options.Policies.TryGetValue(policyName, out Func<IServiceProvider, ICircuitBreaker>? factory)) {
            throw new KeyNotFoundException($"Circuit breaker policy '{policyName}' was not found. Ensure it is registered via AddWiaojResilience.");
        }

        return this._resolvedBreakers.GetOrAdd(policyName, static (name, state) =>
            state.Owner.PrepareEntry(name, state.Factory), (Owner: this, Factory: factory)).Value;
    }

    private Lazy<ICircuitBreaker> PrepareEntry(string name, Func<IServiceProvider, ICircuitBreaker> factory) {
        // Only the published Lazy can run construction; eviction is owned by that executing callback.
        Lazy<ICircuitBreaker>? entry = null;
        entry = new Lazy<ICircuitBreaker>(() => {
            try {
                return this.Guard(factory(this._serviceProvider));
            }
            catch {
                this._resolvedBreakers.TryRemove(new KeyValuePair<string, Lazy<ICircuitBreaker>>(name, entry!));
                throw;
            }
        });
        return entry;
    }

    public ICircuitBreaker Create() {
        ICircuitBreaker? breaker = this._defaultBreaker.Value;
        if(breaker is null) {
            throw new InvalidOperationException("No default circuit breaker policy is configured. Use UseDefault... during setup.");
        }
        return breaker;
    }

    /// <summary>Wraps a breaker so it fails open on store failure, when the application asked for that.</summary>
    private ICircuitBreaker Guard(ICircuitBreaker breaker) {
        if(this._options.FailOpenOnStorageFailure is not { } resilient || breaker is ResilientCircuitBreaker) {
            return breaker;
        }

        ILogger<ResilientCircuitBreaker> logger = this._serviceProvider.GetService<ILogger<ResilientCircuitBreaker>>()
            ?? NullLogger<ResilientCircuitBreaker>.Instance;

        return new ResilientCircuitBreaker(breaker, resilient, logger);
    }
}

internal sealed class TypedCircuitBreakerWrapper<TPolicy>(ICircuitBreakerFactory factory)
    : ICircuitBreaker<TPolicy>, IRevertibleCircuitAdmission where TPolicy : notnull {

    private static readonly string PolicyName = typeof(TPolicy).Name;
    private Lazy<ICircuitBreaker>? _inner;

    private ICircuitBreaker Inner {
        get {
            Lazy<ICircuitBreaker>? published = Volatile.Read(ref this._inner);
            if(published is null) {
                Lazy<ICircuitBreaker> prepared = this.PrepareEntry();
                published = Interlocked.CompareExchange(ref this._inner, prepared, null) ?? prepared;
            }

            return published.Value;
        }
    }

    private Lazy<ICircuitBreaker> PrepareEntry() {
        Lazy<ICircuitBreaker>? entry = null;
        entry = new Lazy<ICircuitBreaker>(() => {
            try {
                return factory.Create(PolicyName);
            }
            catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) {
                // Clear only this failed construction, not an unrelated or recursively resolved one.
                _ = Interlocked.CompareExchange(ref this._inner, null, entry!);
                throw;
            }
        });
        return entry;
    }

    public ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default) {
        return this.Inner.TryAcquireAsync(key, cancellationToken);
    }

    ValueTask<CircuitProbeAdmission> IRevertibleCircuitAdmission.AcquireForCompositionAsync(string key, CancellationToken cancellationToken) =>
        CircuitProbeAdmission.AcquireAsync(this.Inner, key, cancellationToken);

    public ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) {
        return this.Inner.GetStateAsync(key, cancellationToken);
    }

    public ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) {
        return this.Inner.OnSuccessAsync(key, cancellationToken);
    }

    public ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) {
        return this.Inner.OnFailureAsync(key, cancellationToken);
    }
}