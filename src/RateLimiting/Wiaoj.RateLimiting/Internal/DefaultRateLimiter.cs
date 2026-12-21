using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Diagnostics;
using Wiaoj.Preconditions;
using Wiaoj.RateLimiting.Diagnostics;

namespace Wiaoj.RateLimiting.Internal;

/// <summary>
/// Resolves and caches the named and default rate limiting algorithms.
/// </summary>
/// <remarks>
/// Disposal ownership is type-based at the top level: a resolved algorithm whose concrete type is
/// registered in the container is left to the container, everything else is disposed here. That
/// means a wrapper around a container singleton is treated as owned, while a separately created
/// instance of a registered type is left to the container. Register algorithms directly when they
/// are shared with the container.
/// </remarks>
internal sealed class DefaultRateLimiter : IRateLimiter, IDisposable {
    private readonly IServiceProvider _serviceProvider;
    private readonly IServiceProviderIsService? _serviceProviderIsService;
    private readonly RateLimitingOptions _options;
    private readonly ConcurrentDictionary<string, Lazy<IRateLimitAlgorithm>> _resolvedPolicies = new(StringComparer.Ordinal);
    private readonly Lazy<IRateLimitAlgorithm?> _defaultPolicy;
    private int _disposed;

    public DefaultRateLimiter(
        IServiceProvider serviceProvider,
        IOptions<RateLimitingOptions> options) {
        Preca.ThrowIfNull(serviceProvider);
        Preca.ThrowIfNull(options);

        this._serviceProvider = serviceProvider;
        this._serviceProviderIsService = serviceProvider.GetService<IServiceProviderIsService>();
        this._options = options.Value;

        this._defaultPolicy = new Lazy<IRateLimitAlgorithm?>(() => {
            return this._options.DefaultPolicy?.Invoke(this._serviceProvider);
        });
    }

    public ValueTask<RateLimitDecision> TryAcquireAsync(
        string policyName,
        string key,
        int cost,
        CancellationToken cancellationToken) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);

        IRateLimitAlgorithm policy = GetPolicy(policyName);
        return TracedAcquireAsync(policy, policyName, key, cost, cancellationToken);
    }

    public ValueTask<RateLimitDecision> TryAcquireAsync(
        string key,
        int cost,
        CancellationToken cancellationToken) {
        ThrowIfDisposed();
        IRateLimitAlgorithm? defaultAlgorithm = this._defaultPolicy.Value;
        if(defaultAlgorithm is null) {
            throw new InvalidOperationException("No default rate limiting policy is configured. Use UseDefaultPolicy(...) during setup.");
        }

        return TracedAcquireAsync(defaultAlgorithm, RateLimitingTracing.DefaultPolicyName, key, cost, cancellationToken);
    }

    private static async ValueTask<RateLimitDecision> TracedAcquireAsync(
        IRateLimitAlgorithm algorithm,
        string policyName,
        string key,
        int cost,
        CancellationToken cancellationToken) {

        using Activity? activity = RateLimitingTracing.StartAcquire(policyName, cost);

        RateLimitDecision decision = await algorithm.TryAcquireAsync(key, cost, cancellationToken).ConfigureAwait(false);
        RateLimitingTracing.RecordDecision(activity, decision);

        return decision;
    }

    public IRateLimitAlgorithm GetPolicy(string policyName) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);
        ThrowIfDisposed();

        // Lazy keeps a single winning factory: the dictionary may discard losing Lazy instances,
        // but an unevaluated Lazy has created no timer-owning algorithm to leak.
        Lazy<IRateLimitAlgorithm> policy = this._resolvedPolicies.GetOrAdd(policyName,
            static (name, self) => new Lazy<IRateLimitAlgorithm>(() => self.CreatePolicy(name)), this);

        // Dispose may have run between the first check and GetOrAdd. Remove the late entry so it
        // cannot be evaluated after disposal, and dispose it if another thread already evaluated it.
        if(this.IsDisposed) {
            if(this._resolvedPolicies.TryRemove(new KeyValuePair<string, Lazy<IRateLimitAlgorithm>>(policyName, policy))
                && policy.IsValueCreated) {
                DisposeAlgorithm(policy.Value);
            }
            ThrowIfDisposed();
        }

        return policy.Value;
    }

    private IRateLimitAlgorithm CreatePolicy(string name) {
        if(this._options.Policies.TryGetValue(name, out Func<IServiceProvider, IRateLimitAlgorithm>? factory)) {
            return factory(this._serviceProvider);
        }

        throw new KeyNotFoundException($"Rate limiting policy '{name}' was not found. Register a named algorithm via AddPolicy(\"{name}\", ...).");
    }

    private bool IsDisposed => Volatile.Read(ref this._disposed) != 0;

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(this.IsDisposed, this);

    /// <summary>
    /// Disposes every distinct algorithm this limiter created. Instances registered in the
    /// container are left to the container. Repeated and concurrent calls do nothing extra.
    /// </summary>
    public void Dispose() {
        if(Interlocked.Exchange(ref this._disposed, 1) != 0) return;

        HashSet<IRateLimitAlgorithm> seen = new(ReferenceEqualityComparer.Instance);
        if(this._defaultPolicy.IsValueCreated && this._defaultPolicy.Value is { } defaultAlgorithm) {
            Dispose(defaultAlgorithm);
        }
        foreach(Lazy<IRateLimitAlgorithm> policy in this._resolvedPolicies.Values) {
            if(policy.IsValueCreated) Dispose(policy.Value);
        }

        void Dispose(IRateLimitAlgorithm algorithm) {
            if(seen.Add(algorithm)) DisposeAlgorithm(algorithm);
        }
    }

    private void DisposeAlgorithm(IRateLimitAlgorithm algorithm) {
        if(algorithm is not IDisposable disposable) return;
        // ActivatorUtilities.GetServiceOrCreateInstance can return a container-owned singleton.
        if(this._serviceProviderIsService?.IsService(algorithm.GetType()) == true) return;
        disposable.Dispose();
    }
}