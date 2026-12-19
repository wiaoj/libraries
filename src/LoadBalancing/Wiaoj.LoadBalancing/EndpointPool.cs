using Microsoft.Extensions.Logging;
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using Wiaoj.LoadBalancing.Internal;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

public sealed partial class EndpointPool<T> : IEndpointPool<T> {
    private readonly Lock _gate = new();
    private readonly EndpointPoolOptions _options;
    private readonly ILogger _logger;
    private readonly LocalPoolCapacity? _localCapacity;
    private volatile IReadOnlyList<EndpointRuntime<T>> _entries;
    // Internal identity lookup, read and replaced only under _gate after construction.
    private Dictionary<EndpointId, EndpointRuntime<T>> _entriesById;
    private ReadinessSession? _readinessSession;

    public EndpointPool(IEnumerable<EndpointDefinition<T>> definitions) : this(definitions, EndpointPoolOptions.Default) {
    }

    public EndpointPool(IEnumerable<EndpointDefinition<T>> definitions, EndpointPoolOptions options)
        : this(definitions, options, LoadBalancingInstrumentation.Logger(null)) {
    }

    internal EndpointPool(IEnumerable<EndpointDefinition<T>> definitions, EndpointPoolOptions options, ILogger logger) {
        Preca.ThrowIfNull(options);
        _options = options;
        _logger = logger;
        _localCapacity = options.MaxInFlight is int limit ? new(limit) : null;
        EndpointDefinition<T>[] validated = ValidateDefinitions(definitions);
        var entries = new EndpointRuntime<T>[validated.Length];
        _entriesById = new(entries.Length);
        for(int i = 0; i < entries.Length; i++) {
            entries[i] = new EndpointRuntime<T>(validated[i], _options, _localCapacity);
            _entriesById.Add(entries[i].Id, entries[i]);
        }

        _entries = Array.AsReadOnly(entries);
        foreach(var entry in entries) {
            if(entry.IsEnabled && !_options.RequireActiveReadiness && _options.SlowStart is not null)
                LoadBalancingInstrumentation.EndpointChanged(_logger, EndpointTransition.WarmupStarted);
        }
    }

    public IReadOnlyList<IEndpointState<T>> Endpoints => _entries;
    internal bool RequiresExternalCapacity => _options.RequireExternalCapacity;
    internal void ReportUntransferredCapacityReleaseFailure() =>
        LoadBalancingInstrumentation.UntransferredCapacityReleaseFailed(_logger);

    public void UpdateEndpoints(IEnumerable<EndpointDefinition<T>> definitions) {
        ThrowIfReentrant();
        EndpointDefinition<T>[] validated = ValidateDefinitions(definitions);
        int warmups = 0;
        bool configurationChanged;

        using(_gate.EnterScope()) {
            var byId = _entriesById;
            var previousOrder = _entries;
            configurationChanged = previousOrder.Count != validated.Length;
            var next = new EndpointRuntime<T>[validated.Length];
            var nextById = new Dictionary<EndpointId, EndpointRuntime<T>>(validated.Length);
            for(int i = 0; i < next.Length; i++) {
                EndpointDefinition<T> definition = validated[i];
                bool matches = byId.TryGetValue(definition.Id, out var existing) &&
                    EqualityComparer<T>.Default.Equals(existing.Endpoint, definition.Endpoint);
                configurationChanged |= !matches || i >= previousOrder.Count || previousOrder[i].Id != definition.Id ||
                    existing!.Weight != definition.Weight || existing.IsEnabled != definition.IsEnabled ||
                    existing.MaxInFlight != EndpointRuntime<T>.ResolveLimit(definition, _options);
                next[i] = matches
                    ? RefreshMatching(existing!, definition)
                    : new EndpointRuntime<T>(definition, _options, _localCapacity);
                nextById.Add(definition.Id, next[i]);
            }

            // Finish matching first: a user-supplied equality comparer implementation can throw.
            for(int i = 0; i < next.Length; i++) {
                EndpointRuntime<T> entry = next[i];
                EndpointDefinition<T> definition = validated[i];
                bool isNew = !byId.TryGetValue(definition.Id, out var previous) ||
                    !ReferenceEquals(previous.Accounting, entry.Accounting);
                if(_options.RequireActiveReadiness && !isNew && previous is { } retained && retained.IsEnabled != definition.IsEnabled)
                    entry.Accounting.Signals?.ResetReadiness();

                if(entry.IsEnabled != definition.IsEnabled ||
                    entry.MaxInFlight != EndpointRuntime<T>.ResolveLimit(definition, _options))
                    entry.Accounting.InvalidatePendingAdmission();

                if((entry.Accounting.Signals?.SetAdministrativeEligibility(definition.IsEnabled && !entry.Accounting.IsDraining) is true) ||
                    (isNew && definition.IsEnabled && _options.SlowStart is not null && !_options.RequireActiveReadiness))
                    warmups++;
                entry.UpdateConfiguration(definition);
            }

            _entriesById = nextById;
            _entries = Array.AsReadOnly(next);
        }
        if(configurationChanged)
            LoadBalancingInstrumentation.EndpointChanged(_logger, EndpointTransition.ConfigurationUpdated);
        for(int i = 0; i < warmups; i++)
            LoadBalancingInstrumentation.EndpointChanged(_logger, EndpointTransition.WarmupStarted);
    }

