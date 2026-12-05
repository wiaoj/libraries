namespace Wiaoj.LoadBalancing;

public enum CoalescingStatus {
    Uninitialized,
    Succeeded,
    CapacityReached,
    NoEligibleEndpoint
}

/// <summary>An execution result or an ordinary admission rejection.</summary>
public readonly struct CoalescingResult<TResult> {
    private readonly Payload _payload;

    private CoalescingResult(CoalescingStatus status, Payload payload) {
        Status = status;
        _payload = payload;
    }

    internal static CoalescingResult<TResult> Succeeded(TResult value) =>
        new(CoalescingStatus.Succeeded, new Payload(value));

    internal static CoalescingResult<TResult> CapacityReached =>
        new(CoalescingStatus.CapacityReached, default);

    internal static CoalescingResult<TResult> NoEligibleEndpoint =>
        new(CoalescingStatus.NoEligibleEndpoint, default);

    public CoalescingStatus Status { get; }

    /// <summary>The operation value, which may be null when TResult permits it.</summary>
    public TResult Value => Status == CoalescingStatus.Succeeded ? _payload.Value :
        throw new InvalidOperationException("Only a successful execution has a result value.");

    // Only the successful factory creates a payload that can be read.
    private readonly record struct Payload(TResult Value);
}
