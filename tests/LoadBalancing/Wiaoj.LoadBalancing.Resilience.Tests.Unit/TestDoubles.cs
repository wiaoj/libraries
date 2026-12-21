using Wiaoj.Resilience;

namespace Wiaoj.LoadBalancing.Resilience.Tests.Unit;

internal sealed class ScriptedCircuitBreaker : ICircuitBreaker, IRevertibleCircuitAdmission {
    private readonly object _gate = new();
    private readonly Dictionary<string, Scope> _scopes = new(StringComparer.Ordinal);

    internal bool Deny { get; set; }
    internal int FailureThreshold { get; set; } = 1;

    internal Scope For(string key) {
        lock(_gate)
            return Get(key);
    }

    internal IReadOnlyList<string> Keys {
        get {
            lock(_gate)
                return [.. _scopes.Keys];
        }
    }

    public ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        lock(_gate) {
            Scope scope = Get(key);
            scope.Acquires++;
            if(Deny || scope.State == CircuitState.Open)
                return ValueTask.FromResult(CircuitExecutionDecision.Denied(TimeSpan.FromSeconds(1)));
            if(scope.State == CircuitState.HalfOpen) {
                scope.Probes++;
                return ValueTask.FromResult(CircuitExecutionDecision.HalfOpenProbe());
            }
            return ValueTask.FromResult(CircuitExecutionDecision.Allowed());
        }
    }

    public async ValueTask<CircuitProbeAdmission> AcquireForCompositionAsync(string key,
        CancellationToken cancellationToken = default) {
        CircuitExecutionDecision decision = await TryAcquireAsync(key, cancellationToken).ConfigureAwait(false);
        IProbeReservation? reservation = decision.IsAllowed ? new ProbeReservation(this, key) : null;
        return new(decision, reservation);
    }

    private sealed class ProbeReservation(ScriptedCircuitBreaker owner, string key) : IProbeReservation {
        public ValueTask ReleaseAsync() {
            lock(owner._gate) {
                Scope scope = owner.Get(key);
                if(scope.Probes > 0)
                    scope.Probes--;
            }
            return ValueTask.CompletedTask;
        }
    }

    public ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        lock(_gate) {
            Scope scope = Get(key);
            scope.StateReads++;
            return ValueTask.FromResult(scope.State);
        }
    }

    public ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) {
        lock(_gate) {
            Scope scope = Get(key);
            scope.Successes++;
            scope.Failures = 0;
            if(scope.Probes > 0)
                scope.Probes--;
            scope.State = CircuitState.Closed;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) {
        lock(_gate) {
            Scope scope = Get(key);
            scope.FailuresRecorded++;
            scope.Failures++;
            if(scope.Probes > 0)
                scope.Probes--;
            if(scope.Failures >= FailureThreshold)
                scope.State = CircuitState.Open;
        }
        return ValueTask.CompletedTask;
    }

    private Scope Get(string key) {
        if(!_scopes.TryGetValue(key, out Scope? scope))
            _scopes[key] = scope = new();
        return scope;
    }

    internal sealed class Scope {
        internal CircuitState State { get; set; }
        internal int Failures { get; set; }
        internal int Probes { get; set; }
        internal int Acquires { get; set; }
        internal int StateReads { get; set; }
        internal int Successes { get; set; }
        internal int FailuresRecorded { get; set; }
    }
}

internal sealed class CountingPipeline : IResiliencePipeline {
    private int _calls;

    internal int Calls => Volatile.Read(ref _calls);

    public ValueTask<TResult> ExecuteAsync<TResult>(string key, Func<CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default) {
        Interlocked.Increment(ref _calls);
        return operation(cancellationToken);
    }

    public ValueTask<TResult> ExecuteAsync<TState, TResult>(string key, TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken = default) {
        Interlocked.Increment(ref _calls);
        return operation(state, cancellationToken);
    }

    public ValueTask ExecuteAsync(string key, Func<CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default) {
        Interlocked.Increment(ref _calls);
        return operation(cancellationToken);
    }

    public ValueTask ExecuteAsync<TState>(string key, TState state,
        Func<TState, CancellationToken, ValueTask> operation, CancellationToken cancellationToken = default) {
        Interlocked.Increment(ref _calls);
        return operation(state, cancellationToken);
    }
}
