namespace Wiaoj.RateLimiting.Internal;

/// <summary>Non-boxing selector for a single scalar partition key.</summary>
/// <typeparam name="TRequest">The request being partitioned.</typeparam>
/// <typeparam name="TKey">The selected scalar type.</typeparam>
internal sealed class ScalarSelector<TRequest, TKey>(Func<TRequest, TKey> selector) : IPartitionSelector<TRequest> {
    /// <inheritdoc/>
    public int Write(TRequest request, Span<byte> destination) {
        destination[0] = 1;
        return 1 + PartitionKey.WriteScalar(destination[1..], selector(request));
    }
}
