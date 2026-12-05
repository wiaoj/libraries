using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Wiaoj.Experiments.CountMinSketch;

internal static class Program {
    private const int KeyCount = 1_024;
    private const long Seed = 20261204;
    private static int _checks;

    public static void Main() {
        VerifyConfigurationAndCompatibility();
        VerifySingleItemAndOverflow();
        VerifyRowsAreNotCopies();
        foreach(bool skewed in new[] { false, true })
            VerifyDistribution(skewed);
        ObserveAllocations();
        SpaceSavingVerification.Run();

        Console.WriteLine($"Count-Min Sketch experiment: {_checks} checks passed ({RuntimeInformation.FrameworkDescription}; " +
            $"{RuntimeInformation.OSDescription}; {RuntimeInformation.ProcessArchitecture}).");
    }

    private static void VerifyConfigurationAndCompatibility() {
        Expect<ArgumentOutOfRangeException>(() => new CountMinSketch(0, 1, Seed));
        Expect<ArgumentOutOfRangeException>(() => new CountMinSketch(32, 0, Seed));
        Expect<ArgumentOutOfRangeException>(() => new CountMinSketch(32, 65, Seed));
        Expect<ArgumentOutOfRangeException>(() => new CountMinSketch(int.MaxValue, 64, Seed));
        Expect<ArgumentOutOfRangeException>(() => new CountMinSketch(8 * 1024 * 1024 + 1, 1, Seed));

        CountMinSketch original = new(32, 4, Seed);
        original.Add("key"u8, 8);
        Expect<ArgumentNullException>(() => original.Merge(null!));
        Expect<ArgumentException>(() => original.Merge(original));
        Expect<ArgumentException>(() => original.Merge(new CountMinSketch(64, 4, Seed)));
        Expect<ArgumentException>(() => original.Merge(new CountMinSketch(32, 5, Seed)));
        Expect<ArgumentException>(() => original.Merge(new CountMinSketch(32, 4, Seed + 1)));
        Check(original.TotalCount == 8 && original.Estimate("key"u8) == 8,
            "Rejected merges must not mutate either the affected counters or total.");
    }

    private static void VerifySingleItemAndOverflow() {
        CountMinSketch one = new(32, 4, Seed);
        Check(one.Estimate("key"u8) == 0 && one.TotalCount == 0, "Empty sketch has no mass.");
        one.Add("key"u8, 0);
        Check(one.Estimate("key"u8) == 0 && one.TotalCount == 0, "Zero count is a no-op.");
        one.Add(ReadOnlySpan<byte>.Empty, 7);
        Check(one.Estimate(ReadOnlySpan<byte>.Empty) == 7, "Empty bytes are valid keys.");
        one.Add("key"u8, 11);
        Check(one.Estimate("key"u8) >= 11 && one.Estimate("key"u8) <= 18, "Normal bounded estimate.");

        CountMinSketch narrow = new(1, 2, Seed);
        narrow.Add("dog"u8, 4);
        narrow.Add("cat"u8, 5);
        Check(narrow.Estimate("unknown"u8) == 9, "Forced collision overestimates but is not presence.");

        CountMinSketch full = new(1, 2, Seed);
        CountMinSketch tail = new(1, 2, Seed);
        full.Add("a"u8, ulong.MaxValue - 1);
        tail.Add("b"u8, 1);
        full.Merge(tail);
        Check(full.TotalCount == ulong.MaxValue && !full.TotalSaturated,
            "An exact maximum is representable without overflow.");
        full.Add("a"u8, 1);
        Check(full.TotalCount == ulong.MaxValue && full.TotalSaturated && full.Estimate("a"u8) == ulong.MaxValue,
            "Overflow clamps totals and cells and never wraps.");
        Check(tail.TotalCount == 1 && !tail.TotalSaturated && tail.Estimate("b"u8) == 1,
            "Merge never mutates its source.");

        CountMinSketch empty = new(1, 2, Seed);
        empty.Merge(full);
        Check(empty.TotalSaturated && empty.TotalCount == ulong.MaxValue && empty.Estimate("z"u8) == ulong.MaxValue,
            "A source's lost precision remains visible after merge.");
        CountMinSketch previous = new(1, 2, Seed);
        previous.Add("a"u8, ulong.MaxValue - 2);
        CountMinSketch later = new(1, 2, Seed);
        later.Add("a"u8, 9);
        previous.Merge(later);
        Check(previous.TotalSaturated && previous.Estimate("a"u8) == ulong.MaxValue,
            "Overflow triggered during merge is saturated as well.");
    }

