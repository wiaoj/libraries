namespace Wiaoj.Webhooks.Transports.InMemory;

/// <summary>Opt-in, unit-cost round-robin scheduling among ready partition keys.</summary>
public sealed class FairWebhookQueueOptions {
    /// <summary>Maximum number of ready jobs buffered per partition. Must be less than the shard's total capacity.</summary>
    public int MaxBufferedJobsPerPartition { get; init; } = 1_000;

    /// <summary>Maximum concurrent handlers per partition. One preserves sequential execution; larger values preserve dequeue order only.</summary>
    public int MaxConcurrentExecutionsPerPartition { get; init; } = 1;
}
