using Wiaoj.DistributedCounter.StackExchangeRedis;
#nullable enable

using System;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Wiaoj.DistributedCounter;

namespace Wiaoj.Benchmarks.DistributedCounter;

internal static partial class RedisCompletedWorkload {
    private const int PacedBatchSize = 64;
    private const int PacedQueueCapacity = 4;
    private const int PacedWindowSeconds = 2;
    private const int ModestBatchesPerSecond = 20;
    private const int PressureBatchesPerSecond = 600;

    internal static async Task<int> RunPacedAsync(string[] args) {
        if(args is not [var address] || !IPEndPoint.TryParse(address, out IPEndPoint? endpoint) ||
            !IPAddress.IsLoopback(endpoint.Address) || endpoint.Port == 0) {
            Console.Error.WriteLine("Usage: --redis-paced <literal-loopback-ip:port>");
            return 2;
        }

        using CancellationTokenSource stop = new();
        void OnCancel(object? _, ConsoleCancelEventArgs e) {
            e.Cancel = true;
            stop.Cancel();
        }

        Console.CancelKeyPress += OnCancel;
        try {
            await using ConnectionMultiplexer connection =
                await ConnectionMultiplexer.ConnectAsync(LoopbackSettings(endpoint)).WaitAsync(stop.Token);
            IServer redis = ValidateStandalone(connection, endpoint);
            Write(new {
                type = "paced-environment",
                runtime = RuntimeInformation.FrameworkDescription,
                os = RuntimeInformation.OSDescription,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                processor_count = Environment.ProcessorCount,
                redis = redis.Version.ToString(),
                workers = 1,
                batch_size = PacedBatchSize,
                queue_capacity_batches = PacedQueueCapacity,
                window_seconds = PacedWindowSeconds
            });

            await MeasurePacedAsync(connection, buffered: false, ModestBatchesPerSecond, stop.Token);
            await MeasurePacedAsync(connection, buffered: true, ModestBatchesPerSecond, stop.Token);
            await MeasurePacedAsync(connection, buffered: true, PressureBatchesPerSecond, stop.Token);
            await MeasurePacedAsync(connection, buffered: false, PressureBatchesPerSecond, stop.Token);
            return 0;
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) {
            return 130;
        }
        catch(PacedFailure ex) {
            Write(new {
                type = "paced-failure",
                outcome = "not-verified",
                strategy = ex.Strategy,
                stage = ex.Stage,
                error_type = ex.InnerException?.GetType().Name,
                offered_batches_planned = ex.Offers.Planned,
                generator_missed_batches_observed = ex.Offers.Missed,
                queue_rejected_batches_observed = ex.Offers.Rejected,
                admitted_batches = ex.Offers.Admitted,
                acknowledged_batches = ex.Acknowledged,
                unresolved_admitted_batches = ex.Offers.Admitted - ex.Acknowledged
            });
            return stop.IsCancellationRequested ? 130 : 1;
        }
        finally {
            Console.CancelKeyPress -= OnCancel;
        }
    }

