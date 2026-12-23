namespace Wiaoj.DistributedCounter.Tests.Contracts;

internal static class CounterIntegerContract {
    private const long LuaBoundary = 9_007_199_254_740_992L;
    private const long ModernUtcTicks = 638_900_000_000_000_001L;
    private static readonly CounterExpiry OriginalExpiry = CounterExpiry.FromSeconds(120);
    private static readonly CounterExpiry RequestExpiry = CounterExpiry.FromSeconds(600);
    private static CounterKey Key() => new($"contract:integer:{Guid.NewGuid():N}");

    public static async Task Atomic_and_batch_replies_are_exact(ICounterStorage storage, CancellationToken ct) {
        CounterKey key = Key();
        await storage.SetAsync(key, new(LuaBoundary), OriginalExpiry, ct);

        CounterValue increment = await storage.AtomicIncrementAsync(key, 1, RequestExpiry, ct);
        Assert.Equal(LuaBoundary + 1, increment.Value);
        Assert.Equal(LuaBoundary + 1, (await storage.GetAsync(key, ct)).Value);

        long[] results = new long[2];
        CounterKey negative = Key();
        await storage.SetAsync(negative, new(-LuaBoundary), OriginalExpiry, ct);
        CounterUpdate[] updates = [
            new(key, 2, RequestExpiry), new(negative, -1, RequestExpiry)
        ];
        await storage.BatchIncrementAsync(updates, results, ct);
        Assert.Equal([LuaBoundary + 3, -LuaBoundary - 1], results);
    }

    public static async Task Unconditional_increment_keeps_an_existing_ttl(ICounterStorage storage, CancellationToken ct) {
        CounterKey existing = Key();
        await storage.SetAsync(existing, new(5), OriginalExpiry, ct);

        await storage.AtomicIncrementAsync(existing, 1, RequestExpiry, ct);

        Assert.Equal(6, (await storage.GetAsync(existing, ct)).Value);
        Assert.InRange((await storage.GetTtlAsync(existing, ct))!.Value, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(120));

        // A new key has no earlier expiration policy to preserve.
        CounterKey fresh = Key();
        await storage.AtomicIncrementAsync(fresh, 1, RequestExpiry, ct);
        Assert.InRange((await storage.GetTtlAsync(fresh, ct))!.Value, TimeSpan.FromSeconds(570), TimeSpan.FromSeconds(600));
    }

    public static async Task Cas_checks_adjacent_utc_ticks_and_preserves_failed_ttl(ICounterStorage storage, CancellationToken ct) {
        CounterKey key = Key();
        await storage.SetAsync(key, new(ModernUtcTicks), OriginalExpiry, ct);

        Assert.False(await storage.TryCompareExchangeAsync(key, new(ModernUtcTicks + 1), new(ModernUtcTicks + 5), RequestExpiry, ct));
        Assert.Equal(ModernUtcTicks, (await storage.GetAsync(key, ct)).Value);
        Assert.InRange((await storage.GetTtlAsync(key, ct))!.Value, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(120));

        Assert.True(await storage.TryCompareExchangeAsync(key, new(ModernUtcTicks), new(ModernUtcTicks + 1), RequestExpiry, ct));
        Assert.Equal(ModernUtcTicks + 1, (await storage.GetAsync(key, ct)).Value);
        Assert.InRange((await storage.GetTtlAsync(key, ct))!.Value, TimeSpan.FromSeconds(570), TimeSpan.FromSeconds(600));
    }

    public static async Task Limits_comparison_and_headroom_are_exact(ICounterStorage storage, CancellationToken ct) {
        CounterKey upper = Key();
        await storage.SetAsync(upper, new(LuaBoundary), OriginalExpiry, ct);
        Assert.False((await storage.TryIncrementAsync(upper, 1, LuaBoundary, RequestExpiry, ct)).IsAllowed);
        Assert.Equal(LuaBoundary, (await storage.GetAsync(upper, ct)).Value);
        var granted = await storage.TryIncrementAsync(upper, 1, LuaBoundary + 2, RequestExpiry, ct);
        Assert.True(granted.IsAllowed);
        Assert.Equal(LuaBoundary + 1, granted.CurrentValue);
        Assert.Equal(1, granted.Remaining);

        CounterKey lower = Key();
        await storage.SetAsync(lower, new(-LuaBoundary), OriginalExpiry, ct);
        Assert.False((await storage.TryDecrementAsync(lower, 1, -LuaBoundary, RequestExpiry, ct)).IsAllowed);
        Assert.Equal(-LuaBoundary, (await storage.GetAsync(lower, ct)).Value);
        granted = await storage.TryDecrementAsync(lower, 1, -LuaBoundary - 2, RequestExpiry, ct);
        Assert.True(granted.IsAllowed);
        Assert.Equal(-LuaBoundary - 1, granted.CurrentValue);
        Assert.Equal(1, granted.Remaining);

        await storage.SetAsync(lower, new(long.MinValue), OriginalExpiry, ct);
        granted = await storage.TryIncrementAsync(lower, 1, long.MaxValue, RequestExpiry, ct);
        Assert.True(granted.IsAllowed);
        Assert.Equal(long.MinValue + 1, granted.CurrentValue);
        Assert.Equal(long.MaxValue, granted.Remaining);
        await storage.SetAsync(upper, new(long.MaxValue), OriginalExpiry, ct);
        granted = await storage.TryDecrementAsync(upper, 1, long.MinValue, RequestExpiry, ct);
        Assert.True(granted.IsAllowed);
        Assert.Equal(long.MaxValue - 1, granted.CurrentValue);
        Assert.Equal(long.MaxValue, granted.Remaining);
    }

