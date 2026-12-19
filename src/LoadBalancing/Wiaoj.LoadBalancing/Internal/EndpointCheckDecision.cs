namespace Wiaoj.LoadBalancing.Internal;

internal readonly record struct EndpointCheckAllowed;
internal readonly record struct EndpointCheckRejected<TRejection>(TRejection Reason);
internal readonly union EndpointCheckDecision<TRejection>(EndpointCheckAllowed, EndpointCheckRejected<TRejection>);

internal readonly record struct LogicalExecutionCheck<TRejection, TOutcome>(
    Func<CancellationToken, ValueTask<LogicalAdmissionDecision<TRejection>>> Check,
    Func<TRejection, TOutcome> RejectedOutcome);
