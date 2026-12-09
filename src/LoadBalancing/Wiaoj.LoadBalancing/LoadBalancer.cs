using System.Diagnostics.CodeAnalysis;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

public sealed class LoadBalancer<T> : ILoadBalancerDiagnostics<T> {
    private readonly EndpointPool<T> _pool;
    private readonly ILoadBalancingPolicy<T> _policy;
    private readonly LoadBalancerOptions<T> _options;

    /// <summary>Creates a selector with a private endpoint pool.</summary>
    public LoadBalancer(
        IEnumerable<EndpointDefinition<T>> definitions,
        ILoadBalancingPolicy<T> policy)
        : this(new EndpointPool<T>(definitions), policy) {
    }

    /// <summary>Creates a selector with a private endpoint pool and custom selection options.</summary>
    public LoadBalancer(
        IEnumerable<EndpointDefinition<T>> definitions,
        ILoadBalancingPolicy<T> policy,
        LoadBalancerOptions<T> options)
        : this(new EndpointPool<T>(definitions), policy, options) {
    }

    /// <summary>Creates a selector whose reservations are shared with other selectors on this pool.</summary>
    public LoadBalancer(
        EndpointPool<T> pool,
        ILoadBalancingPolicy<T> policy)
        : this(pool, policy, LoadBalancerOptions<T>.Default) {
    }

    /// <summary>Creates a selector with a shared pool and custom selection options.</summary>
    public LoadBalancer(
        EndpointPool<T> pool,
        ILoadBalancingPolicy<T> policy,
        LoadBalancerOptions<T> options) {
        Preca.ThrowIfNull(pool);
        Preca.ThrowIfNull(policy);
        Preca.ThrowIfNull(options);

        _pool = pool;
        _policy = policy;
        _options = options;
    }

    public string PolicyName => _policy.Name;

    /// <summary>Read-only diagnostics for the pool used by this selector.</summary>
    public IReadOnlyList<IEndpointState<T>> Endpoints => _pool.Endpoints;

    public bool TryAcquire(
        in LoadBalancingContext context,
        [NotNullWhen(true)] out ILoadBalancerLease<T>? lease) =>
        TryAcquire(in context, out lease, out _);

    /// <summary>Attempts to reserve a backend and reports the outcome of that decision.</summary>
    public bool TryAcquire(
        in LoadBalancingContext context,
        [NotNullWhen(true)] out ILoadBalancerLease<T>? lease,
        out LoadBalancingDecision decision) =>
        _pool.Decide(_policy, _options, in context, preview: false, out lease, out decision);

    internal IReadOnlyList<IEndpointState<T>> CaptureSelectionSnapshot() => _pool.Endpoints;

    /// <inheritdoc />
    public bool TryAcquireExcluding(in LoadBalancingContext context, IReadOnlySet<EndpointId> excluded,
        [NotNullWhen(true)] out ILoadBalancerLease<T>? lease) {
        Preca.ThrowIfNull(excluded, static () => new ArgumentNullException(nameof(excluded)));
        return _pool.Decide(_policy, _options, in context, preview: false, out lease, out _, excluded: excluded);
    }

    internal bool TryAcquireExcluding(in LoadBalancingContext context,
        IReadOnlyList<IEndpointState<T>> expectedSnapshot, IReadOnlySet<EndpointId>? excluded,
        [NotNullWhen(true)] out ILoadBalancerLease<T>? lease, out LoadBalancingDecision decision) =>
        _pool.Decide(_policy, _options, in context, preview: false, out lease, out decision, expectedSnapshot, excluded);

    /// <summary>Explains a candidate selection without reserving or advancing a policy.</summary>
    /// <remarks>A selector with a custom filter does not support preview.</remarks>
    public LoadBalancingDecision Preview(in LoadBalancingContext context) {
        _pool.Decide(_policy, _options, in context, preview: true, out _, out var decision);
        return decision;
    }
}
