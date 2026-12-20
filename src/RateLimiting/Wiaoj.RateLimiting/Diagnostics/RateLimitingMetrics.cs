using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;

namespace Wiaoj.RateLimiting.Diagnostics;

/// <summary>
/// Central metrics provider for rate limiting operations.
/// </summary>
internal static class RateLimitingMetrics {
    public const string MeterName = "Wiaoj.RateLimiting";

    private static readonly string MeterVersion =
        typeof(RateLimitingMetrics).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(RateLimitingMetrics).Assembly.GetName().Version?.ToString()
        ?? "1.0.0";

    public static readonly Meter Meter = new(MeterName, MeterVersion);

    private static readonly Counter<long> DecisionsCounter = Meter.CreateCounter<long>(
        name: "rate_limit.decisions",
        unit: "{decision}",
        description: "Number of rate limiting decisions made (allowed or denied).");

    private static readonly Counter<long> CostCounter = Meter.CreateCounter<long>(
        name: "rate_limit.cost.consumed",
        unit: "{unit}",
        description: "Total rate limiting cost/tokens consumed by allowed requests.");

    private static readonly Histogram<double> QueueWaitDuration = Meter.CreateHistogram<double>(
        name: "rate_limit.queue.wait_duration",
        unit: "ms",
        description: "Time in milliseconds requests spent waiting in traffic-shaping queues before execution.");

    private static readonly Counter<long> StoreFallbackCounter = Meter.CreateCounter<long>(
        name: "rate_limit.store.fail_open",
        unit: "{decision}",
        description: "Rate limit decisions allowed without a confirmed counter result.");

    private static readonly Counter<long> StoreRejectionCounter = Meter.CreateCounter<long>(
        name: "rate_limit.store.fail_closed",
        unit: "{decision}",
        description: "Rate limit decisions rejected because the backing store was unavailable.");

    private static readonly Counter<long> PartitionEvents = Meter.CreateCounter<long>(
        "rate_limit.partition.events", unit: "{event}",
        description: "Bounded partition state changes: idle entries pruned and tracking saturation.");

    private static readonly Counter<long> NegativeCacheEvictions = Meter.CreateCounter<long>(
        "rate_limit.negative_cache.evictions", unit: "{entry}", description: "Cached denials evicted to admit newer cache entries.");

    private static readonly Counter<long> NegativeCacheCleanups = Meter.CreateCounter<long>(
        "rate_limit.negative_cache.cleanups", unit: "{entry}", description: "Expired cached denials reclaimed by an idle sweep.");

    internal static void RecordNegativeCacheEviction() => NegativeCacheEvictions.Add(1);

    internal static void RecordNegativeCacheCleanup(int removed) {
        if(NegativeCacheCleanups.Enabled) NegativeCacheCleanups.Add(removed);
    }

    public static void RecordPartitions(string policy, int removed, bool saturated, string? requestType = null) {
        if(!PartitionEvents.Enabled) return;
        if(removed > 0) RecordEvent(PartitionEvents, removed, policy, "rate_limit.outcome", "pruned", requestType);
        if(saturated) RecordEvent(PartitionEvents, 1, policy, "rate_limit.outcome", "saturated", requestType);
    }

    public static void RecordStoreFallback(string policy, string reason, string? requestType = null) {
        if(StoreFallbackCounter.Enabled) RecordEvent(StoreFallbackCounter, 1, policy, "rate_limit.failure", reason, requestType);
    }

    public static void RecordStoreRejection(string policy, string reason, string? requestType = null) {
        if(StoreRejectionCounter.Enabled) RecordEvent(StoreRejectionCounter, 1, policy, "rate_limit.failure", reason, requestType);
    }

    private static void RecordEvent(Counter<long> counter, long count, string policy, string tag, string value, string? requestType) {
        TagList tags = new() { { "rate_limit.policy", policy }, { tag, value } };
        if(requestType is not null) tags.Add("rate_limit.request_type", requestType);
        counter.Add(count, tags);
    }

    public static void RecordDecision(string policy, string algorithm, in RateLimitDecision decision, int cost, string? requestType = null) {
        if(!DecisionsCounter.Enabled && !CostCounter.Enabled) {
            return;
        }

        TagList tags = new() {
            { "rate_limit.policy", policy },
            { "rate_limit.algorithm", algorithm },
            { "rate_limit.decision", decision.IsAllowed ? "allowed" : "denied" }
        };

        if(!decision.IsAllowed) {
            tags.Add("rate_limit.rejection_reason", decision.RejectionReason.ToString());
        }
        if(requestType is not null) tags.Add("rate_limit.request_type", requestType);
        DecisionsCounter.Add(1, tags);

        if(decision.IsAllowed && CostCounter.Enabled) {
            TagList costTags = new() {
                { "rate_limit.policy", policy },
                { "rate_limit.algorithm", algorithm }
            };
            if(requestType is not null) costTags.Add("rate_limit.request_type", requestType);
            CostCounter.Add(cost, costTags);
        }
    }

    public static void RecordQueueWait(string policy, string algorithm, double milliseconds) {
        if(!QueueWaitDuration.Enabled) {
            return;
        }

        TagList tags = new() {
            { "rate_limit.policy", policy },
            { "rate_limit.algorithm", algorithm }
        };

        QueueWaitDuration.Record(milliseconds, tags);
    }
}
