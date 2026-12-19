using Microsoft.Extensions.Logging;

namespace Wiaoj.BloomFilter.StackExchangeRedis.Diagnostics;

internal static partial class RedisBloomFilterLoggerExtensions {
    [LoggerMessage(EventId = 7001, Level = LogLevel.Warning,
        Message = "Failed to save Bloom Filter snapshot '{FilterName}' to Redis.")]
    public static partial void LogSnapshotSaveFailed(this ILogger logger, Exception ex, string filterName);

    [LoggerMessage(EventId = 7002, Level = LogLevel.Warning,
        Message = "Failed to load Bloom Filter snapshot '{FilterName}' from Redis.")]
    public static partial void LogSnapshotLoadFailed(this ILogger logger, Exception ex, string filterName);

    [LoggerMessage(EventId = 7003, Level = LogLevel.Warning,
        Message = "Failed to delete Bloom Filter snapshot '{FilterName}' from Redis.")]
    public static partial void LogSnapshotDeleteFailed(this ILogger logger, Exception ex, string filterName);

    [LoggerMessage(EventId = 7004, Level = LogLevel.Warning,
        Message = "Failed to process incoming Bloom Filter sync message on channel '{Channel}'.")]
    public static partial void LogSyncMessageFailed(this ILogger logger, Exception ex, string? channel);

    [LoggerMessage(EventId = 7005, Level = LogLevel.Warning,
        Message = "Failed to publish sync delta for Bloom Filter '{FilterName}' to channel '{Channel}'.")]
    public static partial void LogSyncPublishFailed(this ILogger logger, Exception ex, string filterName, string? channel);
}
