namespace Wiaoj.LoadBalancing;

public enum LoadBalancingExecutionStatus {
    Uninitialized,
    Completed,
    AdmissionDenied,
    DeadlineExceeded
}

/// <summary>A completed work value, a typed admission denial, or an expired caller deadline.</summary>
/// <remarks>Completed means the operation ran and returned, not that its protocol-level value indicated success.</remarks>
public readonly struct LoadBalancingExecutionResult<TResult> {
    private readonly TResult _value;

    private LoadBalancingExecutionResult(LoadBalancingExecutionStatus status, TResult value,
        LoadBalancingAdmissionRejectionReason? admissionDenial = null) {
        Status = status;
        _value = value;
        AdmissionDenial = admissionDenial;
    }

    public LoadBalancingExecutionStatus Status { get; }
    public LoadBalancingAdmissionRejectionReason? AdmissionDenial { get; }
    public TResult Value => Status == LoadBalancingExecutionStatus.Completed ? _value :
        throw new InvalidOperationException("Only a completed execution has a result value.");

    // These factories are public so transport-neutral middleware and alternate executors can implement the same contract.
    public static LoadBalancingExecutionResult<TResult> Completed(TResult value) =>
        new(LoadBalancingExecutionStatus.Completed, value);

    public static LoadBalancingExecutionResult<TResult> Denied(LoadBalancingAdmissionRejectionReason denial) =>
        denial is LoadBalancingAdmissionRejectionReason.Busy or LoadBalancingAdmissionRejectionReason.Unavailable or LoadBalancingAdmissionRejectionReason.NoEligibleEndpoint
            ? new(LoadBalancingExecutionStatus.AdmissionDenied, default!, denial)
            : throw new ArgumentOutOfRangeException(nameof(denial));

    public static LoadBalancingExecutionResult<TResult> DeadlineExceeded =>
        new(LoadBalancingExecutionStatus.DeadlineExceeded, default!);
}
