using System;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;
using Wiaoj.DistributedCounter;

namespace Wiaoj.Benchmarks.DistributedCounter;

[MemoryDiagnoser]
public class CounterKeyLookupBenchmarks {
    private const string Prefix = "counter:";
    private readonly Dictionary<string, long> _strings = new(StringComparer.Ordinal);
    private readonly Dictionary<CounterKey, long> _keys = new(CounterKey.OrdinalComparer);
    private string _materialized = null!;
    private string _input = null!;

    [Params(1_024)]
    public int KeyCount { get; set; }

    [GlobalSetup]
    public void Setup() {
        this._strings.Clear();
        this._keys.Clear();
        for(int index = 0; index < this.KeyCount; index++) {
            string key = $"{Prefix}{index:D5}";
            this._strings.Add(key, index);
            this._keys.Add(new CounterKey(key), index);
        }

        int selected = this.KeyCount / 2;
        this._materialized = $"{Prefix}{selected:D5}";
        this._input = "[" + this._materialized + "]";

        if(this.StringFromSpan() != selected || this.ExistingString() != selected ||
            this.StringAlternateFromSpan() != selected || this.CounterKeyFromSpan() != selected) {
            throw new InvalidOperationException("Lookup paths must return the same value.");
        }
    }

    [Benchmark(Baseline = true)]
    public long StringFromSpan() => this._strings[new string(this.Input)];

    [Benchmark]
    public long ExistingString() => this._strings[this._materialized];

    [Benchmark]
    public long StringAlternateFromSpan() => this._strings.GetAlternateLookup<ReadOnlySpan<char>>()[this.Input];

    [Benchmark]
    public long CounterKeyFromSpan() => this._keys.GetAlternateLookup<ReadOnlySpan<char>>()[this.Input];

    private ReadOnlySpan<char> Input => this._input.AsSpan(1, this._input.Length - 2);
}
