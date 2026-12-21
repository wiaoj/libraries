using Microsoft.Extensions.DependencyInjection;
using Wiaoj.RateLimiting;

namespace Wiaoj.LoadBalancing.DependencyInjection;

/// <summary>One quota binding outcome: an owned permit or the original refusal.</summary>
internal readonly struct QuotaAcquisition {
    private QuotaAcquisition(RateLimitRejection? rejection, IDisposable? permit) {
        Rejection = rejection;
        Permit = permit;
    }

    internal bool IsAllowed => Rejection is null;
    internal RateLimitRejection? Rejection { get; }
    internal IDisposable? Permit { get; }

    internal static QuotaAcquisition Allowed(IDisposable? permit) => new(null, permit);
    internal static QuotaAcquisition Denied(RateLimitRejection rejection) => new(rejection, null);
}

/// <summary>A reference to one RateLimiting policy. It never evaluates partitions itself.</summary>
internal abstract class QuotaBinding<TEndpoint> {
    internal abstract bool SameAs(QuotaBinding<TEndpoint> other);

    internal abstract ValueTask<QuotaAcquisition> AcquireLogicalAsync(IServiceProvider provider,
        string? key, LoadBalancingContext context, CancellationToken cancellationToken);

    internal abstract ValueTask<QuotaAcquisition> AcquireEndpointAsync(IServiceProvider provider,
        string key, TEndpoint endpoint, EndpointId endpointId, CancellationToken cancellationToken);
}

internal sealed class NamedQuotaBinding<TEndpoint>(string policyName) : QuotaBinding<TEndpoint> {
    internal string PolicyName { get; } = policyName;

    internal override bool SameAs(QuotaBinding<TEndpoint> other) =>
        other is NamedQuotaBinding<TEndpoint> named &&
        StringComparer.Ordinal.Equals(named.PolicyName, PolicyName);

    internal override ValueTask<QuotaAcquisition> AcquireLogicalAsync(IServiceProvider provider,
        string? key, LoadBalancingContext context, CancellationToken cancellationToken) =>
        AcquireAsync(provider, key ?? throw new InvalidOperationException(
            "A named logical rate policy requires a non-null logical key or LoadBalancingContext.SessionKey."),
            cancellationToken);

    internal override ValueTask<QuotaAcquisition> AcquireEndpointAsync(IServiceProvider provider,
        string key, TEndpoint endpoint, EndpointId endpointId, CancellationToken cancellationToken) =>
        AcquireAsync(provider, key, cancellationToken);

    private async ValueTask<QuotaAcquisition> AcquireAsync(IServiceProvider provider,
        string key, CancellationToken cancellationToken) {
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var decision = await limiter.TryAcquireAsync(PolicyName, key, 1, cancellationToken).ConfigureAwait(false);
        return decision.TryGetValue(out RateLimitRejection rejection)
            ? QuotaAcquisition.Denied(rejection)
            : QuotaAcquisition.Allowed(null);
    }
}

