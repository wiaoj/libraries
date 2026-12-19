namespace Wiaoj.LoadBalancing.Internal;

internal sealed class JointCapacityLease<T>(ILoadBalancerLease<T> local, IAsyncDisposable external)
    : IAsyncLoadBalancerLease<T>, IEndpointObservation {
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _releaseStarted;

    public EndpointId EndpointId => local.EndpointId;
    public T Endpoint => local.Endpoint;

    public bool TryRecord(EndpointObservation outcome) => local.TryRecordObservation(outcome);

    public ValueTask DisposeAsync() {
        if(Interlocked.Exchange(ref _releaseStarted, 1) == 0)
            _ = ReleaseOnceAsync();
        return new(_released.Task);
    }

    private async Task ReleaseOnceAsync() {
        try {
            await ReleaseAsync(local, external).ConfigureAwait(false);
            _released.SetResult();
        } catch(Exception error) {
            _released.SetException(error);
        }
    }

    public static async ValueTask ReleaseAsync(ILoadBalancerLease<T> local, IAsyncDisposable? external) {
        try {
            if(external is not null)
                await external.DisposeAsync().ConfigureAwait(false);
        } finally {
            local.Dispose();
        }
    }
}
