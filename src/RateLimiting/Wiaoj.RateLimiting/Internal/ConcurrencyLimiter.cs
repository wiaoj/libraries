using Wiaoj.Preconditions;
namespace Wiaoj.RateLimiting.Internal;

internal sealed class ConcurrencyLimiter<TRequest>(string name, int permits, int maxKeys, IPartitionSelector<TRequest>? selector)
    : IConcurrencyLimiter<TRequest> where TRequest : notnull {
    private readonly LocalConcurrencyLimiter _limiter = new(permits, maxKeys);
    private readonly string _root = PartitionKey.Root(name);

    public ConcurrencyAcquisition TryAcquire(TRequest request, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        string key = selector is null ? this._root : PartitionKey.Child(this._root, 1, selector, request);
        if(this._limiter.TryAcquire(key, out var lease, out var decision, cancellationToken)) {
            return new ConcurrencyAcquisition(lease);
        }
        return decision is RateLimitRejection rejection
            ? new ConcurrencyAcquisition(rejection, selector is null ? 0 : 1, selector is null ? 0 : 1)
            : throw new InvalidOperationException("A refused acquisition must include a rejection.");
    }
}