    public static async Task Overflow_cannot_change_a_key_or_refresh_ttl(ICounterStorage storage, Type errorType, CancellationToken ct) {
        CounterKey upper = Key();
        CounterKey lower = Key();
        await storage.SetAsync(upper, new(long.MaxValue), OriginalExpiry, ct);
        await storage.SetAsync(lower, new(long.MinValue), OriginalExpiry, ct);

        Assert.False((await storage.TryIncrementAsync(upper, 1, long.MaxValue, RequestExpiry, ct)).IsAllowed);
        Assert.False((await storage.TryDecrementAsync(lower, 1, long.MinValue, RequestExpiry, ct)).IsAllowed);
        await Assert.ThrowsAsync(errorType, async () => await storage.AtomicIncrementAsync(upper, 1, RequestExpiry, ct));
        await Assert.ThrowsAsync(errorType, async () => await storage.AtomicIncrementAsync(lower, -1, RequestExpiry, ct));

        foreach((CounterKey key, long before) in new[] { (upper, long.MaxValue), (lower, long.MinValue) }) {
            Assert.Equal(before, (await storage.GetAsync(key, ct)).Value);
            Assert.InRange((await storage.GetTtlAsync(key, ct))!.Value, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(120));
        }
    }

    public static async Task Batch_failure_is_not_a_transaction(ICounterStorage storage, Type errorType,
        bool pipelined, CancellationToken ct) {
        CounterKey prior = Key();
        CounterKey overflow = Key();
        CounterKey later = Key();
        await storage.SetAsync(overflow, new(long.MaxValue), OriginalExpiry, ct);
        CounterUpdate[] updates = [
            new(prior, 2, RequestExpiry), new(overflow, 1, RequestExpiry), new(later, 3, RequestExpiry)
        ];

        await Assert.ThrowsAsync(errorType, async () => await storage.BatchIncrementAsync(updates, new long[3], ct));

        Assert.Equal(2, (await storage.GetAsync(prior, ct)).Value);
        Assert.Equal(long.MaxValue, (await storage.GetAsync(overflow, ct)).Value);
        Assert.InRange((await storage.GetTtlAsync(overflow, ct))!.Value, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(120));
        Assert.Equal(pipelined ? 3 : 0, (await storage.GetAsync(later, ct)).Value);
    }

    public static async Task Signed_limits_support_full_width_operands(ICounterStorage storage, CancellationToken ct) {
        CounterKey key = Key();
        await storage.SetAsync(key, new(long.MinValue), OriginalExpiry, ct);
        // Negating a long.MinValue operand requires 2^63 as an intermediate,
        // but subtraction with another long.MinValue is exactly zero.
        var result = await storage.TryDecrementAsync(key, long.MinValue, 0, RequestExpiry, ct);
        Assert.True(result.IsAllowed);
        Assert.Equal(0, result.CurrentValue);
        Assert.Equal(0, result.Remaining);

        result = await storage.TryIncrementAsync(key, long.MinValue, long.MinValue, RequestExpiry, ct);
        Assert.True(result.IsAllowed);
        Assert.Equal(long.MinValue, result.CurrentValue);
        Assert.False((await storage.TryIncrementAsync(key, -1, long.MaxValue, RequestExpiry, ct)).IsAllowed);
        Assert.Equal(long.MinValue, (await storage.GetAsync(key, ct)).Value);
    }

    public static async Task Guarded_arithmetic_agrees_with_checked_wide_model(ICounterStorage storage, CancellationToken ct) {
        CounterKey key = Key();
        long[] operands = [long.MinValue, long.MinValue + 1, -LuaBoundary - 1, -LuaBoundary, -1, 0, 1,
            LuaBoundary, LuaBoundary + 1, ModernUtcTicks, long.MaxValue - 1, long.MaxValue];
        Random random = new(344);

        for(int i = 0; i < 128; i++) {
            bool decrement = (i & 1) != 0;
            long current = operands[random.Next(operands.Length)];
            long amount = i % 4 == 0 ? random.NextInt64(long.MinValue, long.MaxValue) : operands[random.Next(operands.Length)];
            long limit = operands[random.Next(operands.Length)];
            Int128 candidate = decrement ? (Int128)current - amount : (Int128)current + amount;
            bool allowed = candidate >= long.MinValue && candidate <= long.MaxValue &&
                (decrement ? candidate >= limit : candidate <= limit);
            long value = allowed ? (long)candidate : current;
            Int128 capacity = decrement ? (Int128)value - limit : (Int128)limit - value;

            await storage.SetAsync(key, new(current), OriginalExpiry, ct);
            CounterLimitResult decision = decrement
                ? await storage.TryDecrementAsync(key, amount, limit, RequestExpiry, ct)
                : await storage.TryIncrementAsync(key, amount, limit, RequestExpiry, ct);

            Assert.Equal(allowed, decision.IsAllowed);
            Assert.Equal(value, decision.CurrentValue);
            Assert.Equal(allowed ? long.CreateSaturating(capacity) : 0, decision.Remaining);
            Assert.Equal(value, (await storage.GetAsync(key, ct)).Value);
            Assert.InRange(decision.Ttl!.Value, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(120));
        }
    }
}
