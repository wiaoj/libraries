namespace Wiaoj.Resilience;

/// <summary>
/// Reports that an attempt was detached by an inner cancellation and must not be retried or counted
/// as a backend failure.
/// </summary>
/// <remarks>
/// <para>
/// It derives from <see cref="ArgumentException"/> deliberately: the built-in retry strategies treat
/// an argument exception as a caller error and never retry it, for both exception-only and
/// result-inspecting paths (the latter never sees a result). Circuit execution also treats it as
/// neutral, so it neither trips nor reopens the circuit.
/// </para>
/// <para>
/// A custom pipeline that catches and retries every exception can still retry it; no opaque strategy
/// can be forced to respect the classification.
/// </para>
/// </remarks>
public sealed class CircuitAttemptSettledException : ArgumentException {
    /// <summary>Initializes the exception.</summary>
    /// <param name="message">A bounded description without request contents.</param>
    public CircuitAttemptSettledException(string message) : base(message) { }
}
