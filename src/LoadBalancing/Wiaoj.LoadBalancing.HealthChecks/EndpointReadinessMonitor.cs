using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing.HealthChecks;

/// <summary>Polls the configured backends of a pool that requires active readiness.</summary>
/// <remarks>
/// Call RunAsync explicitly and cancel its token to stop. The probe must honor cancellation;
/// the monitor never detaches a probe or starts the next one before the current operation returns.
/// </remarks>
public sealed partial class EndpointReadinessMonitor<T> {
    private static readonly TimeSpan MaxTimerPeriod = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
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
        Preca.ThrowIf(period < TimeSpan.FromMilliseconds(1) || period > MaxTimerPeriod, parameterName,
            static name => new ArgumentOutOfRangeException(name, "The period must fit a positive timer delay."));
    }

    /// <summary>Runs one probe at a time. Cancellation stops the loop and resets readiness.</summary>
    public async Task RunAsync(CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        var session = _pool.StartReadinessMonitor();
        string stopReason = "Faulted";
        bool reportStop = true;
        int warnedReasons = 0;
        try {
            using(session) {
                ReportStarted();
                TimeProvider clock = session.Clock;
                while(true) {
                    cancellationToken.ThrowIfCancellationRequested();
                    session.BeginRound();
                    RoundCounts counts = default;
                    while(session.TryBeginProbe(out var ticket)) {
                        cancellationToken.ThrowIfCancellationRequested();
                        ProbeResult result = await ProbeAsync(ticket.Endpoint, clock, cancellationToken).ConfigureAwait(false);
                        cancellationToken.ThrowIfCancellationRequested();
                        counts.Probed++;
                        if(!session.CompleteProbe(ticket, result.Ready))
                            counts.Discarded++;
                        else if(result.Ready)
                            counts.Ready++;
                        else
                            counts.NotReady++;
                        switch(result.Failure) {
                            case ProbeFailure.Timeout: counts.TimedOut++; break;
                            case ProbeFailure.Transient: counts.Transient++; break;
                            case ProbeFailure.Configuration: counts.Configuration++; break;
                            case ProbeFailure.Unexpected: counts.Unexpected++; break;
                        }
                        if(result.Failure != ProbeFailure.None) {
                            int flag = 1 << (int)result.Failure;
                            bool firstWarning = (result.Failure is ProbeFailure.Configuration or ProbeFailure.Unexpected) &&
                                (warnedReasons & flag) == 0;
                            warnedReasons |= flag;
                            ReportFailure(result.Failure, firstWarning);
                        }
                    }
                    ReportRound(in counts);
                    await Task.Delay(_interval, clock, cancellationToken).ConfigureAwait(false);
                }
            }
        } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            stopReason = "Canceled";
            throw;
        } catch(Exception error) when(IsFatal(error)) {
            // A catastrophic provider failure must escape without a second logging attempt.
            reportStop = false;
            throw;
        } finally {
            // The using scope has reset readiness before this lifecycle record is emitted.
            if(reportStop)
                ReportStopped(stopReason);
        }
    }

    private async ValueTask<ProbeResult> ProbeAsync(T endpoint, TimeProvider clock, CancellationToken cancellationToken) {
        using CancellationTokenSource deadline = new(_timeout, clock);
        using CancellationTokenSource probeCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        bool ready;
        try {
            ready = await _probe(endpoint, probeCancellation.Token).ConfigureAwait(false);
        } catch(Exception error) when(!IsFatal(error)) {
            cancellationToken.ThrowIfCancellationRequested();
            return new(false, error switch {
                OperationCanceledException when deadline.IsCancellationRequested => ProbeFailure.Timeout,
                OperationCanceledException or HttpRequestException or IOException or TimeoutException => ProbeFailure.Transient,
                ArgumentException or InvalidOperationException or NotSupportedException => ProbeFailure.Configuration,
                _ => ProbeFailure.Unexpected
            });
        }
        cancellationToken.ThrowIfCancellationRequested();
        return deadline.IsCancellationRequested ? new(false, ProbeFailure.Timeout) : new(ready, ProbeFailure.None);
    }

    private static bool IsFatal(Exception error) => error is OutOfMemoryException or StackOverflowException or AccessViolationException;

    // Only bounded classifications are logged; callbacks may contain private addresses or payloads.
    private void ReportFailure(ProbeFailure failure, bool firstWarning) {
        if(_logger == NullLogger.Instance)
            return;
        try {
            if(firstWarning)
                ReadinessProbeWarning(_logger, failure);
            else
                ReadinessProbeDetail(_logger, failure);
        } catch(Exception error) when(!IsFatal(error)) { }
    }

    private void ReportStarted() {
        try { ReadinessStarted(_logger); }
        catch(Exception error) when(!IsFatal(error)) { }
    }

    private void ReportStopped(string reason) {
        try { ReadinessStopped(_logger, reason); }
        catch(Exception error) when(!IsFatal(error)) { }
    }

    private void ReportRound(in RoundCounts counts) {
        try {
            ReadinessRound(_logger, counts.Probed, counts.Ready, counts.NotReady, counts.TimedOut,
                counts.Transient, counts.Configuration, counts.Unexpected, counts.Discarded);
        } catch(Exception error) when(!IsFatal(error)) { }
    }

    [LoggerMessage(1, LogLevel.Warning, "Readiness probe failed: {Reason}.")]
    private static partial void ReadinessProbeWarning(ILogger logger, ProbeFailure reason);

    [LoggerMessage(2110, LogLevel.Debug, "Readiness probe failed: {Reason}.")]
    private static partial void ReadinessProbeDetail(ILogger logger, ProbeFailure reason);

    [LoggerMessage(2111, LogLevel.Information, "Readiness monitor started.")]
    private static partial void ReadinessStarted(ILogger logger);

    [LoggerMessage(2112, LogLevel.Information, "Readiness monitor stopped: {Reason}.")]
    private static partial void ReadinessStopped(ILogger logger, string reason);

    [LoggerMessage(2113, LogLevel.Debug, "Readiness round completed: {Probed} probed, {Ready} ready, {NotReady} not ready, {TimedOut} timed out, {Transient} transient, {Configuration} configuration, {Unexpected} unexpected, {Discarded} discarded.")]
    private static partial void ReadinessRound(ILogger logger, int probed, int ready, int notReady, int timedOut,
        int transient, int configuration, int unexpected, int discarded);

    private enum ProbeFailure { None, Timeout, Transient, Configuration, Unexpected }
    private readonly record struct ProbeResult(bool Ready, ProbeFailure Failure);
    private struct RoundCounts {
        internal int Probed, Ready, NotReady, TimedOut, Transient, Configuration, Unexpected, Discarded;
    }
}
