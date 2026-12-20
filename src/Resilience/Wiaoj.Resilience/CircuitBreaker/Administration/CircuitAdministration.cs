using System.Collections.Concurrent;
using Wiaoj.Preconditions;

namespace Wiaoj.Resilience;

/// <summary>
/// Node-local, versioned manual isolation for circuit scopes.
/// </summary>
/// <remarks>
/// <para>
/// This is the minimal vertical slice of #597. A hold is process-scoped: it is not
/// advertised as durable and is not shared between hosts. A command is conditional on
/// an observed version and a stable command identity, so a duplicate returns its
/// original outcome and a stale command changes nothing. Releasing a hold reveals the
/// underlying automatic circuit state; it does not manufacture a closed circuit.
/// </para>
/// <para>
/// Deferred until a shared authority exists: Redis-backed holds, timed holds with a
/// backend-authoritative expiry, persisted restart retention, a public administration
/// endpoint, and authentication or approval policy. A host that needs those must keep
/// the hold in its own authoritative admission layer.
/// </para>
/// </remarks>
public sealed class CircuitAdministration {
    private readonly TimeProvider _timeProvider;
    private readonly int _historyCapacity;
    private readonly ConcurrentDictionary<string, ScopeState> _scopes = new(StringComparer.Ordinal);

    /// <summary>Initializes a node-local administration record.</summary>
    /// <param name="timeProvider">The clock used for audit timestamps.</param>
    /// <param name="historyCapacity">The maximum number of command outcomes and audit entries retained per scope.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="timeProvider"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="historyCapacity"/> is less than one.</exception>
    public CircuitAdministration(TimeProvider timeProvider, int historyCapacity = 128) {
        Preca.ThrowIfNull(timeProvider);
        if(historyCapacity < 1) {
            throw new ArgumentOutOfRangeException(nameof(historyCapacity), "History capacity must be at least one.");
        }

        this._timeProvider = timeProvider;
        this._historyCapacity = historyCapacity;
    }

    /// <summary>Reads the current version and hold state of a scope without changing either.</summary>
    /// <param name="scope">The policy or target scope.</param>
    public CircuitAdministrationSnapshot GetSnapshot(string scope) {
        Preca.ThrowIfNullOrWhiteSpace(scope);
        ScopeState state = this.GetScope(scope);
        return new(scope, Interlocked.Read(ref state.Version), Volatile.Read(ref state.Isolated) != 0);
    }

    /// <summary>Reads the bounded audit history of a scope, oldest first.</summary>
    /// <param name="scope">The policy or target scope.</param>
    public IReadOnlyList<CircuitAdministrationAuditEntry> GetAudit(string scope) {
        Preca.ThrowIfNullOrWhiteSpace(scope);
        ScopeState state = this.GetScope(scope);
        lock(state.Audit) {
            return [.. state.Audit];
        }
    }

    /// <summary>Places a manual hold on a scope when the observed version still matches.</summary>
    /// <param name="command">The scope, expected version and stable command identity.</param>
    /// <param name="cancellationToken">A token to observe for cancellation requests.</param>
    public ValueTask<CircuitAdministrationResult> IsolateAsync(
        CircuitAdministrationCommand command,
        CancellationToken cancellationToken = default) =>
        this.ApplyAsync(CircuitAdministrationAction.Isolate, command, cancellationToken);

    /// <summary>Releases a manual hold on a scope when the observed version still matches.</summary>
    /// <param name="command">The scope, expected version and stable command identity.</param>
    /// <param name="cancellationToken">A token to observe for cancellation requests.</param>
    public ValueTask<CircuitAdministrationResult> ResetAsync(
        CircuitAdministrationCommand command,
        CancellationToken cancellationToken = default) =>
        this.ApplyAsync(CircuitAdministrationAction.Reset, command, cancellationToken);

    // The breaker holds this gate across admission and across outcome recording, so a
    // hold change and the version check that fences a callback cannot interleave.
    internal SemaphoreSlim GateFor(string scope) => this.GetScope(scope).Gate;

