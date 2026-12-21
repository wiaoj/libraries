using Wiaoj.Preconditions;

namespace Wiaoj.Resilience;

/// <summary>
/// Applies a node-local manual hold before an inner circuit breaker and fences late
/// operation outcomes against the version observed at admission.
/// </summary>
/// <remarks>
/// <para>
/// A hold denies new admission; it does not cancel work that was already admitted.
/// The <see cref="ExecuteAsync{TState, TResult}"/> path records its outcome only while
/// the scope version still matches the one observed at admission, so a callback from
/// before an isolate or Resume cannot mutate the automatic circuit afterwards.
/// </para>
/// <para>
/// The bare <see cref="TryAcquireAsync"/> plus <see cref="OnSuccessAsync"/> /
/// <see cref="OnFailureAsync"/> pair carries no acquisition identity and is therefore
/// not fenced. Use the execution overloads when fencing matters.
/// </para>
/// <para>
/// For a composite, place one instance around the whole composite for a top-level hold,
/// and give each child its own instance and distinct scope for a child hold. Nesting the
/// same scope twice can deadlock on the scope gate.
/// </para>
/// </remarks>
public sealed class ManuallyControlledCircuitBreaker : ICircuitBreaker {
    private readonly ICircuitBreaker _inner;
    private readonly CircuitBreakerManualControl _manualControl;
    private readonly string _scope;
    private readonly TimeSpan _isolationRetryAfter;

    private const int DefaultIsolationRetryAfterSeconds = 1;

    /// <summary>Initializes a hold layer over <paramref name="inner"/> with the default advisory retry delay.</summary>
    /// <param name="inner">The circuit breaker that makes the automatic admission decision.</param>
    /// <param name="manualControl">The node-local hold record shared by the scopes it manages.</param>
    /// <param name="scope">The explicit policy or target scope this instance consults.</param>
    /// <exception cref="ArgumentNullException">Thrown when a required argument is null.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="scope"/> is empty or whitespace.</exception>
    public ManuallyControlledCircuitBreaker(
        ICircuitBreaker inner,
        CircuitBreakerManualControl manualControl,
        string scope)
        : this(inner, manualControl, scope, TimeSpan.FromSeconds(DefaultIsolationRetryAfterSeconds)) { }

    /// <summary>Initializes a hold layer over <paramref name="inner"/> with an explicit advisory retry delay.</summary>
    /// <param name="inner">The circuit breaker that makes the automatic admission decision.</param>
    /// <param name="manualControl">The node-local hold record shared by the scopes it manages.</param>
    /// <param name="scope">The explicit policy or target scope this instance consults.</param>
    /// <param name="isolationRetryAfter">The advisory delay reported while a hold denies admission.</param>
    /// <exception cref="ArgumentNullException">Thrown when a required argument is null.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="scope"/> is empty or whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="isolationRetryAfter"/> is negative.</exception>
    public ManuallyControlledCircuitBreaker(
        ICircuitBreaker inner,
        CircuitBreakerManualControl manualControl,
        string scope,
        TimeSpan isolationRetryAfter) {
        Preca.ThrowIfNull(inner);
        Preca.ThrowIfNull(manualControl);
        Preca.ThrowIfNullOrWhiteSpace(scope);
        if(isolationRetryAfter < TimeSpan.Zero) {
            throw new ArgumentOutOfRangeException(nameof(isolationRetryAfter), "The advisory retry delay must not be negative.");
        }

        this._inner = inner;
        this._manualControl = manualControl;
        this._scope = scope;
        this._isolationRetryAfter = isolationRetryAfter;
    }

    /// <summary>Gets the explicit scope this instance consults.</summary>
    public string Scope => this._scope;

    /// <inheritdoc/>
    public async ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        cancellationToken.ThrowIfCancellationRequested();
        SemaphoreSlim gate = this._manualControl.GateFor(this._scope);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            if(this._manualControl.GetSnapshot(this._scope).IsIsolated) {
                return CircuitExecutionDecision.Denied(this._isolationRetryAfter);
            }

