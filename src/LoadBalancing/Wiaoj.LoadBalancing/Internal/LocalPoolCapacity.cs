namespace Wiaoj.LoadBalancing.Internal;

/// <summary>Optional aggregate counter. Never executes clocks, policies, or other user callbacks.</summary>
internal sealed class LocalPoolCapacity(int maxInFlight) {
    private readonly Lock _gate = new();
    private int _inFlight;

    // An admission takes the outer pool gate before reading this. Other admissions cannot
    // increment either counter until that admission commits; releases can only lower them.
    public bool IsFull {
        get {
            using(_gate.EnterScope())
                return _inFlight >= maxInFlight;
        }
    }

    public void Reserve(EndpointAccounting endpoint) {
        using(_gate.EnterScope()) {
            endpoint.Increment();
            _inFlight++;
        }
    }

    public void Release(EndpointAccounting endpoint) {
        using(_gate.EnterScope()) {
            // Drain continuations are asynchronous; no user code runs under either gate.
            endpoint.Decrement();
            _inFlight--;
        }
    }
}
