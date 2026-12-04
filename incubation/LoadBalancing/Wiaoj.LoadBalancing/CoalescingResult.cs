namespace Wiaoj.LoadBalancing;

public enum CoalescingStatus {
    Uninitialized,
    Succeeded,
    CapacityReached,
    NoEligibleEndpoint
}

/// <summary>An execution result or an ordinary admission rejection.</summary>
public readonly struct CoalescingResult<TResult> {
    private readonly TResult? _value;

    internal CoalescingResult(CoalescingStatus status, TResult? value = default) {
        Status = status;
        _value = value;
    }

    public CoalescingStatus Status { get; }

    /// <summary>The operation value, which may be null when TResult permits it.</summary>
    public TResult Value => Status == CoalescingStatus.Succeeded ? _value! :
        throw new InvalidOperationException("Only a successful execution has a result value.");
}
