using System.Buffers.Binary;
using System.IO.Hashing;
using System.Security.Cryptography;

namespace Wiaoj.Sketches;

/// <summary>Single-threaded, insertion-only, experimental frequency sketch over raw bytes.</summary>
public sealed class CountMinSketch {
    // Bound allocation before creating either backing array: 8 Mi cells == 64 MiB.
    private const int MaximumCells = 8 * 1024 * 1024;
    private const int MaximumDepth = 64;
    private readonly ulong[] _cells;
    private readonly long[] _rowSeeds;

    /// <summary>The number of counters per row.</summary>
    public int Width { get; }
    /// <summary>The number of rows.</summary>
    public int Depth { get; }
    /// <summary>The explicit seed from which row seeds are derived.</summary>
    public long Seed { get; }

    /// <summary>The saturated total weight accepted by this sketch, not its distinct-key count.</summary>
    public ulong TotalCount { get; private set; }

    /// <summary>True once the mathematical total exceeds UInt64.MaxValue; sticky across merges.</summary>
    public bool TotalSaturated { get; private set; }

    /// <summary>Creates a sketch with positive dimensions and an explicit seed.</summary>
    public CountMinSketch(int width, int depth, long seed) {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(depth, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(depth, MaximumDepth);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, MaximumCells / depth);

        Width = width;
        Depth = depth;
        Seed = seed;
        _cells = new ulong[width * depth];
        _rowSeeds = new long[depth];

        // Domain separation: "cms1" || seed_i64_le || row_i32_le.
        // SHA-256 expands the user seed at construction only. Noncryptographic
        // XXH64 hashes each key independently with the corresponding row seed.
        Span<byte> seedInput = stackalloc byte[16];
        "cms1"u8.CopyTo(seedInput);
        BinaryPrimitives.WriteInt64LittleEndian(seedInput[4..], seed);
        Span<byte> digest = stackalloc byte[32];
        for(int row = 0; row < depth; row++) {
            BinaryPrimitives.WriteInt32LittleEndian(seedInput[12..], row);
            SHA256.HashData(seedInput, digest);
            long rowSeed = BinaryPrimitives.ReadInt64LittleEndian(digest);
            // Make distinct seeds an invariant even if a truncated digest collides.
            while(_rowSeeds.AsSpan(0, row).Contains(rowSeed))
                rowSeed = unchecked(rowSeed + 1);
            _rowSeeds[row] = rowSeed;
        }
    }

    /// <summary>Records a nonnegative weight for a byte key.</summary>
    public void Add(ReadOnlySpan<byte> key, ulong count) {
        if(count == 0) return;
        for(int row = 0; row < Depth; row++) {
            int index = CellIndex(row, key);
            _cells[index] = SaturatingAdd(_cells[index], count);
        }
        AddToTotal(count);
    }

    /// <summary>
    /// Returns the minimum of the row counters. A result of UInt64.MaxValue
    /// is capped; this API cannot distinguish larger mathematical values.
    /// </summary>
    public ulong Estimate(ReadOnlySpan<byte> key) {
        ulong estimate = ulong.MaxValue;
        for(int row = 0; row < Depth; row++)
            estimate = Math.Min(estimate, _cells[CellIndex(row, key)]);
        return estimate;
    }

    /// <summary>Merges another compatible sketch, leaving it unchanged. Not idempotent.</summary>
    public void Merge(CountMinSketch other) {
        ArgumentNullException.ThrowIfNull(other);
        if(ReferenceEquals(this, other))
            throw new ArgumentException("A sketch cannot merge itself.", nameof(other));
        if(Width != other.Width || Depth != other.Depth || Seed != other.Seed)
            throw new ArgumentException("Merge requires identical width, depth, and seed.", nameof(other));

        for(int i = 0; i < _cells.Length; i++)
            _cells[i] = SaturatingAdd(_cells[i], other._cells[i]);
        AddToTotal(other.TotalCount);
        TotalSaturated |= other.TotalSaturated;
    }

    private int CellIndex(int row, ReadOnlySpan<byte> key) =>
        row * Width + (int)(XxHash64.HashToUInt64(key, _rowSeeds[row]) % (ulong)Width);

    private void AddToTotal(ulong amount) {
        TotalSaturated |= amount > ulong.MaxValue - TotalCount;
        TotalCount = SaturatingAdd(TotalCount, amount);
    }

    private static ulong SaturatingAdd(ulong left, ulong right) =>
        right > ulong.MaxValue - left ? ulong.MaxValue : left + right;
}