    private static async Task MeasurePacedAsync(IConnectionMultiplexer connection, bool buffered,
        int rate, CancellationToken cancellationToken) {
        IServiceCollection services = new ServiceCollection();
        services.AddSingleton(connection);
        services.AddDistributedCounter(builder => {
            builder.UseRedisConnection();
            builder.AddImmediateCounter<ImmediateTag>();
            builder.AddBufferedCounter<BufferedTag>();
        });

        await using ServiceProvider provider = services.BuildServiceProvider();
        IDistributedCounterService counters = provider.GetRequiredService<IDistributedCounterService>();
        ICounterStorage storage = provider.GetRequiredService<ICounterStorage>();
        string name = Guid.NewGuid().ToString("N");
        string strategy = buffered ? "buffered-and-flushed" : "immediate";
        IDistributedCounter counter = buffered
            ? provider.GetRequiredService<IDistributedCounter<BufferedTag>>().ForKey(name)
            : provider.GetRequiredService<IDistributedCounter<ImmediateTag>>().ForKey(name);

        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(PacedWindowSeconds + 20));
        CancellationToken ct = deadline.Token;
        PaceOffers offers = new(rate * PacedWindowSeconds);
        PaceProgress progress = new();
        string stage = "warm-up";
        object? result = null;
        PacedFailure? failure = null;
        try {
            await WriteBatchAsync(counter, counters, buffered, PacedBatchSize, ct);
            if((await storage.GetAsync(counter.Key, ct)).Value != PacedBatchSize) {
                throw new InvalidOperationException("Paced warm-up did not commit the exact batch.");
            }
            await counter.ResetAsync(ct);

            stage = "offer-or-drain";
            PaceTiming timing = await ExecutePaceAsync(offers, progress, rate,
                token => WriteBatchAsync(counter, counters, buffered, PacedBatchSize, token), ct);

            stage = "final-flush";
            if(buffered) await counters.FlushAllAsync(ct);
            TimeSpan elapsed = Stopwatch.GetElapsedTime(timing.Start);
            TimeSpan drain = Stopwatch.GetElapsedTime(timing.Cutoff);

            stage = "reconcile";
            long acknowledged = progress.Acknowledged * PacedBatchSize;
            long persisted = (await storage.GetAsync(counter.Key, ct)).Value;
            if(offers.Missed + offers.Rejected + offers.Admitted != offers.Planned ||
                timing.AcknowledgedAtCutoff + timing.PendingAtCutoff != offers.Admitted ||
                progress.Acknowledged == 0 || progress.Acknowledged != offers.Admitted || acknowledged != persisted) {
                throw new InvalidOperationException($"Paced accounting mismatch: acknowledged increments {acknowledged}; Redis {persisted}.");
            }

            result = new {
                type = "paced-result",
                strategy,
                batch_size = PacedBatchSize,
                planned_offered_increments_per_second = rate * PacedBatchSize,
                planned_offered_batches = offers.Planned,
                generator_missed_batches = offers.Missed,
                queue_rejected_batches = offers.Rejected,
                admitted_batches = offers.Admitted,
                acknowledged_batches_at_cutoff = timing.AcknowledgedAtCutoff,
                pending_batches_at_cutoff = timing.PendingAtCutoff,
                acknowledged_batches_after_drain = progress.Acknowledged,
                acknowledged_increments_after_drain = acknowledged,
                redis_increments = persisted,
                observed_offer_seconds = Stopwatch.GetElapsedTime(timing.Start, timing.Cutoff).TotalSeconds,
                drain_seconds_including_final_flush = drain.TotalSeconds,
                elapsed_seconds_including_drain = elapsed.TotalSeconds,
                acknowledged_increments_per_second_including_drain = acknowledged / elapsed.TotalSeconds,
                scheduled_to_ack_batch_ms = new {
                    p50_upper = PercentileUpperBound(progress.Histogram, progress.Acknowledged, 0.50),
                    p95_upper = PercentileUpperBound(progress.Histogram, progress.Acknowledged, 0.95),
                    p99_upper = PercentileUpperBound(progress.Histogram, progress.Acknowledged, 0.99),
                    max = TimeSpan.FromTicks(progress.MaxTicks).TotalMilliseconds,
                    overflow_batches = progress.Histogram[^1]
                }
            };
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) {
            // No partial results become a comparison, and no unacknowledged work is replayed.
            failure = new PacedFailure(strategy, stage, offers, progress.Acknowledged, ex);
        }
        finally {
            using CancellationTokenSource cleanup = new(TimeSpan.FromSeconds(5));
            try {
                await storage.DeleteAsync(counter.Key, cleanup.Token).AsTask().WaitAsync(cleanup.Token);
            }
            catch(Exception ex) when(ex is not OutOfMemoryException) {
                if(failure is null) failure = new PacedFailure(strategy, "cleanup", offers, progress.Acknowledged, ex);
                else Console.Error.WriteLine($"Paced cleanup also failed ({ex.GetType().Name}). Discard the disposable Redis instance.");
            }
        }

