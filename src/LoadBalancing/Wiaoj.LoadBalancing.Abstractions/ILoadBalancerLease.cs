namespace Wiaoj.LoadBalancing;

/// <summary>Represents one reserved operation. Complete or dispose it to release the reservation.</summary>
public interface ILoadBalancerLease<out T> : IDisposable {
    EndpointId EndpointId { get; }
    T Endpoint { get; }
    IEndpointState<T> State { get; }

    /// <summary>Releases the reservation and returns elapsed time since it was acquired.</summary>
    /// <remarks>
    /// Repeated calls to Complete or Dispose never release the reservation twice.
    /// </remarks>
    TimeSpan Complete();
}
