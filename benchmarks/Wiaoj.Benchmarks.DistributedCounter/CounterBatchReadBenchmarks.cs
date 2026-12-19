using System;
using System.Threading;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using Wiaoj.DistributedCounter;
using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Benchmarks.DistributedCounter;

[MemoryDiagnoser]
public class CounterBatchReadBenchmarks {
    private const string KeyPrefix = "bench:read:";
    private ServiceProvider _provider = null!;
    private IDistributedCounterService _service = null!;
    private string[] _names = null!;

    [Params(1, 16, 128)]
    public int BatchSize { get; set; }

    [GlobalSetup]
    public void Setup() {
        IServiceCollection services = new ServiceCollection();
        services.AddDistributedCounter(builder => {
            builder.Configure(options => options.GlobalKeyPrefix = KeyPrefix);
            builder.UseInMemory();
        });
        this._provider = services.BuildServiceProvider();
        this._service = this._provider.GetRequiredService<IDistributedCounterService>();
        ICounterStorage storage = this._provider.GetRequiredService<ICounterStorage>();
        this._names = new string[this.BatchSize];
        for(int index = 0; index < this._names.Length; index++) {
            this._names[index] = $"counter-{index:D3}";
            storage.SetAsync(new CounterKey(KeyPrefix + this._names[index]), new CounterValue(index + 1),
                CounterExpiry.Infinite, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        }

        // Check the real service path and warm the pool outside measurement.
        CounterValueCollection values = this.GetValues().AsTask().GetAwaiter().GetResult();
        if(values.Count != this.BatchSize) {
            throw new InvalidOperationException($"Batch setup expected {this.BatchSize} values, got {values.Count}.");
        }

        for(int index = 0; index < this._names.Length; index++) {
            string name = this._names[index];
            long actual = values[name].Value;
            if(actual != index + 1) {
                throw new InvalidOperationException($"Batch setup expected {index + 1} for {name}, got {actual}.");
            }
        }
    }

    [Benchmark]
    public ValueTask<CounterValueCollection> GetValues() => this._service.GetValuesAsync(this._names, CancellationToken.None);

    internal ValueTask<CounterAggregate> AggregateValues() => this._service.GetAggregateAsync(this._names, CancellationToken.None);

    [GlobalCleanup]
    public void Cleanup() => this._provider.Dispose();
}

[MemoryDiagnoser]
public class CounterAggregateComparisonBenchmarks {
    private readonly CounterBatchReadBenchmarks _batch = new();

    [Params(1, 16, 128)]
    public int BatchSize { get; set; }

    [GlobalSetup]
    public void Setup() {
        this._batch.BatchSize = this.BatchSize;
        this._batch.Setup();
        CounterAggregate aggregate = this._batch.AggregateValues().AsTask().GetAwaiter().GetResult();
        long expectedSum = (long)this.BatchSize * (this.BatchSize + 1) / 2;
        if(aggregate != new CounterAggregate(this.BatchSize, expectedSum, 1, this.BatchSize)) {
            throw new InvalidOperationException($"Aggregate benchmark setup produced {aggregate}.");
        }
    }

    [Benchmark(Baseline = true)]
    public ValueTask<CounterValueCollection> GetValues() => this._batch.GetValues();

    [Benchmark]
    public ValueTask<CounterAggregate> GetAggregate() => this._batch.AggregateValues();

    [GlobalCleanup]
    public void Cleanup() => this._batch.Cleanup();
}
