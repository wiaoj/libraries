namespace Wiaoj.RateLimiting.Internal;

/// <summary>
/// Permit used when a rule has no concurrency limit. It carries no state and releases nothing.
/// </summary>
internal sealed class NoopPermit : IConcurrencyPermit {
    /// <summary>Does nothing: no slot was reserved.</summary>
    public void Dispose() { }
}
