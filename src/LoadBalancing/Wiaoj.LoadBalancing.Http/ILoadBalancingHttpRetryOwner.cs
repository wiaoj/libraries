namespace Wiaoj.LoadBalancing.Http;

/// <summary>Reports how many retry layers this HTTP handler owns.</summary>
/// <remarks>
/// The optional Wiaoj HTTP retry-ownership guard discovers this contract by its full name so
/// LoadBalancing.Http and Resilience.Http stay independent packages. A value of zero means the
/// handler owns no retry layer.
/// </remarks>
public interface ILoadBalancingHttpRetryOwner {
    /// <summary>The number of active retry layers owned by this handler.</summary>
    int RetryOwnerCount { get; }
}
