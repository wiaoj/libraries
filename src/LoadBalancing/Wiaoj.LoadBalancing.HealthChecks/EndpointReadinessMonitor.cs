using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing.HealthChecks;

/// <summary>Polls the configured backends of a pool that requires active readiness.</summary>
/// <remarks>
/// Call RunAsync explicitly and cancel its token to stop. The probe must honor cancellation;
/// the monitor never detaches a probe or starts the next one before the current operation returns.
/// </remarks>
public sealed class EndpointReadinessMonitor<T> {
    private static readonly TimeSpan MaxTimerPeriod = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
    private static readonly Action<ILogger, string, Exception?> LogProbeFailure =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(1, "ReadinessProbeFailure"),
            "Readiness probe failed: {Reason}.");
    private readonly EndpointPool<T> _pool;
    private readonly Func<T, CancellationToken, ValueTask<bool>> _probe;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _timeout;
    private readonly ILogger _logger;

    public EndpointReadinessMonitor(EndpointPool<T> pool, Func<T, CancellationToken, ValueTask<bool>> probe,
        TimeSpan interval, TimeSpan timeout)
        : this(pool, probe, interval, timeout, NullLogger.Instance) { }

    public EndpointReadinessMonitor(EndpointPool<T> pool, Func<T, CancellationToken, ValueTask<bool>> probe,
        TimeSpan interval, TimeSpan timeout, ILogger logger) {
        Preca.ThrowIfNull(pool, static () => new ArgumentNullException(nameof(pool)));
        Preca.ThrowIfNull(probe, static () => new ArgumentNullException(nameof(probe)));
        Preca.ThrowIfNull(logger, static () => new ArgumentNullException(nameof(logger)));
        ValidatePeriod(interval, nameof(interval));
        ValidatePeriod(timeout, nameof(timeout));
        _pool = pool;
        _probe = probe;
        _interval = interval;
        _timeout = timeout;
        _logger = logger;
    }

    internal static void ValidatePeriod(TimeSpan period, string parameterName) {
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
        bool ready;
        try {
            ready = await _probe(endpoint, probeCancellation.Token).ConfigureAwait(false);
        } catch(Exception error) when(error is not (OutOfMemoryException or StackOverflowException or AccessViolationException)) {
            cancellationToken.ThrowIfCancellationRequested();
            return Failed(error switch {
                OperationCanceledException when deadline.IsCancellationRequested => "Timeout",
                OperationCanceledException or HttpRequestException or IOException or TimeoutException => "Transient",
                ArgumentException or InvalidOperationException or NotSupportedException => "Configuration",
                _ => "Unexpected"
            });
        }
        cancellationToken.ThrowIfCancellationRequested();
        return deadline.IsCancellationRequested ? Failed("Timeout") : ready;
    }

    // Probe exceptions may have endpoint addresses, credentials or user-provided payloads.
    private bool Failed(string reason) {
        try {
            LogProbeFailure(_logger, reason, null);
        } catch(Exception error) when(error is not (OutOfMemoryException or StackOverflowException or AccessViolationException)) {
            // An optional diagnostic sink must not stop probing healthy siblings.
        }
        return false;
    }
}
