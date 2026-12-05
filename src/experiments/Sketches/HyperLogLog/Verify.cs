using System.Buffers.Binary;
using Wiaoj.Experiments.Cardinality;

int checks = 0;
// Golden bit layouts, independent of the XXH64 input wrapper. The two high-bit patterns
// with suffix 1 deliberately select different registers but must give the same rank.
Check(HyperLogLog.LocateRegister(0x0000_0000_0000_0000UL, 4) == (0, 61), "zero hash: bounded maximum rank");
Check(HyperLogLog.LocateRegister(0xF000_0000_0000_0000UL, 4) == (15, 61), "maximum index: zero suffix");
Check(HyperLogLog.LocateRegister(0x0000_0000_0000_0001UL, 4) == (0, 60), "last suffix bit is one");
Check(HyperLogLog.LocateRegister(0xF000_0000_0000_0001UL, 4) == (15, 60), "index bits do not affect rank");
Check(HyperLogLog.LocateRegister(0x0800_0000_0000_0000UL, 4) == (0, 1), "first suffix bit is one");
Check(HyperLogLog.LocateRegister(0x0400_0000_0000_0000UL, 4) == (0, 2), "second suffix bit is one");
Check(HyperLogLog.LocateRegister(0xFFFF_C000_0000_0000UL, 18) == (262_143, 47), "maximum precision and index");
Check(HyperLogLog.LocateRegister(0xFFFF_E000_0000_0000UL, 18) == (262_143, 1), "max precision: first suffix bit is one");

foreach(int precision in new[] { HyperLogLog.MinimumPrecision, HyperLogLog.DefaultPrecision, HyperLogLog.MaximumPrecision }) {
    HyperLogLog empty = new(precision, 0);
    Check(empty.Estimate() == 0, $"empty p={precision}");
    empty.Add([]);
    double once = empty.Estimate();
    for(int i = 0; i < 1000; i++) {
        empty.Add([]);
    }
    Check(once > 0 && empty.Estimate() == once, $"empty byte value is one stable key p={precision}");
    empty.Clear();
    Check(empty.Estimate() == 0, $"clear p={precision}");
    AddRange(empty, 12, 13);
    HyperLogLog clean = new(precision, 0);
    AddRange(clean, 12, 13);
    Check(empty.HasSameRegisters(clean), $"cleared sketch can be reused p={precision}");
}

Reject<ArgumentOutOfRangeException>(() => new HyperLogLog(HyperLogLog.MinimumPrecision - 1, 0));
Reject<ArgumentOutOfRangeException>(() => new HyperLogLog(HyperLogLog.MaximumPrecision + 1, 0));

foreach(long seed in new long[] { 0, 17, -190123 }) {
    foreach(int distinct in new[] { 5, 100, 1000, 10_000, 250_000 }) {
        HyperLogLog estimator = new(HyperLogLog.DefaultPrecision, seed);
        AddRange(estimator, 0, distinct);
        double estimate = estimator.Estimate();
        double tolerance = distinct <= 100 ? 2.0 : distinct * 0.08;
        Check(Math.Abs(estimate - distinct) <= tolerance, $"seed={seed}, expected={distinct}, estimate={estimate:F2}");
        AddRange(estimator, 0, distinct);
        Check(estimator.Estimate() == estimate, $"duplicates seed={seed}, distinct={distinct}");
    }

    HyperLogLog all = new(HyperLogLog.DefaultPrecision, seed);
    HyperLogLog left = new(HyperLogLog.DefaultPrecision, seed);
    HyperLogLog right = new(HyperLogLog.DefaultPrecision, seed);
    AddRange(all, 0, 70_000);
    AddRange(left, 0, 45_000);
    AddRange(right, 25_000, 70_000);
    left.Merge(right);
    Check(left.HasSameRegisters(all) && left.Estimate() == all.Estimate(), $"merge equals overlapping union seed={seed}");
    HyperLogLog originalLeft = new(HyperLogLog.DefaultPrecision, seed);
    AddRange(originalLeft, 0, 45_000);
    HyperLogLog originalRight = new(HyperLogLog.DefaultPrecision, seed);
    AddRange(originalRight, 25_000, 70_000);
    Check(right.HasSameRegisters(originalRight), $"merge leaves source unchanged seed={seed}");
    right.Merge(originalLeft);
    Check(right.HasSameRegisters(all), $"merge commutes and preserves duplicate ranks seed={seed}");
    left.Merge(left);
    Check(left.HasSameRegisters(all), $"self merge seed={seed}");
    left.Merge(new HyperLogLog(HyperLogLog.DefaultPrecision, seed));
    Check(left.HasSameRegisters(all), $"empty merge seed={seed}");
    Reject<ArgumentException>(() => left.Merge(new HyperLogLog(HyperLogLog.DefaultPrecision + 1, seed)));
    Reject<ArgumentException>(() => left.Merge(new HyperLogLog(HyperLogLog.DefaultPrecision, seed + 1)));
    Reject<ArgumentNullException>(() => left.Merge(null!));
    Check(left.HasSameRegisters(all), $"incompatible merge leaves state unchanged seed={seed}");
}

Console.WriteLine($"Passed {checks} deterministic HyperLogLog checks.");
return;

void Check(bool condition, string name) {
    if(!condition) {
        throw new InvalidOperationException(name);
    }

    checks++;
}

void Reject<TException>(Action action) where TException : Exception {
    try {
        action();
    }
    catch(TException) {
        checks++;
        return;
    }

    throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
}

static void AddRange(HyperLogLog sketch, int start, int end) {
    Span<byte> key = stackalloc byte[sizeof(int)];
    for(int value = start; value < end; value++) {
        BinaryPrimitives.WriteInt32BigEndian(key, value);
        sketch.Add(key);
    }
}