            return await this._inner.TryAcquireAsync(key, cancellationToken).ConfigureAwait(false);
        } finally {
            gate.Release();
        }
    }

    /// <inheritdoc/>
    public async ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        // An isolated target is not a routing candidate, even before the automatic tier is read.
        if(this._manualControl.GetSnapshot(this._scope).IsIsolated) {
            return CircuitState.Open;
        }

        return await this._inner.GetStateAsync(key, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) =>
        this._inner.OnSuccessAsync(key, cancellationToken);

    /// <inheritdoc/>
    public ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) =>
        this._inner.OnFailureAsync(key, cancellationToken);

    /// <summary>Executes an operation with a fenced manual hold in front of the automatic circuit.</summary>
    /// <typeparam name="TState">The type of the state passed to the operation.</typeparam>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="key">The key identifying the protected operation.</param>
    /// <param name="state">The value passed to the operation.</param>
    /// <param name="operation">The callback receiving the state and caller cancellation token.</param>
    /// <param name="cancellationToken">A token that observes cancellation requested by the caller.</param>
    /// <returns>The operation result.</returns>
    /// <exception cref="CircuitBreakerOpenException">Thrown when a hold or the automatic circuit denies execution.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the caller cancels execution.</exception>
    public async ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();

        long observedVersion = await this.AcquireFencedAsync(key, cancellationToken).ConfigureAwait(false);
        TResult result;
        try {
            result = await operation(state, cancellationToken).ConfigureAwait(false);
        } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            throw;
        } catch(Exception error) {
            if(error is not CircuitAttemptSettledException)
                await this.RecordPreservingFailureAsync(success: false, key, observedVersion, cancellationToken).ConfigureAwait(false);
            throw;
        }

        await this.RecordPreservingFailureAsync(success: true, key, observedVersion, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>Executes a non-returning operation with a fenced manual hold in front of the automatic circuit.</summary>
    /// <typeparam name="TState">The type of the state passed to the operation.</typeparam>
    /// <param name="key">The key identifying the protected operation.</param>
    /// <param name="state">The value passed to the operation.</param>
    /// <param name="operation">The callback receiving the state and caller cancellation token.</param>
    /// <param name="cancellationToken">A token that observes cancellation requested by the caller.</param>
    /// <exception cref="CircuitBreakerOpenException">Thrown when a hold or the automatic circuit denies execution.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the caller cancels execution.</exception>
    public async ValueTask ExecuteAsync<TState>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();

        long observedVersion = await this.AcquireFencedAsync(key, cancellationToken).ConfigureAwait(false);
        try {
            await operation(state, cancellationToken).ConfigureAwait(false);
        } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            throw;
        } catch(Exception error) {
            if(error is not CircuitAttemptSettledException)
                await this.RecordPreservingFailureAsync(success: false, key, observedVersion, cancellationToken).ConfigureAwait(false);
            throw;
        }

        await this.RecordPreservingFailureAsync(success: true, key, observedVersion, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<long> AcquireFencedAsync(
        string key,
        CancellationToken cancellationToken) {
        SemaphoreSlim gate = this._manualControl.GateFor(this._scope);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            CircuitControlSnapshot snapshot = this._manualControl.GetSnapshot(this._scope);
            if(snapshot.IsIsolated) {
                throw new CircuitBreakerOpenException(key, this._isolationRetryAfter);
            }

            CircuitProbeAdmission admission = await CircuitProbeAdmission.AcquireAsync(this._inner, key, cancellationToken)
                .ConfigureAwait(false);
            if(cancellationToken.IsCancellationRequested) {
                await admission.ReleaseUnusedAsync(key).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }

            if(!admission.Decision.IsAllowed) {
                throw new CircuitBreakerOpenException(key, admission.Decision.RetryAfter);
            }

            return snapshot.Version;
        } finally {
            gate.Release();
        }
    }

    // A bookkeeping failure never replaces the operation's own result or exception.
    private async ValueTask RecordPreservingFailureAsync(
        bool success,
        string key,
        long observedVersion,
        CancellationToken cancellationToken) {
        try {
            await this.RecordAsync(success, key, observedVersion, cancellationToken).ConfigureAwait(false);
        } catch(Exception error) {
            if(error is OutOfMemoryException or AccessViolationException) {
                throw;
            }
            // The automatic circuit keeps its previous state; the operation outcome stands.
        }
    }

    private async ValueTask RecordAsync(bool success, string key, long observedVersion, CancellationToken cancellationToken) {
        SemaphoreSlim gate = this._manualControl.GateFor(this._scope);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            CircuitControlSnapshot current = this._manualControl.GetSnapshot(this._scope);
            if(current.Version != observedVersion) {
                // The scope changed after admission, so this outcome belongs to the old generation.
                this._manualControl.RecordFencedOutcome(this._scope, observedVersion, current.Version);
                return;
            }

            if(success) {
                await this._inner.OnSuccessAsync(key, cancellationToken).ConfigureAwait(false);
            } else {
                await this._inner.OnFailureAsync(key, cancellationToken).ConfigureAwait(false);
            }
        } finally {
            gate.Release();
        }
    }
}
