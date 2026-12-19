namespace Wiaoj.LoadBalancing;

/// <summary>A logical policy refusal or a normal execution outcome including deadline expiry.</summary>
public readonly union LogicalLoadBalancingResult<TResult, TRejection>(
    LoadBalancingExecutionResult<TResult>, LogicalAdmissionRejected<TRejection>);