    private static void VerifyRowsAreNotCopies() {
        CountMinSketch one = new(8, 1, Seed);
        CountMinSketch many = new(8, 5, Seed);
        one.Add("one known key"u8, 1);
        many.Add("one known key"u8, 1);
        Span<byte> candidate = stackalloc byte[4];
        bool found = false;
        for(int key = 0; key < 256; key++) {
            BinaryPrimitives.WriteInt32LittleEndian(candidate, key);
            if(one.Estimate(candidate) == 1 && many.Estimate(candidate) == 0) {
                found = true;
                break;
            }
        }
        Check(found, "A first-row collision must not be copied into every row for this corpus.");
    }

    private static void VerifyDistribution(bool skewed) {
        const int depth = 5;
        const int absent = 128;
        int[] widths = [64, 256, 1024];
        ulong[,] errors = new ulong[widths.Length, KeyCount + absent];
        ulong[] exact = new ulong[KeyCount + absent];

        for(int widthIndex = 0; widthIndex < widths.Length; widthIndex++) {
            int width = widths[widthIndex];
            CountMinSketch full = new(width, depth, Seed);
            CountMinSketch part1 = new(width, depth, Seed);
            CountMinSketch part2 = new(width, depth, Seed);
            CountMinSketch part3 = new(width, depth, Seed);
            CountMinSketch[] parts = [part1, part2, part3];
            Span<byte> bytes = new byte[4];

            // Same byte inputs and weights for every sketch. Odd multiplier walks all
            // 1,024 keys before it repeats, so rounds interleave—not dogpile a single key.
            ulong total = 0;
            for(int n = 0; n < KeyCount * 7; n++) {
                int key = (n * 757) % KeyCount;
                ulong weight = skewed ? (ulong)(4096 / (key + 1)) : 1UL;
                BinaryPrimitives.WriteInt32LittleEndian(bytes, key);
                full.Add(bytes, weight);
                parts[n % 3].Add(bytes, weight);
                total += weight;
                if(widthIndex == 0) exact[key] += weight;
            }

            ulong sourceTotal = part2.TotalCount;
            part1.Merge(part2);
            part1.Merge(part3);
            Check(part1.TotalCount == total && full.TotalCount == total && !part1.TotalSaturated,
                "Weighted shard totals agree with single ingestion.");
            Check(part2.TotalCount == sourceTotal, "The source shard stays unchanged.");

            for(int key = 0; key < KeyCount + absent; key++) {
                BinaryPrimitives.WriteInt32LittleEndian(bytes, key);
                ulong direct = full.Estimate(bytes);
                Check(direct == part1.Estimate(bytes), "Compatible merge must match single ingestion.");
                Check(direct >= exact[key] && direct <= total, "Insertion-only estimate bounds before saturation.");
                errors[widthIndex, key] = direct - exact[key];
                if(widthIndex > 0)
                    Check(errors[widthIndex, key] <= errors[widthIndex - 1, key],
                        "For these nested widths a refined modulo bucket cannot add collisions.");
            }

            ulong[] observed = Enumerable.Range(0, KeyCount + absent).Select(key => errors[widthIndex, key]).ToArray();
            Array.Sort(observed);
            Console.WriteLine($"empirical: {(skewed ? "skewed" : "uniform")}; width={width}; depth={depth}; total={total}; " +
                $"queries={observed.Length}; p50={Percentile(observed, 50)}; " +
                $"p95={Percentile(observed, 95)}; max={observed[^1]}");
        }
    }

    private static ulong Percentile(ulong[] values, int percentile) =>
        values[(values.Length * percentile + 99) / 100 - 1];

    private static void ObserveAllocations() {
        CountMinSketch sketch = new(128, 5, Seed);
        const int warmup = 1 << 17;
        const int iterations = 1 << 18;
        _ = AddLoop(sketch, warmup);
        _ = EstimateLoop(sketch, warmup);
        long before = GC.GetAllocatedBytesForCurrentThread();
        ulong total = AddLoop(sketch, iterations);
        long added = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        ulong sink = EstimateLoop(sketch, iterations);
        long estimated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(total == warmup + iterations && sink > 0, "Measurement exercised both hot paths.");
        Console.WriteLine($"managed same-thread bytes (not GC collections; warmup excluded): " +
            $"Add={added}, Estimate={estimated}, iterations per path={iterations}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong AddLoop(CountMinSketch sketch, int iterations) {
        for(int i = 0; i < iterations; i++) sketch.Add("allocation-fixture"u8, 1);
        return sketch.TotalCount;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong EstimateLoop(CountMinSketch sketch, int iterations) {
        ulong sum = 0;
        for(int i = 0; i < iterations; i++) sum += sketch.Estimate("allocation-fixture"u8);
        return sum;
    }

    private static void Expect<T>(Action act) where T : Exception {
        try { act(); }
        catch(T) { _checks++; return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Check(bool condition, string context) {
        if(!condition) throw new InvalidOperationException(context);
        _checks++;
    }
}
