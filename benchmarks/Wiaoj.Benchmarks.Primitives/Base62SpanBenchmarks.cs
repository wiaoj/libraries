using System;
using System.Text;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Wiaoj.Primitives;

namespace Wiaoj.Benchmarks.Primitives;

[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class Base62SpanBenchmarks {
    private byte[] _input = [];
    private byte[] _encoded = [];
    private byte[] _writeBuffer = [];
    private byte[] _readBuffer = [];
    private Base62String _value;

    [Params(16, 24, 32, 64, 1024)]
    public int Length { get; set; }

    [Params(false, true)]
    public bool LeadingZeros { get; set; }

    [GlobalSetup]
    public void Setup() {
        _input = new byte[Length];
        new Random(282).NextBytes(_input);
        if(LeadingZeros) {
            _input.AsSpan(0, Length / 2).Clear();
        }

        _value = Base62String.FromBytes(_input);
        _encoded = Encoding.ASCII.GetBytes(_value.Value);
        _writeBuffer = new byte[Base62String.GetEncodedLength(Length)];
        _readBuffer = new byte[Base62String.GetMaxDecodedLength(_encoded.Length)];

        int encodedLength = EncodeIntoUtf8();
        int decodedLength = DecodeFromUtf8();
        if(!_encoded.AsSpan().SequenceEqual(_writeBuffer.AsSpan(0, encodedLength)) ||
           !_value.ToBytes().AsSpan().SequenceEqual(_readBuffer.AsSpan(0, decodedLength))) {
            throw new InvalidOperationException("Base62 benchmark inputs do not round-trip equivalently.");
        }
    }

    [Benchmark(Baseline = true), BenchmarkCategory("Encode")]
    public Base62String EncodeOwned() => Base62String.FromBytes(_input);

    [Benchmark, BenchmarkCategory("Encode")]
    public int EncodeIntoUtf8() => Base62String.TryEncode(_input, _writeBuffer, out int written)
        ? written : throw new InvalidOperationException("Base62 encoding failed.");

    [Benchmark(Baseline = true), BenchmarkCategory("Decode")]
    public byte[] DecodeOwned() => _value.ToBytes();

    [Benchmark, BenchmarkCategory("Decode")]
    public int DecodeFromUtf8() => Base62String.TryDecode(_encoded, _readBuffer, out int written)
        ? written : throw new InvalidOperationException("Base62 decoding failed.");
}
