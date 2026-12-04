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
        if(values.Count != this.BatchSize || values[this._names[0]].Value != 1 ||
            values[this._names[^1]].Value != this.BatchSize) {
            throw new InvalidOperationException("Batch setup did not read the seeded values.");
        }
    }

    [Benchmark]
    public ValueTask<CounterValueCollection> GetValues() => this._service.GetValuesAsync(this._names, CancellationToken.None);

    [GlobalCleanup]
    public void Cleanup() => this._provider.Dispose();
}
