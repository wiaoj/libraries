namespace Wiaoj.LoadBalancing.Resilience;

/// <summary>
/// Reports that a circuit attempt was detached by an inner cancellation and must not be retried.
/// </summary>
/// <remarks>
/// <para>
/// It derives from <see cref="ArgumentException"/> deliberately: the built-in retry strategies
/// treat an argument exception as a caller error and never retry it, for both exception-only and
/// result-inspecting paths (the latter never sees a result). The name, not the base type, is the
/// contract for callers.
/// </para>
/// <para>
/// A custom pipeline that catches and retries every exception can still retry it. The adapter
/// cannot enforce non-retryability across a fully opaque pipeline.
/// </para>
/// </remarks>
public sealed class CircuitAttemptSettledException : ArgumentException {
    /// <summary>Initializes the exception.</summary>
    /// <param name="message">A bounded description without request contents.</param>
    public CircuitAttemptSettledException(string message) : base(message) { }
}