internal sealed class TypedLogicalQuotaBinding<TEndpoint, TRequest>(
    Func<LoadBalancingContext, TRequest> selectRequest) : QuotaBinding<TEndpoint> where TRequest : notnull {
    internal Func<LoadBalancingContext, TRequest> SelectRequest { get; } = selectRequest;

    internal override bool SameAs(QuotaBinding<TEndpoint> other) =>
        other is TypedLogicalQuotaBinding<TEndpoint, TRequest> typed &&
        ReferenceEquals(typed.SelectRequest, SelectRequest);

    internal override async ValueTask<QuotaAcquisition> AcquireLogicalAsync(IServiceProvider provider,
        string? key, LoadBalancingContext context, CancellationToken cancellationToken) {
        var limiter = provider.GetRequiredService<IRequestLimiter<TRequest>>();
        var acquisition = await limiter.TryAcquireAsync(SelectRequest(context), 1, cancellationToken).ConfigureAwait(false);
        if(acquisition.TryGetValue(out IConcurrencyPermit? permit))
            return QuotaAcquisition.Allowed(permit);
        acquisition.TryGetValue(out RateLimitRejection rejection);
        return QuotaAcquisition.Denied(rejection);
    }

    internal override ValueTask<QuotaAcquisition> AcquireEndpointAsync(IServiceProvider provider,
        string key, TEndpoint endpoint, EndpointId endpointId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("A logical typed policy cannot evaluate an endpoint.");
}

/// <summary>A pre-selection workload permit or time quota. It reuses the RateLimiting rule tree.</summary>
internal abstract class WorkloadBinding<TEndpoint> {
    internal abstract bool SameAs(WorkloadBinding<TEndpoint> other);

    internal abstract ValueTask<QuotaAcquisition> AcquireAsync(IServiceProvider provider,
        LoadBalancingContext context, CancellationToken cancellationToken);
}

internal sealed class TypedConcurrencyWorkloadBinding<TEndpoint, TRequest>(
    Func<LoadBalancingContext, TRequest> selectRequest) : WorkloadBinding<TEndpoint> where TRequest : notnull {
    internal Func<LoadBalancingContext, TRequest> SelectRequest { get; } = selectRequest;

    internal override bool SameAs(WorkloadBinding<TEndpoint> other) =>
        other is TypedConcurrencyWorkloadBinding<TEndpoint, TRequest> typed &&
        ReferenceEquals(typed.SelectRequest, SelectRequest);

    internal override ValueTask<QuotaAcquisition> AcquireAsync(IServiceProvider provider,
        LoadBalancingContext context, CancellationToken cancellationToken) {
        var limiter = provider.GetRequiredService<IConcurrencyLimiter<TRequest>>();
        ConcurrencyAcquisition acquisition = limiter.TryAcquire(SelectRequest(context), cancellationToken);
        if(acquisition.TryGetValue(out IConcurrencyPermit? permit))
            return ValueTask.FromResult(QuotaAcquisition.Allowed(permit));
        acquisition.TryGetValue(out RateLimitRejection rejection);
        return ValueTask.FromResult(QuotaAcquisition.Denied(rejection));
    }
}

internal sealed class TypedRequestWorkloadBinding<TEndpoint, TRequest>(
    Func<LoadBalancingContext, TRequest> selectRequest) : WorkloadBinding<TEndpoint> where TRequest : notnull {
    internal Func<LoadBalancingContext, TRequest> SelectRequest { get; } = selectRequest;

    internal override bool SameAs(WorkloadBinding<TEndpoint> other) =>
        other is TypedRequestWorkloadBinding<TEndpoint, TRequest> typed &&
        ReferenceEquals(typed.SelectRequest, SelectRequest);

    internal override async ValueTask<QuotaAcquisition> AcquireAsync(IServiceProvider provider,
        LoadBalancingContext context, CancellationToken cancellationToken) {
        var limiter = provider.GetRequiredService<IRequestLimiter<TRequest>>();
        ConcurrencyAcquisition acquisition = await limiter.TryAcquireAsync(SelectRequest(context), 1, cancellationToken)
            .ConfigureAwait(false);
        if(acquisition.TryGetValue(out IConcurrencyPermit? permit))
            return QuotaAcquisition.Allowed(permit);
        acquisition.TryGetValue(out RateLimitRejection rejection);
        return QuotaAcquisition.Denied(rejection);
    }
}

internal sealed class TypedEndpointQuotaBinding<TEndpoint, TRequest>(
    Func<TEndpoint, EndpointId, TRequest> selectRequest) : QuotaBinding<TEndpoint> where TRequest : notnull {
    internal Func<TEndpoint, EndpointId, TRequest> SelectRequest { get; } = selectRequest;

    internal override bool SameAs(QuotaBinding<TEndpoint> other) =>
        other is TypedEndpointQuotaBinding<TEndpoint, TRequest> typed &&
        ReferenceEquals(typed.SelectRequest, SelectRequest);

    internal override ValueTask<QuotaAcquisition> AcquireLogicalAsync(IServiceProvider provider,
        string? key, LoadBalancingContext context, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("An endpoint typed policy cannot evaluate logical admission.");

    internal override async ValueTask<QuotaAcquisition> AcquireEndpointAsync(IServiceProvider provider,
        string key, TEndpoint endpoint, EndpointId endpointId, CancellationToken cancellationToken) {
        var limiter = provider.GetRequiredService<IRequestLimiter<TRequest>>();
        var acquisition = await limiter.TryAcquireAsync(SelectRequest(endpoint, endpointId), 1, cancellationToken)
            .ConfigureAwait(false);
        if(acquisition.TryGetValue(out IConcurrencyPermit? permit))
            return QuotaAcquisition.Allowed(permit);
        acquisition.TryGetValue(out RateLimitRejection rejection);
        return QuotaAcquisition.Denied(rejection);
    }
}

/// <summary>
/// The policy references owned by one pool/DI key. The same instance is shared by the pool and
/// its endpoint callbacks; a staging copy makes one callback atomic.
/// </summary>
internal sealed class LoadBalancingRateLimitingRegistration<TEndpoint> {
    private readonly Lock _gate = new();
    private readonly Dictionary<EndpointId, QuotaBinding<TEndpoint>> _endpointOverrides = [];
    private QuotaBinding<TEndpoint>? _logical;
    private QuotaBinding<TEndpoint>? _endpoint;
    private WorkloadBinding<TEndpoint>? _workload;

    internal LoadBalancingRateLimitingRegistration() : this(Guid.NewGuid().ToString("N")) { }

    private LoadBalancingRateLimitingRegistration(string keyPrefix) => KeyPrefix = keyPrefix;

    /// <summary>An in-process namespace that keeps equal endpoint IDs in different pools apart.</summary>
    internal string KeyPrefix { get; }

    internal QuotaBinding<TEndpoint>? Logical {
        get { lock(_gate) return _logical; }
    }

    internal QuotaBinding<TEndpoint>? Endpoint {
        get { lock(_gate) return _endpoint; }
    }

    internal WorkloadBinding<TEndpoint>? Workload {
        get { lock(_gate) return _workload; }
    }

    internal LoadBalancingRateLimitingRegistration<TEndpoint> Clone() {
        lock(_gate) {
            var copy = new LoadBalancingRateLimitingRegistration<TEndpoint>(KeyPrefix) {
                _logical = _logical,
                _endpoint = _endpoint,
                _workload = _workload
            };
            foreach(var pair in _endpointOverrides)
                copy._endpointOverrides.Add(pair.Key, pair.Value);
            return copy;
        }
    }

    internal void SetLogical(QuotaBinding<TEndpoint> binding) {
        lock(_gate) {
            if(_logical is null) {
                _logical = binding;
                return;
            }
            if(!_logical.SameAs(binding))
                throw Conflict("logical");
        }
    }

    internal void SetWorkload(WorkloadBinding<TEndpoint> binding) {
        lock(_gate) {
            if(_workload is null) {
                _workload = binding;
                return;
            }
            if(!_workload.SameAs(binding))
                throw Conflict("workload");
        }
    }

    internal void SetEndpoint(QuotaBinding<TEndpoint>? binding, EndpointId? endpointId) {
        lock(_gate) {
            if(endpointId is { } id) {
                if(_endpointOverrides.TryGetValue(id, out var existing)) {
                    if(!existing.SameAs(binding!))
                        throw Conflict($"endpoint '{id}'");
                    return;
                }
                _endpointOverrides.Add(id, binding!);
                return;
            }

            if(_endpoint is null) {
                _endpoint = binding;
                return;
            }
            if(!_endpoint.SameAs(binding!))
                throw Conflict("endpoint");
        }
    }

    internal QuotaBinding<TEndpoint>? ForEndpoint(EndpointId endpointId) {
        lock(_gate) {
            return _endpointOverrides.TryGetValue(endpointId, out var binding) ? binding : _endpoint;
        }
    }

    /// <summary>Merges a staged copy, assigning nothing when any reference conflicts.</summary>
    internal void Commit(LoadBalancingRateLimitingRegistration<TEndpoint> staged) {
        lock(_gate) {
            if(staged._logical is { } logical && _logical is { } currentLogical && !currentLogical.SameAs(logical))
                throw Conflict("logical");
            if(staged._endpoint is { } endpoint && _endpoint is { } currentEndpoint && !currentEndpoint.SameAs(endpoint))
                throw Conflict("endpoint");
            if(staged._workload is { } workload && _workload is { } currentWorkload && !currentWorkload.SameAs(workload))
                throw Conflict("workload");
            foreach(var pair in staged._endpointOverrides) {
                if(_endpointOverrides.TryGetValue(pair.Key, out var current) && !current.SameAs(pair.Value))
                    throw Conflict($"endpoint '{pair.Key}'");
            }

            _logical ??= staged._logical;
            _endpoint ??= staged._endpoint;
            _workload ??= staged._workload;
            foreach(var pair in staged._endpointOverrides)
                _endpointOverrides.TryAdd(pair.Key, pair.Value);
        }
    }

    private static InvalidOperationException Conflict(string slot) =>
        new($"A different rate limiting policy is already bound to the {slot} slot of this registration.");
}
