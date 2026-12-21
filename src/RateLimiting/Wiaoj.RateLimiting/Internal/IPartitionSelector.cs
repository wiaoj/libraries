namespace Wiaoj.RateLimiting.Internal;

/// <summary>
/// Writes the framed partition value for one request. Implemented once per configured selector
/// so the request path never boxes the selected value as <see cref="object"/>.
/// </summary>
/// <typeparam name="TRequest">The request being partitioned.</typeparam>
internal interface IPartitionSelector<in TRequest> {
    /// <summary>Writes the framed value and returns the number of bytes written.</summary>
    /// <param name="request">The request to select from.</param>
    /// <param name="destination">Destination with room for a framed scalar or pair.</param>
    /// <returns>The number of bytes written.</returns>
    int Write(TRequest request, Span<byte> destination);
}
