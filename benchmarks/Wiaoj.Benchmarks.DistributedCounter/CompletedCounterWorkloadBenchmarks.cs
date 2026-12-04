using System;
using System.Threading;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using Wiaoj.DistributedCounter;
using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Benchmarks.DistributedCounter;

[MemoryDiagnoser]
public class CompletedCounterWorkloadBenchmarks {
    public const int IncrementsPerBatch = 4_096;

    private ServiceProvider _provider = null!;
    private IDistributedCounterService _service = null!;
    private ICounterStorage _storage = null!;
    private IDistributedCounter _immediate = null!;
    private IDistributedCounter _buffered = null!;
    private long _immediateExpected;
    private long _bufferedExpected;

    [Params(1, 4, 16)]
    public int Workers { get; set; }

    [GlobalSetup]
    public void Setup() {
        IServiceCollection services = new ServiceCollection();
        services.AddDistributedCounter(builder => {
            builder.UseInMemory();
            builder.AddImmediateCounter<ImmediateTag>();
            builder.AddBufferedCounter<BufferedTag>();
        });
        this._provider = services.BuildServiceProvider();
        this._storage = this._provider.GetRequiredService<ICounterStorage>();
        this._service = this._provider.GetRequiredService<IDistributedCounterService>();
        this._immediate = this._provider.GetRequiredService<IDistributedCounter<ImmediateTag>>().ForKey("hot");
        this._buffered = this._provider.GetRequiredService<IDistributedCounter<BufferedTag>>().ForKey("hot");
        this._immediateExpected = 0;
        this._bufferedExpected = 0;
    }

    [Benchmark(Baseline = true, OperationsPerInvoke = IncrementsPerBatch)]
    public async Task<long> Immediate() {
        this._immediateExpected += IncrementsPerBatch;
        return await this.CompleteAsync(this._immediate, this._immediateExpected);
    }

    [Benchmark(OperationsPerInvoke = IncrementsPerBatch)]
    public async Task<long> BufferedAndFlushed() {
        this._bufferedExpected += IncrementsPerBatch;
        return await this.CompleteAsync(this._buffered, this._bufferedExpected);
    }

    private async Task<long> CompleteAsync(IDistributedCounter counter, long expected) {
        int operationsPerWorker = IncrementsPerBatch / this.Workers;
        Task[] writers = new Task[this.Workers];
        for(int worker = 0; worker < writers.Length; worker++) {
            writers[worker] = Task.Run(async () => {
                for(int operation = 0; operation < operationsPerWorker; operation++) {
                    await counter.IncrementAsync(1, CounterExpiry.Infinite, CancellationToken.None);
                }
            });
        }
        await Task.WhenAll(writers);

        // The buffered path is measured through completion, not just enqueue. Both
        // paths include the same independent storage read and exact accounting check.
        if(counter.Strategy == CounterStrategy.Buffered) await this._service.FlushAllAsync(CancellationToken.None);
        long committed = (await this._storage.GetAsync(counter.Key, CancellationToken.None)).Value;
        if(committed != expected) {
            throw new InvalidOperationException($"Expected {expected} committed increments, found {committed}.");
        }
        return committed;
    }

    [GlobalCleanup]
    public void Cleanup() => this._provider.Dispose();

    private sealed class ImmediateTag;
    private sealed class BufferedTag;
}
