using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Internal;
using Wiaoj.LoadBalancing.Resilience.DependencyInjection;
using Wiaoj.LoadBalancing.Resilience.Internal;
using Wiaoj.Preconditions;
using Wiaoj.Resilience;

namespace Wiaoj.LoadBalancing.Resilience;

/// <summary>
/// Composes one load-balancing admission with Resilience circuit admission and an optional work pipeline.
/// </summary>
/// <remarks>
/// <para>
/// The circuit owns endpoint admission and recovery for its scope. The pool's passive health still owns
/// cooldown, and receives the operation's real observation exactly once through the ordinary lease. A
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
/// </remarks>
public sealed class LoadBalancingResilienceExecutor<TEndpoint> : ILoadBalancingResilientExecutor<TEndpoint> {
    private readonly LoadBalancingExecutor<TEndpoint> _executor;
    private readonly Func<EndpointId, ResiliencePolicyBinding?> _resolve;
    private readonly IServiceProvider? _provider;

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
        _executor = new(new SynchronousAsyncLoadBalancer<TEndpoint>(loadBalancer), timeProvider);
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
        _executor = new(new SynchronousAsyncLoadBalancer<TEndpoint>(loadBalancer), timeProvider);
    }

    /// <summary>Runs one endpoint admission, circuit check and operation under one deadline.</summary>
    /// <remarks>
    /// The operation returns an explicit observation; only that observation can report a backend fault.
    /// The endpoint lease is released on completion, refusal, failure, cancellation and deadline expiry.
    /// </remarks>
    public ValueTask<LoadBalancingResilienceResult<TResult>> ExecuteOnceAsync<TResult>(
        LoadBalancingContext context,
        LoadBalancingAttemptId attemptId,
        TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(operation);

        // These are per-call closures created below, never shared by concurrent calls.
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

            LoadBalancingWorkResult<TResult> outcome;
            try {
                outcome = binding?.CreatePipeline is { } createPipeline
                    ? await createPipeline(_provider!).ExecuteAsync(
                        key, callbackToken => operation(endpoint, callbackToken), token).ConfigureAwait(false)
                    : await operation(endpoint, token).ConfigureAwait(false);
            } catch(OperationCanceledException) when(token.IsCancellationRequested) {
                // Caller cancellation is not a backend fault.
                throw;
            } catch {
                // An unclassified operation exception is not assumed to be a backend fault. A transport
                // that knows it failed reports that through the explicit observation instead.
                throw;
            }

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
