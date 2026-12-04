using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Buffers;
using System.Diagnostics;
using Wiaoj.DistributedCounter.Diagnostics;
using Wiaoj.DistributedCounter.Internal;
using Wiaoj.DistributedCounter.Internal.Logging;

namespace Wiaoj.DistributedCounter.Hosting;

/// <summary>
/// Background service responsible for periodic batch flushing of buffered distributed counters across storages.
/// </summary>
internal sealed class CounterAutoFlushService : BackgroundService {
    private readonly IBufferedCounterSource _source;
    private readonly DistributedCounterOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CounterAutoFlushService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="CounterAutoFlushService"/> class.
    /// </summary>
    public CounterAutoFlushService(
        IDistributedCounterFactory factory,
        IOptions<DistributedCounterOptions> options,
        TimeProvider timeProvider,
        ILogger<CounterAutoFlushService> logger) {

        this._options = options.Value;
        this._timeProvider = timeProvider;
        this._logger = logger;

        if(factory is IBufferedCounterSource source) {
            this._source = source;
        }
        else {
            throw new InvalidOperationException("The configured IDistributedCounterFactory does not implement IBufferedCounterSource. Auto-flush cannot operate.");
        }
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        if(this._options.AutoFlushInterval <= TimeSpan.Zero) {
            this._logger.LogWarning("AutoFlushInterval is zero or negative. Background flush service is disabled.");
            return;
        }

        using PeriodicTimer timer = new(this._options.AutoFlushInterval, this._timeProvider);

        try {
            while(await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false)) {
                try {
                    await FlushAllStoragesAsync(stoppingToken).ConfigureAwait(false);
                }
                catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) {
                    break;
                }
                catch(Exception ex) {
                    this._logger.LogError(ex, "Critical failure occurred during distributed counter auto-flush loop.");
                }
            }
        }
        catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { }
    }

    /// <inheritdoc/>
    public override async Task StopAsync(CancellationToken cancellationToken) {
        // Stop periodic admissions before taking the last snapshot.
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        this._logger.LogInformation("Application is stopping. Performing final distributed counter flush...");
        try {
            await FlushAllStoragesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch(Exception ex) {
            this._logger.LogError(ex, "Final batch flush failed during shutdown.");
        }
    }

    private async Task FlushAllStoragesAsync(CancellationToken cancellationToken) {
        IEnumerable<BufferedDistributedCounter> counters = this._source.GetBufferedCounters();

        // Group buffered counters by their assigned storage
        IEnumerable<IGrouping<ICounterStorage, BufferedDistributedCounter>> storageGroups = counters.GroupBy(static c => c.Storage);

        foreach(IGrouping<ICounterStorage, BufferedDistributedCounter> group in storageGroups) {
            await FlushStorageBatchAsync(group.Key, group, cancellationToken).ConfigureAwait(false);
        }
    }

    internal async Task FlushStorageBatchAsync(
        ICounterStorage storage,
        IEnumerable<BufferedDistributedCounter> counters,
        CancellationToken cancellationToken) {

        using Activity? activity = DistributedCounterTracing.Source.StartActivity("distributed_counter.flush_batch");
        BufferedDistributedCounter[] candidates = counters.ToArray();
        if(candidates.Length == 0) return;

        CounterUpdate[] updates = ArrayPool<CounterUpdate>.Shared.Rent(candidates.Length);
        BufferedDistributedCounter[] owners = ArrayPool<BufferedDistributedCounter>.Shared.Rent(candidates.Length);
        CounterBatchOutcome[] outcomes = ArrayPool<CounterBatchOutcome>.Shared.Rent(candidates.Length);
        long[] values = ArrayPool<long>.Shared.Rent(candidates.Length);
        int captured = 0;
        int rejected = 0;
        int unknown = 0;
        Exception? failure = null;
        long startTimestamp = Stopwatch.GetTimestamp();
        try {
            try {
                foreach(BufferedDistributedCounter counter in candidates) {
                    cancellationToken.ThrowIfCancellationRequested();
                    if(counter.TryBeginFlush(out CounterUpdate update)) {
                        updates[captured] = update;
                        owners[captured] = counter;
                        outcomes[captured] = new(CounterBatchOutcomeStatus.NotApplied, 0);
                        captured++;
                    }
                }

                if(captured == 0) return;
                cancellationToken.ThrowIfCancellationRequested();
                // From here, a provider must give positive evidence before an update can be retried.
                outcomes.AsSpan(0, captured).Clear();
                if(storage is ICounterBatchOutcomeStorage reporting) {
                    await reporting.BatchIncrementWithOutcomesAsync(updates.AsMemory(0, captured),
                        outcomes.AsMemory(0, captured), cancellationToken).ConfigureAwait(false);
                }
                else {
                    await storage.BatchIncrementAsync(updates.AsMemory(0, captured),
                        values.AsMemory(0, captured), cancellationToken).ConfigureAwait(false);
                    for(int i = 0; i < captured; i++) {
                        outcomes[i] = new(CounterBatchOutcomeStatus.Applied, values[i]);
                    }
                }
            }
            catch(Exception ex) {
                failure = ex;
            }
            finally {
                // Release every acquired per-key lease before diagnostics; diagnostic code cannot requeue a success.
                for(int i = 0; i < captured; i++) {
                    CounterBatchOutcome outcome = outcomes[i];
                    values[i] = owners[i].FinishFlush(updates[i], outcome);
                    if(outcome.Status == CounterBatchOutcomeStatus.NotApplied) rejected++;
                    else if(outcome.Status != CounterBatchOutcomeStatus.Applied) unknown++;
                }
            }

            for(int i = 0; i < captured; i++) {
                if(outcomes[i].Status is not (CounterBatchOutcomeStatus.Applied or CounterBatchOutcomeStatus.NotApplied)) {
                    this._logger.LogWarning("Buffered counter {CounterKey} has an unknown storage outcome for delta {Delta}.",
                        updates[i].Key.Value, updates[i].Amount);
                }
                if(values[i] != 0) {
                    long drift = values[i];
                    long actual = outcomes[i].Value;
                    this._logger.LogSelfHealing(updates[i].Key.Value, actual - drift, actual, drift);
                    activity?.AddEvent(new ActivityEvent("SelfHealingDrift", tags: new ActivityTagsCollection {
                        { "key", updates[i].Key.Value }, { "drift", drift }
                    }));
                }
            }

            if(unknown > 0 || rejected > 0) {
                this._logger.LogWarning(
                    "Distributed counter flush returned {NotApplied} unapplied updates and {Unknown} unknown outcomes. " +
                    "Only confirmed unapplied updates are eligible for automatic retry.",
                    rejected, unknown);
                if(unknown > 0) DistributedCounterMetrics.RecordUnknownFlushUpdates(unknown);
            }

            if(failure is not null) {
                activity?.SetStatus(ActivityStatusCode.Error, failure.Message);
                this._logger.LogFlushFailed(captured, failure);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
            }

            if(unknown > 0 || rejected > 0) activity?.SetStatus(ActivityStatusCode.Error, "Partial flush outcome");
            DistributedCounterMetrics.RecordFlush();
            TimeSpan elapsed = Stopwatch.GetElapsedTime(startTimestamp);
            DistributedCounterMetrics.RecordFlushDuration(elapsed.TotalMilliseconds);
            this._logger.LogBatchFlushCompleted(captured - rejected - unknown, elapsed.TotalMilliseconds);
        }
        finally {
            ArrayPool<CounterUpdate>.Shared.Return(updates, clearArray: true);
            ArrayPool<BufferedDistributedCounter>.Shared.Return(owners, clearArray: true);
            ArrayPool<CounterBatchOutcome>.Shared.Return(outcomes);
            ArrayPool<long>.Shared.Return(values);
        }
    }
}
