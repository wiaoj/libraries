using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IO;
using System;
using Wiaoj.BloomFilter;
using Wiaoj.BloomFilter.Engine;

namespace Wiaoj.Benchmarks.BloomFilter;

[MemoryDiagnoser]
[HtmlExporter]
[Config(typeof(IntrinsicsConfig))]
public class FilterPerformanceBenchmark {
    private InMemoryBloomFilter _addFilter = null!;
    private InMemoryBloomFilter _containsFilter = null!;
    private byte[][] _testData = null!;

    [Params(100_000)]
    public int Count;

    [GlobalSetup]
    public void Setup() {
        var factory = new BloomFilterConfigurationFactory();
        var config = factory.Create(FilterName.Parse("bench"), Count, 0.01);
        var context = new BloomFilterContext(
            null, new RecyclableMemoryStreamManager(), NullLogger.Instance,
            new BloomFilterOptions(), TimeProvider.System, factory);
        this._addFilter = new InMemoryBloomFilter(config, context);
        this._containsFilter = new InMemoryBloomFilter(config, context);

        var random = new Random(42);
        this._testData = new byte[Count][];
        for(int i = 0; i < this._testData.Length; i++) {
            byte[] key = new byte[16];
            random.NextBytes(key);
            this._testData[i] = key;
            this._containsFilter.Add(key);
        }
    }

    [Benchmark]
    public void Add() {
        foreach(byte[] key in this._testData)
            this._addFilter.Add(key);
    }

    [Benchmark]
    public void ContainsHit() {
        foreach(byte[] key in this._testData)
            this._containsFilter.Contains(key);
    }

    [GlobalCleanup]
    public void Cleanup() {
        this._addFilter.Dispose();
        this._containsFilter.Dispose();
    }

    public sealed class IntrinsicsConfig : ManualConfig {
        public IntrinsicsConfig() {
            AddJob(Job.Default.WithId("Default"));
            // Process-wide switch; this compares more than Bloom's own vector paths.
            AddJob(Job.Default.WithEnvironmentVariable("DOTNET_EnableHWIntrinsic", "0").WithId("NoHwIntrinsics"));
        }
    }
}