        if(failure is not null) throw failure;
        Write(result!);
    }

    private static Channel<long> CreatePaceQueue() => Channel.CreateBounded<long>(new BoundedChannelOptions(PacedQueueCapacity) {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.Wait // TryWrite returns false for a full queue; nothing is dropped as an apparent success.
    });

    private static async Task<PaceTiming> ExecutePaceAsync(PaceOffers offers, PaceProgress progress, int rate,
        Func<CancellationToken, Task> sendBatch, CancellationToken cancellationToken) {
        Channel<long> channel = CreatePaceQueue();
        using CancellationTokenSource workerStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken ct = workerStop.Token;

        async Task ConsumeAsync() {
            try {
                await foreach(long scheduled in channel.Reader.ReadAllAsync(ct)) {
                    ct.ThrowIfCancellationRequested();
                    await sendBatch(ct);
                    long elapsed = Stopwatch.GetElapsedTime(scheduled).Ticks;
                    progress.Histogram[Math.Min((int)(elapsed / BucketTicks), Buckets - 1)]++;
                    progress.MaxTicks = Math.Max(progress.MaxTicks, elapsed);
                    lock(progress) progress.Acknowledged++;
                }
            }
            catch {
                workerStop.Cancel();
                throw;
            }
        }

        Task worker = ConsumeAsync();
        long start = Stopwatch.GetTimestamp();
        long cutoff = 0;
        long acknowledgedAtCutoff = 0;
        try {
            await ProduceAsync(offers, channel.Writer, start, rate, ct);
            lock(progress) {
                cutoff = Stopwatch.GetTimestamp();
                acknowledgedAtCutoff = progress.Acknowledged;
            }
        }
        catch {
            workerStop.Cancel();
            // Observe a real worker fault rather than reporting only the producer's resulting cancellation.
            await worker;
            throw;
        }
        finally {
            channel.Writer.TryComplete();
        }

        await worker;
        return new(start, cutoff, acknowledgedAtCutoff, offers.Admitted - acknowledgedAtCutoff);
    }

    private static async Task ProduceAsync(PaceOffers offers, ChannelWriter<long> writer, long start, int rate,
        CancellationToken cancellationToken) {
        long windowTicks = PacedWindowSeconds * Stopwatch.Frequency;
        while(true) {
            cancellationToken.ThrowIfCancellationRequested();
            long elapsed = Stopwatch.GetTimestamp() - start;
            if(elapsed >= windowTicks) break;

            int due = Math.Min(offers.Planned - 1, (int)(elapsed * rate / Stopwatch.Frequency));
            if(due >= offers.Next) {
                offers.Attempt(writer, due, start + due * Stopwatch.Frequency / rate);
            }

            long nextTick = Math.Min(windowTicks, offers.Next * Stopwatch.Frequency / rate);
            long untilNext = nextTick - (Stopwatch.GetTimestamp() - start);
            if(untilNext > 0) {
                double milliseconds = untilNext * 1_000.0 / Stopwatch.Frequency;
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1.0, milliseconds)), cancellationToken);
            }
        }

        offers.Finish();
    }

    internal static async Task<int> VerifyPacedAccountingAsync() {
        Channel<long> channel = CreatePaceQueue();
        PaceOffers offers = new(10);
        offers.Attempt(channel.Writer, 2, 20); // slots 0 and 1 missed
        for(int slot = 3; slot <= 6; slot++) offers.Attempt(channel.Writer, slot, slot * 10);
        offers.Finish();
        if(offers.Admitted != 4 || offers.Rejected != 1 || offers.Missed != 5 ||
            !channel.Reader.TryRead(out long first) || first != 20) {
            throw new InvalidOperationException("Paced check failed to distinguish missed, queued and rejected offers.");
        }

        PaceOffers failed = new(100);
        PaceProgress progress = new();
        int attempts = 0;
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
        try {
            await ExecutePaceAsync(failed, progress, 50, _ => {
                attempts++;
                throw new PacedVerificationException();
            }, deadline.Token);
            throw new InvalidOperationException("Paced check hid an uncertain send failure.");
        }
        catch(PacedVerificationException) when(attempts == 1 && progress.Acknowledged == 0 && failed.Admitted >= 1) {
            Console.WriteLine("Paced accounting verified: bounded admission, separate misses and rejection, uncertain send faults without replay.");
            return 0;
        }
    }

    private sealed class PaceOffers(int planned) {
        public int Planned { get; } = planned;
        public int Next { get; private set; }
        public int Missed { get; private set; }
        public int Rejected { get; private set; }
        public int Admitted { get; private set; }

        public void Attempt(ChannelWriter<long> writer, int due, long scheduled) {
            Missed += due - Next; // Scheduler lateness is not queue rejection, and does not trigger catch-up bursts.
            if(writer.TryWrite(scheduled)) Admitted++;
            else Rejected++;
            Next = due + 1;
        }

        public void Finish() {
            Missed += Planned - Next;
            Next = Planned;
        }
    }

    private sealed class PaceProgress {
        public long Acknowledged;
        public long MaxTicks;
        public long[] Histogram { get; } = new long[Buckets];
    }

    private readonly record struct PaceTiming(long Start, long Cutoff, long AcknowledgedAtCutoff, long PendingAtCutoff);
    private sealed class PacedFailure(string strategy, string stage, PaceOffers offers, long acknowledged, Exception inner)
        : Exception("Paced comparison is not verified.", inner) {
        public string Strategy { get; } = strategy;
        public string Stage { get; } = stage;
        public PaceOffers Offers { get; } = offers;
        public long Acknowledged { get; } = acknowledged;
    }
    private sealed class PacedVerificationException : Exception;
}
