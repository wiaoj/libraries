using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Diagnostics;
using Wiaoj.Preconditions;
using Wiaoj.RateLimiting.Diagnostics;

namespace Wiaoj.RateLimiting.Internal;

internal sealed class DefaultRateLimiter : IRateLimiter, IDisposable {
    private readonly IServiceProvider _serviceProvider;
    private readonly IServiceProviderIsService? _serviceProviderIsService;
    private readonly RateLimitingOptions _options;
    private readonly ConcurrentDictionary<string, Lazy<IRateLimitAlgorithm>> _resolvedPolicies = new(StringComparer.Ordinal);
    private readonly Lazy<IRateLimitAlgorithm?> _defaultPolicy;
    private volatile bool _disposed;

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
        return this._resolvedPolicies.GetOrAdd(policyName,
            static (name, self) => new Lazy<IRateLimitAlgorithm>(() => self.CreatePolicy(name)), this).Value;
    }

    private IRateLimitAlgorithm CreatePolicy(string name) {
        if(this._options.Policies.TryGetValue(name, out Func<IServiceProvider, IRateLimitAlgorithm>? factory)) {
            return factory(this._serviceProvider);
        }

        throw new KeyNotFoundException($"Rate limiting policy '{name}' was not found. Register a named algorithm via AddPolicy(\"{name}\", ...).");
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(this._disposed, this);

    /// <summary>
    /// Disposes every distinct algorithm this limiter created. Instances registered in the
    /// container are left to the container. Repeated calls do nothing.
    /// </summary>
    public void Dispose() {
        if(this._disposed) return;
        this._disposed = true;

        HashSet<IRateLimitAlgorithm> seen = new(ReferenceEqualityComparer.Instance);
        if(this._defaultPolicy.IsValueCreated && this._defaultPolicy.Value is { } defaultAlgorithm) {
            Dispose(defaultAlgorithm);
        }
        foreach(Lazy<IRateLimitAlgorithm> policy in this._resolvedPolicies.Values) {
            if(policy.IsValueCreated) Dispose(policy.Value);
        }

        void Dispose(IRateLimitAlgorithm algorithm) {
            if(algorithm is not IDisposable disposable || !seen.Add(algorithm)) return;
            // ActivatorUtilities.GetServiceOrCreateInstance can return a container-owned singleton.
            if(this._serviceProviderIsService?.IsService(algorithm.GetType()) == true) return;
            disposable.Dispose();
        }
    }
}