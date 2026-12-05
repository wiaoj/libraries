using System.IO.Hashing;
using System.Numerics;

namespace Wiaoj.Sketches;

/// <summary>A dense, single-writer sketch that estimates distinct byte keys.</summary>
public sealed class HyperLogLog {
    internal const int MinimumPrecision = 4;
    internal const int MaximumPrecision = 18;
    internal const int DefaultPrecision = 12;
    private readonly byte[] _registers;
    private readonly int _precision;
    private readonly long _seed;

    /// <summary>Creates a sketch with precision 4 through 18 and an explicit XXH64 seed.</summary>
    public HyperLogLog(int precision, long seed) {
        ArgumentOutOfRangeException.ThrowIfLessThan(precision, MinimumPrecision);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(precision, MaximumPrecision);
        this._precision = precision;
        this._seed = seed;
        this._registers = new byte[1 << precision];
    }

    /// <summary>Observes a byte key, including an empty key. Repeating a key leaves the estimate unchanged.</summary>
    public void Add(ReadOnlySpan<byte> value) {
        ulong hash = XxHash64.HashToUInt64(value, this._seed);
        (int index, byte rank) = LocateRegister(hash, this._precision);
        this._registers[index] = Math.Max(this._registers[index], rank);
    }

    // The prefix selects the register; only the remaining bits determine the rank.
    internal static (int Index, byte Rank) LocateRegister(ulong hash, int precision) {
        int index = (int)(hash >> (64 - precision));
        int suffixZeros = BitOperations.LeadingZeroCount(hash << precision);
        return (index, (byte)Math.Min(suffixZeros + 1, 65 - precision));
    }

    /// <summary>Estimates distinct keys. Returns zero until an observation is added.</summary>
    public double Estimate() {
        int registerCount = this._registers.Length;
        int emptyCount = 0;
        double reciprocalSum = 0;
        foreach(byte rank in this._registers) {
            if(rank == 0) {
                emptyCount++;
            }

            reciprocalSum += Math.ScaleB(1, -rank);
        }

        double alpha = registerCount switch {
            16 => 0.673,
            32 => 0.697,
            64 => 0.709,
            _ => 0.7213 / (1 + 1.079 / registerCount)
        };
        double estimate = alpha * registerCount * registerCount / reciprocalSum;
        if(emptyCount > 0 && estimate <= 2.5 * registerCount) {
            return registerCount * Math.Log((double)registerCount / emptyCount);
        }

        return estimate;
    }

    /// <summary>Unions observations from a sketch with identical precision and seed without modifying it.</summary>
    public void Merge(HyperLogLog other) {
        ArgumentNullException.ThrowIfNull(other);
        if(this._precision != other._precision || this._seed != other._seed) {
            throw new ArgumentException("Sketch precision and hash seed must match.", nameof(other));
        }

        for(int i = 0; i < this._registers.Length; i++) {
            this._registers[i] = Math.Max(this._registers[i], other._registers[i]);
        }
    }

    /// <summary>Resets the sketch for reuse.</summary>
    public void Clear() => Array.Clear(this._registers);

    // Compare exact state without exposing mutable registers or promising their representation.
    internal bool HasSameRegisters(HyperLogLog other) =>
        this._registers.AsSpan().SequenceEqual(other._registers);
}
