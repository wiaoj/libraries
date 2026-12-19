using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.DistributedCounter;
using Wiaoj.RateLimiting;

namespace Wiaoj.RateLimiting.Tests.Unit.Support;

internal static class OfflinePolicyComparison {
    internal const int MaxRows = 256;
    internal const int PartitionCount = 64;
    private const string CandidatePolicy = "offline-candidate";
    private static readonly TimeSpan MaxOffset = TimeSpan.FromDays(1);

    // Run-local numeric buckets only: this fixture does not accept tenant IDs or import production logs.
    internal readonly record struct Row(TimeSpan Offset, int Partition, int Cost, bool BaselineAllowed);
    internal readonly record struct Summary(int Rows, int Comparable, int NewlyDenied, int NewlyAllowed,
        int Unavailable, int Suppressed);

    private static readonly Row[] s_syntheticRows = [
        new(TimeSpan.Zero, 0, 3, true),
        new(TimeSpan.Zero, 0, 2, true),
        new(TimeSpan.Zero, 0, 1, false),
        new(TimeSpan.Zero, 1, 1, true),
        new(TimeSpan.FromMinutes(1), 0, 2, true)
    ];

    internal static Row[] SyntheticRows => (Row[])s_syntheticRows.Clone();

    internal static async Task<Summary> CompareFixedWindowAsync(ReadOnlyMemory<Row> rows, int limit, TimeSpan window,
        CancellationToken cancellationToken = default) {
        var clock = new ReplayClock();
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddDistributedCounter(counter => counter.UseInMemory());
        services.AddWiaojRateLimiting(rate => rate.AddPolicy(CandidatePolicy, policy => policy.UseFixedWindow(limit, window)));
        using var candidate = services.BuildServiceProvider();
        var limiter = candidate.GetRequiredService<IRateLimiter>();
        return await CompareAsync(rows, EvaluateAsync, cancellationToken).ConfigureAwait(false);

        ValueTask<RateLimitDecision> EvaluateAsync(Row row, CancellationToken token) {
            clock.Offset = row.Offset;
            return limiter.TryAcquireAsync(CandidatePolicy, row.Partition.ToString(CultureInfo.InvariantCulture), row.Cost, token);
        }
    }

    internal static async Task<Summary> CompareAsync(ReadOnlyMemory<Row> rows,
        Func<Row, CancellationToken, ValueTask<RateLimitDecision>> evaluate,
        CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(evaluate);
        cancellationToken.ThrowIfCancellationRequested();
        if(rows.Length is 0 or > MaxRows)
            throw new ArgumentException($"Supply 1 to {MaxRows} ordered observations.", nameof(rows));

        // The caller owns its input; only this bounded copy may be read after evaluation awaits.
        Row[] snapshot = rows.ToArray();
        Validate(snapshot);

        int comparable = 0, newlyDenied = 0, newlyAllowed = 0, unavailable = 0, suppressed = 0;
        ulong unknown = 0;
        foreach(Row row in snapshot) {
            cancellationToken.ThrowIfCancellationRequested();
            ulong partition = 1UL << row.Partition;
            if((unknown & partition) != 0) {
                suppressed++;
                continue;
            }

            RateLimitDecision candidate = await evaluate(row, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if(!candidate.IsAllowed && candidate.RejectionReason is not
               (RateLimitRejectionReason.QuotaExceeded or RateLimitRejectionReason.CostExceedsCapacity)) {
                // The candidate may already have spent. This partition's subsequent state cannot be compared.
                unknown |= partition;
                unavailable++;
                continue;
            }

            comparable++;
            if(row.BaselineAllowed && !candidate.IsAllowed) newlyDenied++;
            if(!row.BaselineAllowed && candidate.IsAllowed) newlyAllowed++;
        }

        return new(snapshot.Length, comparable, newlyDenied, newlyAllowed, unavailable, suppressed);
    }

    private static void Validate(ReadOnlySpan<Row> rows) {
        TimeSpan last = TimeSpan.Zero;
        foreach(Row row in rows) {
            if((uint)row.Partition >= PartitionCount || row.Cost <= 0 || row.Offset < last || row.Offset > MaxOffset)
                throw new ArgumentException("Invalid synthetic observation or out-of-order timestamp.", nameof(rows));
            last = row.Offset;
        }
    }

    private sealed class ReplayClock : TimeProvider {
        internal TimeSpan Offset { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => this.Offset.Ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch + this.Offset;
    }
}
