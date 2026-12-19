namespace Wiaoj.LoadBalancing.Internal;

internal sealed class EndpointAccounting(
    EndpointPoolOptions options, bool isEnabled, LocalPoolCapacity? poolCapacity) {
    private readonly Lock _gate = new();
    private int _inFlight;
    private TaskCompletionSource? _drained;
    public EndpointSignals? Signals { get; } =
        options.PassiveHealth is not null || options.TrackLatency || options.RequireActiveReadiness || options.SlowStart is not null ? new(options, isEnabled) : null;

    public int InFlight => Volatile.Read(ref _inFlight);
    public bool IsDraining { get; set; }
    // The outer pool gate protects this generation, including capture and revalidation.
    public long AdmissionGeneration { get; private set; }
    public void InvalidatePendingAdmission() => AdmissionGeneration++;

    public void Reserve() {
        if(poolCapacity is null)
            Increment();
        else
            poolCapacity.Reserve(this);
    }

    public void Release() {
        if(poolCapacity is null)
            Decrement();
        else
            poolCapacity.Release(this);
    }

    public void Increment() => Interlocked.Increment(ref _inFlight);

    public void Decrement() {
        using(_gate.EnterScope()) {
            if(Interlocked.Decrement(ref _inFlight) == 0) {
                _drained?.TrySetResult();
                _drained = null;
            }
        }
    }

    public Task WaitUntilIdle() {
        using(_gate.EnterScope()) {
            return InFlight == 0 ? Task.CompletedTask :
                (_drained ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
    }
}
