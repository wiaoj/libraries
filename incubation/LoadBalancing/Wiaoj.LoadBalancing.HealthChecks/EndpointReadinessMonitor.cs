using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing.HealthChecks;

/// <summary>Polls the configured backends of a pool that requires active readiness.</summary>
/// <remarks>
/// Call RunAsync explicitly and cancel its token to stop. The probe must honor cancellation;
/// the monitor never detaches a probe or starts the next one before the current operation returns.
/// </remarks>
public sealed class EndpointReadinessMonitor<T> {
    private static readonly TimeSpan MaxTimerPeriod = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
    private readonly EndpointPool<T> _pool;
    private readonly Func<T, CancellationToken, ValueTask<bool>> _probe;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _timeout;

    public EndpointReadinessMonitor(EndpointPool<T> pool, Func<T, CancellationToken, ValueTask<bool>> probe,
        TimeSpan interval, TimeSpan timeout) {
        Preca.ThrowIfNull(pool, static () => new ArgumentNullException(nameof(pool)));
        Preca.ThrowIfNull(probe, static () => new ArgumentNullException(nameof(probe)));
        ValidatePeriod(interval, nameof(interval));
        ValidatePeriod(timeout, nameof(timeout));
        _pool = pool;
        _probe = probe;
        _interval = interval;
        _timeout = timeout;
    }

    private static void ValidatePeriod(TimeSpan period, string parameterName) {
        if(period < TimeSpan.FromMilliseconds(1) || period > MaxTimerPeriod)
            throw new ArgumentOutOfRangeException(parameterName, "The period must fit a positive timer delay.");
    }

    /// <summary>Runs one probe at a time. Cancellation stops the loop and resets readiness.</summary>
    public async Task RunAsync(CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        using var session = _pool.StartReadinessMonitor();
        TimeProvider clock = session.Clock;
        while(true) {
            cancellationToken.ThrowIfCancellationRequested();
            session.BeginRound();
            while(session.TryBeginProbe(out var ticket)) {
                cancellationToken.ThrowIfCancellationRequested();
                bool ready = await ProbeAsync(ticket.Endpoint, clock, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                session.CompleteProbe(ticket, ready);
            }
            await Task.Delay(_interval, clock, cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask<bool> ProbeAsync(T endpoint, TimeProvider clock, CancellationToken cancellationToken) {
        using CancellationTokenSource deadline = new(_timeout, clock);
        using CancellationTokenSource probeCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try {
            bool ready = await _probe(endpoint, probeCancellation.Token).ConfigureAwait(false);
            return ready && !deadline.IsCancellationRequested;
        } catch(OperationCanceledException) when(deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested) {
            return false;
        }
    }
}
