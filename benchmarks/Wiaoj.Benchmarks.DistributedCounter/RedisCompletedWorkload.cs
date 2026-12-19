using Wiaoj.DistributedCounter.StackExchangeRedis;
#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Wiaoj.DistributedCounter;

namespace Wiaoj.Benchmarks.DistributedCounter;

internal static partial class RedisCompletedWorkload {
    private const int Buckets = 10_001; // 0.1 ms buckets to 1 second, then an overflow bucket.
    private const long BucketTicks = TimeSpan.TicksPerMillisecond / 10;

    public static async Task<int> RunAsync(string[] args) {
        if(args.Length != 4 || !IPEndPoint.TryParse(args[0], out IPEndPoint? endpoint) ||
            !IPAddress.IsLoopback(endpoint.Address) || endpoint.Port == 0 ||
            !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) ||
            seconds is < 1 or > 60 ||
            !TryParseMatrix(args[2], 16, out int[] workers) ||
            !TryParseMatrix(args[3], 256, out int[] batchSizes)) {
            Console.Error.WriteLine("Usage: --redis-workload <literal-loopback-ip:port> <seconds:1..60> <workers:1..16,...> <batch:1..256,...>");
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
                type = "environment",
                runtime = RuntimeInformation.FrameworkDescription,
                os = RuntimeInformation.OSDescription,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                processor_count = Environment.ProcessorCount,
                server_gc = GCSettings.IsServerGC,
                redis = redis.Version.ToString(),
                planned_seconds = seconds,
                worker_options = workers,
                batch_options = batchSizes
            });

            int order = 0;
            foreach(int workerCount in workers) {
                foreach(int batchSize in batchSizes) {
                    // Alternate scenario order rather than always measuring one strategy first.
                    bool bufferedFirst = (order++ & 1) == 1;
                    await MeasureAsync(connection, bufferedFirst, workerCount, batchSize, seconds, stop.Token);
                    await MeasureAsync(connection, !bufferedFirst, workerCount, batchSize, seconds, stop.Token);
                }
            }
            return 0;
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) {
            return 130;
        }
        finally { Console.CancelKeyPress -= OnCancel; }
    }

    private static ConfigurationOptions LoopbackSettings(IPEndPoint endpoint) {
        ConfigurationOptions settings = new() {
            AbortOnConnectFail = true,
            BacklogPolicy = BacklogPolicy.FailFast,
            ConnectTimeout = 5_000,
            AsyncTimeout = 5_000,
            BeforeSocketConnect = (target, _, _) => {
                if(!endpoint.Equals(target)) throw new InvalidOperationException("Redis must not connect beyond the configured loopback endpoint.");
            }
        };
        settings.EndPoints.Add(endpoint);
        return settings;
    }

    private static IServer ValidateStandalone(IConnectionMultiplexer connection, IPEndPoint endpoint) {
        IServer redis = connection.GetServer(endpoint);
        if(redis.ServerType != ServerType.Standalone || redis.IsReplica) {
            throw new InvalidOperationException("Use a dedicated standalone writable loopback Redis instance.");
        }
        return redis;
    }

    private static async Task MeasureAsync(IConnectionMultiplexer connection, bool buffered, int workerCount,
        int batchSize, int seconds, CancellationToken cancellationToken) {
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
        IDistributedCounter counter = buffered
            ? provider.GetRequiredService<IDistributedCounter<BufferedTag>>().ForKey(name)
            : provider.GetRequiredService<IDistributedCounter<ImmediateTag>>().ForKey(name);

        try {
            // Prime the real code path, then clear the unique key before timing.
            await WriteBatchAsync(counter, counters, buffered, batchSize, cancellationToken);
            if((await storage.GetAsync(counter.Key, cancellationToken)).Value != batchSize) {
                throw new InvalidOperationException("Warm-up did not commit the expected amount to Redis.");
            }
            await counter.ResetAsync(cancellationToken);

            TimeSpan duration = TimeSpan.FromSeconds(seconds);
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(duration + TimeSpan.FromSeconds(15));
            CancellationToken ct = deadline.Token;
            long[][] histograms = Enumerable.Range(0, workerCount).Select(static _ => new long[Buckets]).ToArray();
            TaskCompletionSource<long> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

            async Task<(long Batches, long MaxTicks)> WorkerAsync(long[] histogram) {
                long start = await gate.Task.WaitAsync(ct);
                long batches = 0;
                long maxTicks = 0;
                while(Stopwatch.GetElapsedTime(start) < duration) {
                    ct.ThrowIfCancellationRequested();
                    long before = Stopwatch.GetTimestamp();
                    await WriteBatchAsync(counter, counters, buffered, batchSize, ct);
                    long ticks = Stopwatch.GetElapsedTime(before).Ticks;
                    int bucket = (int)Math.Min(ticks / BucketTicks, Buckets - 1);
                    histogram[bucket]++;
                    maxTicks = Math.Max(maxTicks, ticks);
                    batches++;
                }
                return (batches, maxTicks);
            }

            Task<(long Batches, long MaxTicks)>[] tasks = histograms.Select(WorkerAsync).ToArray();
            long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            long began = Stopwatch.GetTimestamp();
            gate.SetResult(began);
            (long Batches, long MaxTicks)[] completed = await Task.WhenAll(tasks);
            if(buffered) await counters.FlushAllAsync(ct);
            TimeSpan elapsed = Stopwatch.GetElapsedTime(began);
            long allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;

            long batches = completed.Sum(static result => result.Batches);
            long acknowledged = checked(batches * batchSize);
            long persisted = (await storage.GetAsync(counter.Key, ct)).Value;
            if(acknowledged == 0 || acknowledged != persisted) {
                throw new InvalidOperationException($"Expected {acknowledged} acknowledged increments; Redis has {persisted}.");
            }

            long[] histogram = new long[Buckets];
            foreach(long[] item in histograms) {
                for(int index = 0; index < histogram.Length; index++) histogram[index] += item[index];
            }
            Write(new {
                type = "result",
                strategy = buffered ? "buffered-and-flushed" : "immediate",
                workers = workerCount,
                batch_size = batchSize,
                acknowledged_batches = batches,
                acknowledged_increments = acknowledged,
                redis_increments = persisted,
                elapsed_seconds_including_final_drain = elapsed.TotalSeconds,
                acknowledged_increments_per_second = acknowledged / elapsed.TotalSeconds,
                batch_ack_latency_ms = new {
                    p50_upper = PercentileUpperBound(histogram, batches, 0.50),
                    p95_upper = PercentileUpperBound(histogram, batches, 0.95),
                    p99_upper = PercentileUpperBound(histogram, batches, 0.99),
                    max = TimeSpan.FromTicks(completed.Max(static result => result.MaxTicks)).TotalMilliseconds,
                    overflow_batches = histogram[^1]
                },
                process_allocated_bytes = allocated,
                process_allocated_bytes_per_acknowledged_increment = (double)allocated / acknowledged
            });
        }
        finally {
            using CancellationTokenSource cleanup = new(TimeSpan.FromSeconds(5));
            await storage.DeleteAsync(counter.Key, cleanup.Token).AsTask().WaitAsync(cleanup.Token);
        }
    }

    private static double? PercentileUpperBound(long[] buckets, long count, double fraction) {
        long target = (long)Math.Ceiling(count * fraction);
        long seen = 0;
        for(int index = 0; index < buckets.Length - 1; index++) {
            seen += buckets[index];
            if(seen >= target) return (index + 1) * BucketTicks / (double)TimeSpan.TicksPerMillisecond;
        }
        return null; // At least one requested percentile exceeded 1 second.
    }

    private static async Task WriteBatchAsync(IDistributedCounter counter, IDistributedCounterService counters,
        bool buffered, int size, CancellationToken cancellationToken) {
        for(int operation = 0; operation < size; operation++) {
            await counter.IncrementAsync(1, CounterExpiry.Infinite, cancellationToken);
        }
        if(buffered) await counters.FlushAllAsync(cancellationToken);
    }

    private static bool TryParseMatrix(string input, int maximum, out int[] result) {
        result = [];
        string[] parts = input.Split(',');
        if(parts.Length is < 1 or > 4) return false;
        List<int> values = new(parts.Length);
        foreach(string part in parts) {
            if(!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ||
                number < 1 || number > maximum || values.Contains(number)) return false;
            values.Add(number);
        }
        result = [.. values];
        return true;
    }

    private static void Write<T>(T record) => Console.WriteLine("redis-workload " + JsonSerializer.Serialize(record));

    private sealed class ImmediateTag;
    private sealed class BufferedTag;
}