    public bool SetEnabled(EndpointId endpointId, bool isEnabled) {
        bool found = SetEnabledCore(endpointId, isEnabled, out bool changed, out bool warmup);
        if(changed)
            LoadBalancingInstrumentation.EndpointChanged(_logger, isEnabled ? EndpointTransition.Enabled : EndpointTransition.Disabled);
        if(warmup)
            LoadBalancingInstrumentation.EndpointChanged(_logger, EndpointTransition.WarmupStarted);
        return found;
    }

    private bool SetEnabledCore(EndpointId endpointId, bool isEnabled, out bool changed, out bool warmup) {
        ThrowIfReentrant();
        Preca.ThrowIfNullOrWhiteSpace(endpointId.Value, nameof(endpointId));

        using(_gate.EnterScope()) {
            foreach(EndpointRuntime<T> entry in _entries) {
                if(entry.Id == endpointId) {
                    bool resetReadiness = entry.IsEnabled != isEnabled || (isEnabled && entry.Accounting.IsDraining);
                    if(isEnabled && entry.Accounting.IsDraining) {
                        if(entry.InFlight != 0)
                            throw new InvalidOperationException("A draining backend cannot be enabled until it is idle.");
                        entry.Accounting.IsDraining = false;
                    }
                    if(resetReadiness) {
                        entry.Accounting.Signals?.ResetReadiness();
                        entry.Accounting.InvalidatePendingAdmission();
                    }
                    changed = resetReadiness;
                    warmup = entry.Accounting.Signals?.SetAdministrativeEligibility(isEnabled && !entry.Accounting.IsDraining) is true;
                    entry.IsEnabled = isEnabled;
                    return true;
                }
            }

            changed = false;
            warmup = false;
            return false;
        }
    }

    public ValueTask<bool> DrainAsync(EndpointId endpointId, CancellationToken cancellationToken = default) {
        var pending = DrainCore(endpointId, cancellationToken, out bool started);
        if(started)
            LoadBalancingInstrumentation.EndpointChanged(_logger, EndpointTransition.DrainStarted);
        return pending;
    }

