namespace Wiaoj.LoadBalancing;

/// <summary>Refuses logical admission with a policy-owned reason.</summary>
public readonly record struct LogicalAdmissionRejected<TRejection>(TRejection Reason);
