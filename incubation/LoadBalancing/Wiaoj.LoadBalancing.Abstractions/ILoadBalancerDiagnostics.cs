using System.Diagnostics.CodeAnalysis;

namespace Wiaoj.LoadBalancing;

/// <summary>Optional diagnostics on top of the ordinary load-balancer contract.</summary>
/// <remarks>An acquisition decision describes that attempt. A preview describes the state at a separate point in time.</remarks>
public interface ILoadBalancerDiagnostics<T> : ILoadBalancer<T> {
    /// <summary>Reserves one eligible backend and reports the decision from the same attempt.</summary>
    bool TryAcquire(
        in LoadBalancingContext context,
        [NotNullWhen(true)] out ILoadBalancerLease<T>? lease,
        out LoadBalancingDecision decision);

    /// <summary>Explains a possible selection without acquiring capacity or advancing the selection policy.</summary>
    /// <remarks>Unsupported policies or custom filters report <see cref="LoadBalancingDecisionReason.PreviewUnsupported"/>.</remarks>
    LoadBalancingDecision Preview(in LoadBalancingContext context);
}