    private ValueTask<bool> DrainCore(EndpointId endpointId, CancellationToken cancellationToken, out bool started) {
        started = false;
        ThrowIfReentrant();
        Preca.ThrowIfNullOrWhiteSpace(endpointId.Value, nameof(endpointId));
        cancellationToken.ThrowIfCancellationRequested();

        using(_gate.EnterScope()) {
            foreach(EndpointRuntime<T> entry in _entries) {
                if(entry.Id != endpointId)
                    continue;

                started = !entry.Accounting.IsDraining;
                if(started) {
                    entry.Accounting.Signals?.ResetReadiness();
                    entry.Accounting.InvalidatePendingAdmission();
                }
                entry.Accounting.IsDraining = true;
                entry.Accounting.Signals?.SetAdministrativeEligibility(false);
                Task drain = entry.Accounting.WaitUntilIdle();
                return drain.IsCompletedSuccessfully ? ValueTask.FromResult(true) : AwaitDrain(drain, cancellationToken);
            }
        }

        return ValueTask.FromResult(false);
    }

    private static async ValueTask<bool> AwaitDrain(Task drain, CancellationToken cancellationToken) {
        await drain.WaitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    internal bool Decide(
        ILoadBalancingPolicy<T> policy,
        LoadBalancerOptions<T> options,
        in LoadBalancingContext context,
        bool preview,
        [NotNullWhen(true)] out ILoadBalancerLease<T>? lease,
        out LoadBalancingDecision decision,
        IReadOnlyList<IEndpointState<T>>? expectedSnapshot = null, IReadOnlySet<EndpointId>? excluded = null,
        ProvisionalEndpointLeaseTicket<T>? provisionalLeaseTicket = null) {
        ThrowIfReentrant();
        string phase = "selection";
        if(preview)
            return DecideCore(policy, options, in context, preview, out lease, out decision, expectedSnapshot, excluded,
                provisionalLeaseTicket, ref phase);

        var activity = LoadBalancingInstrumentation.StartSelection();
        try {
            bool selected = DecideCore(policy, options, in context, preview, out lease, out decision, expectedSnapshot, excluded,
                provisionalLeaseTicket, ref phase);
            if(selected)
                LoadBalancingInstrumentation.LeaseReserved();
            bool internalInvariantFailure = decision.Reason == LoadBalancingDecisionReason.InvalidPolicySelection &&
                policy is RoundRobinPolicy<T> or PowerOfTwoChoicesPolicy<T>;
            LoadBalancingInstrumentation.ReportSelection(_logger, activity, in decision, internalInvariantFailure);
            return selected;
        } catch {
            LoadBalancingInstrumentation.SelectionFailed(_logger, activity, phase);
            throw;
        } finally {
            LoadBalancingInstrumentation.Stop(activity);
        }
    }

    private bool DecideCore(
        ILoadBalancingPolicy<T> policy,
        LoadBalancerOptions<T> options,
        in LoadBalancingContext context,
        bool preview,
        [NotNullWhen(true)] out ILoadBalancerLease<T>? lease,
        out LoadBalancingDecision decision,
        IReadOnlyList<IEndpointState<T>>? expectedSnapshot, IReadOnlySet<EndpointId>? excluded,
        ProvisionalEndpointLeaseTicket<T>? provisionalLeaseTicket, ref string phase) {
        lease = null;
        decision = default;
        if(_options.RequireExternalCapacity && provisionalLeaseTicket is null) {
            decision = decision with { Reason = LoadBalancingDecisionReason.ExternalCapacityRequired };
            return false;
        }
        if(preview && (options.Filter is not null || policy is not IPreviewableLoadBalancingPolicy<T>)) {
            decision = decision with { Reason = LoadBalancingDecisionReason.PreviewUnsupported };
            return false;
        }

        // Every selector on this pool makes its choice and increments under the same gate.
        using(_gate.EnterScope()) {
            IReadOnlyList<EndpointRuntime<T>> snapshot = _entries;
            if(expectedSnapshot is not null && !ReferenceEquals(snapshot, expectedSnapshot)) {
                decision = decision with { Reason = LoadBalancingDecisionReason.SelectionBecameUnavailable };
                return false;
            }

            if(snapshot.Count == 0) {
                decision = decision with { Reason = LoadBalancingDecisionReason.NoBackends };
                return false;
            }

            EndpointFilter<T>? filter = options.Filter;
            var buffer = ArrayPool<IEndpointState<T>>.Shared.Rent(snapshot.Count);
            try {
                int eligibleCount = 0;
                int disabled = 0, draining = 0, saturated = 0, cooling = 0, unready = 0, filtered = 0, callerExcluded = 0;
                foreach(EndpointRuntime<T> entry in snapshot) {
                    int inFlight = entry.InFlight;
                    if(context.Excluded?.Contains(entry.Id) is true) {
                        callerExcluded++;
                        continue;
                    }
                    if(excluded?.Contains(entry.Id) is true)
                        continue;

                    if(entry.Accounting.IsDraining)
                        draining++;
                    else if(!entry.IsEnabled)
                        disabled++;
                    else if(inFlight >= entry.MaxInFlight)
                        saturated++;
                    else if(entry.Accounting.Signals?.GetExclusion(inFlight) is { } exclusion && exclusion != EndpointSignalExclusion.None) {
                        if(exclusion == EndpointSignalExclusion.Cooling)
                            cooling++;
                        else
                            unready++;
                    } else {
                        bool allowed = true;
                        if(filter is not null) {
                            phase = "filter";
                            allowed = filter(entry, in context);
                            phase = "selection";
                        }
                        if(allowed)
                            buffer[eligibleCount++] = entry;
                        else
                            filtered++;
                    }
                }

                decision = new(LoadBalancingDecisionReason.NoEligibleBackends, default, eligibleCount,
                    disabled, draining, saturated, cooling, filtered) { Unready = unready, Excluded = callerExcluded };
                if(eligibleCount == 0)
                    return false;
                if(_localCapacity?.IsFull is true) {
                    decision = decision with { Reason = LoadBalancingDecisionReason.PoolSaturated };
                    return false;
                }

                ReadOnlySpan<IEndpointState<T>> eligible = buffer.AsSpan(0, eligibleCount);
                int selectedIndex;
                phase = "policy";
                // These sealed policies compute an index into this exact eligible buffer.
                // A reference from any other policy (including preview) still needs validation.
                if(!preview && policy is RoundRobinPolicy<T> roundRobin) {
                    selectedIndex = roundRobin.SelectIndex(eligibleCount);
                } else if(!preview && policy is PowerOfTwoChoicesPolicy<T>) {
                    selectedIndex = PowerOfTwoChoicesPolicy<T>.SelectIndex(eligible);
                } else {
                    IEndpointState<T>? selection;
                    if(preview) {
                        bool supported = _options.SlowStart is not null && policy is ISlowStartAwarePreviewPolicy<T> weightedPreview
                            ? weightedPreview.TryPreviewWithEffectiveWeights(eligible, in context,
                                new(_options.TimeProvider.GetTimestamp()), out selection)
                            : ((IPreviewableLoadBalancingPolicy<T>)policy).TryPreview(eligible, in context, out selection);
                        if(!supported) {
                            decision = decision with { Reason = LoadBalancingDecisionReason.PreviewUnsupported };
                            return false;
                        }
                    } else {
                        selection = _options.SlowStart is not null && policy is ISlowStartAwarePolicy<T> weighted
                            ? weighted.SelectWithEffectiveWeights(eligible, in context, new(_options.TimeProvider.GetTimestamp()))
                            : policy.Select(eligible, in context);
                    }

                    if(selection is null) {
                        decision = decision with { Reason = LoadBalancingDecisionReason.PolicyDeclined };
                        return false;
                    }

                    selectedIndex = FindReference(eligible, selection);
                }

                phase = "selection";
                if((uint)selectedIndex >= (uint)eligible.Length) {
                    decision = decision with { Reason = LoadBalancingDecisionReason.InvalidPolicySelection };
                    return false;
                }

                var selected = (EndpointRuntime<T>)eligible[selectedIndex];
                if(preview) {
                    decision = decision with { Reason = LoadBalancingDecisionReason.Selected, SelectedEndpointId = selected.Id };
                    return false;
                }

                // An older lease can record a health change while the policy is ranking candidates.
                // Capture the generation with the final health check so no pre-cooldown lease
                // can record an observation against the new generation.
                EndpointObservationToken observation = default;
                long readinessRevision = 0;
                EndpointSignalExclusion finalExclusion =
                    selected.Accounting.Signals?.BeginObservation(selected.InFlight, out observation, out readinessRevision)
                    ?? EndpointSignalExclusion.None;
                if(finalExclusion != EndpointSignalExclusion.None) {
                    decision = decision with {
                        Reason = LoadBalancingDecisionReason.SelectionBecameUnavailable,
                        Eligible = decision.Eligible - 1,
                        Cooling = decision.Cooling + (finalExclusion == EndpointSignalExclusion.Cooling ? 1 : 0),
                        Unready = decision.Unready + (finalExclusion == EndpointSignalExclusion.Unready ? 1 : 0)
                    };
                    return false;
                }

                var reservation = new LoadBalancerLease<T>(selected, options.TimeProvider, observation, _logger);
                selected.Accounting.Reserve();
                LoadBalancingInstrumentation.IncrementActive();
                provisionalLeaseTicket?.Capture(selected, observation, readinessRevision);
                lease = reservation;
                decision = decision with { Reason = LoadBalancingDecisionReason.Selected, SelectedEndpointId = selected.Id };
                return true;
            } finally {
                ArrayPool<IEndpointState<T>>.Shared.Return(buffer, clearArray: true);
            }
        }
    }

    internal bool IsProvisionalLeaseCurrent(ProvisionalEndpointLeaseTicket<T> ticket) {
        ThrowIfReentrant();
        using(_gate.EnterScope()) {
            return ticket.Runtime is { } runtime && _entriesById.TryGetValue(runtime.Id, out var current) &&
                ReferenceEquals(runtime, current) && current.IsEnabled && !current.Accounting.IsDraining &&
                ticket.AdministrativeGeneration == current.Accounting.AdmissionGeneration &&
                (current.Accounting.Signals?.IsPendingAdmissionCurrent(ticket.Observation, ticket.ReadinessRevision,
                    current.InFlight) ?? true);
        }
    }

    private static int FindReference(ReadOnlySpan<IEndpointState<T>> eligible, IEndpointState<T> selection) {
        for(int i = 0; i < eligible.Length; i++) {
            if(ReferenceEquals(eligible[i], selection))
                return i;
        }
        return -1;
    }

    private EndpointRuntime<T> RefreshMatching(EndpointRuntime<T> current, EndpointDefinition<T> definition) {
        // Reuse the policy's candidate object when it still describes the same endpoint instance.
        // Equality can ignore members, so a newly supplied object/value must be visible to new leases.
        if(!typeof(T).IsValueType && ReferenceEquals(current.Endpoint, definition.Endpoint))
            return current;

        return new EndpointRuntime<T>(definition, current.Accounting, _options);
    }

    private void ThrowIfReentrant() {
        if(_gate.IsHeldByCurrentThread)
            throw new InvalidOperationException("Endpoint pool operations must not reenter the same pool.");
    }

    private static EndpointDefinition<T>[] ValidateDefinitions(IEnumerable<EndpointDefinition<T>> definitions) {
        Preca.ThrowIfNull(definitions);

        EndpointDefinition<T>[] entries = [.. definitions];
        var ids = new HashSet<EndpointId>();
        foreach(EndpointDefinition<T> definition in entries) {
            Preca.ThrowIfNull(definition, static () => new ArgumentException("Endpoint definitions cannot be null.", nameof(definitions)));
            Preca.ThrowIf(!ids.Add(definition.Id), definition.Id,
                static id => new ArgumentException($"Endpoint ID '{id}' is duplicated.", nameof(definitions)));
        }

        return entries;
    }
}