    // Called while the caller holds GateFor(scope). It records that a late outcome was
    // discarded instead of being written to the automatic circuit.
    internal void RecordFencedOutcome(string scope, long observedVersion, long currentVersion) {
        ScopeState state = this.GetScope(scope);
        bool isolated = Volatile.Read(ref state.Isolated) != 0;
        this.AddAudit(state, new(
            CircuitAdministrationAction.FencedOutcome,
            scope,
            CommandId: "",
            ExpectedVersion: observedVersion,
            PreviousVersion: observedVersion,
            Version: currentVersion,
            IsIsolated: isolated,
            CircuitAdministrationOutcome.Fenced,
            this._timeProvider.GetUtcNow()));
    }

    private async ValueTask<CircuitAdministrationResult> ApplyAsync(
        CircuitAdministrationAction action,
        CircuitAdministrationCommand command,
        CancellationToken cancellationToken) {
        Preca.ThrowIfNullOrWhiteSpace(command.Scope);
        Preca.ThrowIfNullOrWhiteSpace(command.CommandId);
        if(command.ExpectedVersion < 0) {
            throw new ArgumentOutOfRangeException(nameof(command), "Expected version must not be negative.");
        }

        ScopeState state = this.GetScope(command.Scope);
        await state.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            if(state.Commands.TryGetValue(command.CommandId, out CircuitAdministrationResult recorded)) {
                long current = Interlocked.Read(ref state.Version);
                bool currentIsolated = Volatile.Read(ref state.Isolated) != 0;
                this.AddAudit(state, new(
                    action,
                    command.Scope,
                    command.CommandId,
                    command.ExpectedVersion,
                    current,
                    current,
                    currentIsolated,
                    CircuitAdministrationOutcome.Duplicate,
                    this._timeProvider.GetUtcNow()));
                // The payload describes the original command; read GetSnapshot for current state.
                return recorded with { Outcome = CircuitAdministrationOutcome.Duplicate };
            }

            long previous = Interlocked.Read(ref state.Version);
            bool wasIsolated = Volatile.Read(ref state.Isolated) != 0;
            CircuitAdministrationOutcome outcome;
            long version = previous;
            bool isolated = wasIsolated;

            if(command.ExpectedVersion != previous) {
                outcome = CircuitAdministrationOutcome.StaleVersion;
            } else {
                version = previous + 1;
                isolated = action == CircuitAdministrationAction.Isolate;
                Interlocked.Exchange(ref state.Version, version);
                Volatile.Write(ref state.Isolated, isolated ? 1 : 0);
                outcome = CircuitAdministrationOutcome.Applied;
            }

            CircuitAdministrationResult result = new(outcome, command.Scope, command.CommandId, version, isolated);
            state.Commands[command.CommandId] = result;
            state.CommandOrder.Enqueue(command.CommandId);
            while(state.CommandOrder.Count > this._historyCapacity) {
                state.Commands.Remove(state.CommandOrder.Dequeue());
            }

            this.AddAudit(state, new(
                action,
                command.Scope,
                command.CommandId,
                command.ExpectedVersion,
                previous,
                version,
                isolated,
                outcome,
                this._timeProvider.GetUtcNow()));
            return result;
        } finally {
            state.Gate.Release();
        }
    }

    private ScopeState GetScope(string scope) => this._scopes.GetOrAdd(scope, static _ => new ScopeState());

    private void AddAudit(ScopeState state, CircuitAdministrationAuditEntry entry) {
        lock(state.Audit) {
            state.Audit.Enqueue(entry);
            while(state.Audit.Count > this._historyCapacity) {
                state.Audit.Dequeue();
            }
        }
    }

    private sealed class ScopeState {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public long Version;
        public int Isolated;
        public Dictionary<string, CircuitAdministrationResult> Commands { get; } = new(StringComparer.Ordinal);
        public Queue<string> CommandOrder { get; } = new();
        public Queue<CircuitAdministrationAuditEntry> Audit { get; } = new();
    }
}
