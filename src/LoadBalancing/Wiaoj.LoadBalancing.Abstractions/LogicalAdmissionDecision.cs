namespace Wiaoj.LoadBalancing;

/// <summary>One logical decision before endpoint selection. The default is not a decision.</summary>
public readonly union LogicalAdmissionDecision<TRejection>(
    LogicalAdmissionAllowed, LogicalAdmissionRejected<TRejection>);
