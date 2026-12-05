using System;
using System.Text;
using BenchmarkDotNet.Attributes;
using Wiaoj.DistributedCounter;

namespace Wiaoj.Benchmarks.DistributedCounter;

/// <summary>Measures already constructed values written into equivalent caller-owned buffers.</summary>
[MemoryDiagnoser]
public class CounterKeyFormattingBenchmarks {
    private string _text = null!;
    private CounterKey _key;
    private char[] _characters = null!;
    private byte[] _utf8 = null!;

    [Params("counter:catalog:12345", "counter:İstanbul:注文:🧪")]
    public string Input { get; set; } = null!;

    [GlobalSetup]
    public void Setup() {
        this._text = this.Input;
        this._key = new CounterKey(this._text);
        byte[] expectedUtf8 = Encoding.UTF8.GetBytes(this._text);
        this._characters = new char[this._text.Length];
        this._utf8 = new byte[expectedUtf8.Length];

        if(this.StringToUtf16() != this._text.Length || !this._characters.AsSpan().SequenceEqual(this._text.AsSpan())) {
            throw new InvalidOperationException("The UTF-16 baseline did not write the expected characters.");
        }

        // Clear between comparisons so a path cannot pass by leaving its predecessor's output untouched.
        this._characters.AsSpan().Clear();
        if(this.CounterKeyToUtf16() != this._text.Length || !this._characters.AsSpan().SequenceEqual(this._text.AsSpan())) {
            throw new InvalidOperationException("CounterKey UTF-16 formatting did not write the expected characters.");
        }

        if(this.StringToUtf8() != expectedUtf8.Length || !this._utf8.AsSpan().SequenceEqual(expectedUtf8)) {
            throw new InvalidOperationException("The UTF-8 baseline did not write the expected bytes.");
        }

        this._utf8.AsSpan().Clear();
        if(this.CounterKeyToUtf8() != expectedUtf8.Length || !this._utf8.AsSpan().SequenceEqual(expectedUtf8)) {
            throw new InvalidOperationException("CounterKey UTF-8 formatting did not write the expected bytes.");
        }
    }

    [Benchmark]
    [BenchmarkCategory("UTF-16")]
    public int StringToUtf16() {
        this._text.AsSpan().CopyTo(this._characters);
        return this._text.Length;
    }

    [Benchmark]
    [BenchmarkCategory("UTF-16")]
    public int CounterKeyToUtf16() => this._key.TryFormat(this._characters, out int written)
        ? written
        : throw new InvalidOperationException("CounterKey did not fit the UTF-16 destination.");

    [Benchmark]
    [BenchmarkCategory("UTF-8")]
    public int StringToUtf8() => Encoding.UTF8.GetBytes(this._text.AsSpan(), this._utf8);

    [Benchmark]
    [BenchmarkCategory("UTF-8")]
    public int CounterKeyToUtf8() => this._key.TryFormat(this._utf8, out int written)
        ? written
        : throw new InvalidOperationException("CounterKey did not fit the UTF-8 destination.");
}
