using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Internal;
using Wiaoj.LoadBalancing.Resilience.DependencyInjection;
using Wiaoj.LoadBalancing.Resilience.Internal;
using Wiaoj.Preconditions;
using Wiaoj.Resilience;

namespace Wiaoj.LoadBalancing.Resilience;

/// <summary>
/// Composes load-balancing admission with Resilience circuit admission and an optional work pipeline.
/// </summary>
/// <remarks>
/// <para>
/// The circuit owns endpoint admission and recovery for its scope. The pool's passive health still owns
/// cooldown, and receives each attempt's real observation exactly once through that attempt's lease. A
/// circuit refusal is never converted into a backend failure, so the same event cannot punish both layers.
/// </para>
/// <para>
/// <see cref="ICircuitBreaker.GetStateAsync"/> is read only as a hint before the final
/// <see cref="ICircuitBreaker.TryAcquireAsync"/> decision. A half-open probe is therefore still possible.
/// </para>
/// <para>
/// Caller cancellation, quota refusal, capacity pressure, readiness exclusion and provider outage do not
/// call <see cref="ICircuitBreaker.OnFailureAsync"/>. Only an explicit
/// <see cref="EndpointObservation.BackendFailure"/> from the operation does.
/// </para>
/// <para>
/// A pool-level pipeline wraps the attempts, not one endpoint lease: a retry layer inside it releases the
/// lease before its backoff and the next attempt selects an endpoint again. An endpoint-level pipeline
/// override still runs inside that endpoint's attempt.
/// </para>
/// </remarks>
public sealed class LoadBalancingResilienceExecutor<TEndpoint> : ILoadBalancingResilientExecutor<TEndpoint> {
    private readonly LoadBalancingExecutor<TEndpoint> _executor;
    private readonly Func<EndpointId, ResiliencePolicyBinding?> _resolve;
    private readonly IServiceProvider? _provider;
    private readonly string _poolScope;
    private readonly TimeProvider _clock;

    /// <summary>Creates an executor over one selector with explicit pool identity, circuit and optional pipeline.</summary>
    public LoadBalancingResilienceExecutor(
        ILoadBalancer<TEndpoint> loadBalancer,
        LoadBalancingPoolId poolId,
        ICircuitBreaker circuitBreaker,
        IResiliencePipeline? pipeline = null,
        TimeProvider? timeProvider = null) {
        Preca.ThrowIfNull(loadBalancer);
        Preca.ThrowIfNull(poolId);
        Preca.ThrowIfNull(circuitBreaker);

        ResiliencePolicyBinding binding = new(
            LoadBalancingResilienceScope.ForPoolId(poolId),
            pipeline is null ? null : _ => pipeline,
            _ => circuitBreaker);
        _resolve = _ => binding;
        _poolScope = binding.ScopePrefix;
        _clock = timeProvider ?? TimeProvider.System;
        _executor = new(new SynchronousAsyncLoadBalancer<TEndpoint>(loadBalancer), _clock);
    }

    internal LoadBalancingResilienceExecutor(
        ILoadBalancer<TEndpoint> loadBalancer,
        LoadBalancingResilienceRegistry<TEndpoint> registry,
        object? serviceKey,
        IServiceProvider provider,
        TimeProvider? timeProvider = null) {
        Preca.ThrowIfNull(loadBalancer);
        Preca.ThrowIfNull(registry);
        Preca.ThrowIfNull(provider);

        _provider = provider;
        _resolve = endpointId => registry.Get(serviceKey).Resolve(endpointId);
        _poolScope = LoadBalancingResilienceScope.ForServiceKey(serviceKey);
        _clock = timeProvider ?? provider.GetService<TimeProvider>() ?? TimeProvider.System;
        _executor = new(new SynchronousAsyncLoadBalancer<TEndpoint>(loadBalancer), _clock);
    }

    /// <summary>Runs one endpoint admission, circuit check and operation under one deadline.</summary>
    /// <remarks>
    /// The operation returns an explicit observation; only that observation can report a backend fault.
    /// Every attempt's endpoint lease is released on completion, refusal, failure, cancellation and
    /// deadline expiry, before any pipeline backoff.
    /// </remarks>
    public ValueTask<LoadBalancingResilienceResult<TResult>> ExecuteOnceAsync<TResult>(
        LoadBalancingContext context,
        LoadBalancingAttemptId attemptId,
        TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(operation);
        return ExecuteUnderPoolPipelineAsync(context, attemptId, timeout, operation, cancellationToken);
    }

    private async ValueTask<LoadBalancingResilienceResult<TResult>> ExecuteUnderPoolPipelineAsync<TResult>(
        LoadBalancingContext context,
        LoadBalancingAttemptId attemptId,
        TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        CancellationToken cancellationToken) {
        if(timeout < TimeSpan.FromMilliseconds(1) || timeout.TotalMilliseconds > uint.MaxValue - 1) {
            throw new ArgumentOutOfRangeException(nameof(timeout), "The timeout must fit a positive timer delay.");
        }

        ResiliencePolicyBinding? poolBinding = _resolve(default);
        IResiliencePipeline? poolPipeline = poolBinding?.CreatePipeline?.Invoke(_provider!);
        if(poolPipeline is null) {
            // Nothing to run outside the attempt: keep the endpoint-level pipeline path unchanged.
            return await ExecuteAttemptAsync(context, attemptId, timeout, operation, poolPipeline: null, cancellationToken)
                .ConfigureAwait(false);
        }

        long started = _clock.GetTimestamp();
        using CancellationTokenSource deadline = new(timeout, _clock);
        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try {
            return await poolPipeline.ExecuteAsync(_poolScope, token => {
                TimeSpan remaining = Remaining(started, timeout);
                if(remaining < TimeSpan.FromMilliseconds(1)) {
                    return ValueTask.FromResult(
                        LoadBalancingResilienceResult<TResult>.FromExecution(LoadBalancingExecutionResult<TResult>.DeadlineExceeded));
                }

                return ExecuteAttemptAsync(context, attemptId, remaining, operation, poolPipeline, token);
            }, linked.Token).ConfigureAwait(false);
        } catch(OperationCanceledException) when(deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested) {
            return LoadBalancingResilienceResult<TResult>.FromExecution(LoadBalancingExecutionResult<TResult>.DeadlineExceeded);
        }
    }

