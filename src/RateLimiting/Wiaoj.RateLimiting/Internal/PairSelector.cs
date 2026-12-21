namespace Wiaoj.RateLimiting.Internal;

/// <summary>Non-boxing selector for a pair of scalar partition keys.</summary>
/// <typeparam name="TRequest">The request being partitioned.</typeparam>
/// <typeparam name="TFirst">The first selected scalar type.</typeparam>
/// <typeparam name="TSecond">The second selected scalar type.</typeparam>
internal sealed class PairSelector<TRequest, TFirst, TSecond>(Func<TRequest, (TFirst, TSecond)> selector) : IPartitionSelector<TRequest> {
    /// <inheritdoc/>
    public int Write(TRequest request, Span<byte> destination) {
        (TFirst first, TSecond second) = selector(request);
        destination[0] = 2;
        int offset = 1;
        offset += PartitionKey.WriteScalar(destination[offset..], first);
        offset += PartitionKey.WriteScalar(destination[offset..], second);
        return offset;
    }
}
