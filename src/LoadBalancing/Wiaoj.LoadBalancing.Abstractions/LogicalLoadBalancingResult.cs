namespace Wiaoj.LoadBalancing;

/// <summary>Permits endpoint selection without transferring any owned resource.</summary>
public readonly record struct LogicalAdmissionAllowed;

/// <summary>Refuses logical admission with a policy-owned reason.</summary>
public readonly record struct LogicalAdmissionRejected<TRejection>(TRejection Reason);

/// <summary>One logical decision before endpoint selection. The default is not a decision.</summary>
public readonly union LogicalAdmissionDecision<TRejection>(
    LogicalAdmissionAllowed, LogicalAdmissionRejected<TRejection>);

/// <summary>A logical policy refusal or a normal execution outcome including deadline expiry.</summary>
public readonly union LogicalLoadBalancingResult<TResult, TRejection>(
    LoadBalancingExecutionResult<TResult>, LogicalAdmissionRejected<TRejection>);