    private TimeSpan Remaining(long started, TimeSpan timeout) {
        TimeSpan remaining = timeout - _clock.GetElapsedTime(started);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    private ValueTask<LoadBalancingResilienceResult<TResult>> ExecuteAttemptAsync<TResult>(
        LoadBalancingContext context,
        LoadBalancingAttemptId attemptId,
        TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        IResiliencePipeline? poolPipeline,
        CancellationToken cancellationToken) {
        // These are per-attempt closures, never shared by concurrent attempts.
        EndpointId selected = default;
        bool hasSelection = false;

        return _executor.ExecuteOnceWithEndpointCheckAsync<TResult, CircuitRejection, LoadBalancingResilienceResult<TResult>>(
            context,
            attemptId,
            timeout,
            CheckAsync,
            RunAsync,
            static execution => LoadBalancingResilienceResult<TResult>.FromExecution(execution),
            static (endpoint, rejection) => LoadBalancingResilienceResult<TResult>.CircuitDenied(
                new(endpoint, rejection.State, rejection.RetryAfter)),
            cancellationToken);

        async ValueTask<EndpointCheckDecision<CircuitRejection>> CheckAsync(EndpointId endpointId, CancellationToken token) {
            ResiliencePolicyBinding? binding = _resolve(endpointId);
            if(binding?.CreateCircuit is { } createCircuit) {
                ICircuitBreaker circuit = createCircuit(_provider!);
                string key = binding.KeyFor(endpointId);
                // Advisory only: a stale Closed hint cannot bypass the final decision, and a stale Open
                // hint cannot suppress a legitimate half-open probe.
                _ = await circuit.GetStateAsync(key, token).ConfigureAwait(false);
                CircuitExecutionDecision decision = await circuit.TryAcquireAsync(key, token).ConfigureAwait(false);
                if(!decision.IsAllowed)
                    return new EndpointCheckRejected<CircuitRejection>(new(decision.State, decision.RetryAfter));
            }

            selected = endpointId;
            hasSelection = true;
            return new EndpointCheckAllowed();
        }

        async ValueTask<LoadBalancingWorkResult<TResult>> RunAsync(TEndpoint endpoint, CancellationToken token) {
            if(!hasSelection)
                throw new InvalidOperationException("The endpoint check did not complete before work started.");

            EndpointId endpointId = selected;
            ResiliencePolicyBinding? binding = _resolve(endpointId);
            string key = binding?.KeyFor(endpointId) ?? endpointId.Value;

            // Cancellation and unclassified exceptions propagate: only an explicit observation
            // reports a backend fault, so nothing here is recorded as one.
            IResiliencePipeline? endpointPipeline = ResolveOverridePipeline(binding, poolPipeline);
            LoadBalancingWorkResult<TResult> outcome = endpointPipeline is null
                ? await operation(endpoint, token).ConfigureAwait(false)
                : await endpointPipeline.ExecuteAsync(key, callbackToken => operation(endpoint, callbackToken), token)
                    .ConfigureAwait(false);

            if(binding?.CreateCircuit is { } resolveCircuit) {
                ICircuitBreaker circuit = resolveCircuit(_provider!);
                if(outcome.Observation == EndpointObservation.BackendFailure)
                    await RecordAsync(circuit, key, succeeded: false).ConfigureAwait(false);
                else if(outcome.Observation == EndpointObservation.Responded)
                    await RecordAsync(circuit, key, succeeded: true).ConfigureAwait(false);
            }

            return outcome;
        }
    }

    // The pool pipeline already wraps the attempt; only a genuinely endpoint-specific override runs again.
    private IResiliencePipeline? ResolveOverridePipeline(ResiliencePolicyBinding? binding, IResiliencePipeline? poolPipeline) {
        if(binding?.CreatePipeline is not { } createPipeline) {
            return null;
        }

        IResiliencePipeline resolved = createPipeline(_provider!);
        return ReferenceEquals(resolved, poolPipeline) ? null : resolved;
    }

    private static async ValueTask RecordAsync(ICircuitBreaker circuit, string key, bool succeeded) {
        try {
            if(succeeded)
                await circuit.OnSuccessAsync(key, CancellationToken.None).ConfigureAwait(false);
            else
                await circuit.OnFailureAsync(key, CancellationToken.None).ConfigureAwait(false);
        } catch(Exception) {
            // Bookkeeping never replaces the operation's own outcome.
        }
    }

    private readonly record struct CircuitRejection(CircuitState State, TimeSpan? RetryAfter);
}
