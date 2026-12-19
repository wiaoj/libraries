using StackExchange.Redis;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Internal;

internal enum RedisScalarKeyspace { Legacy, ReserveGroupedPrefix }

/// <summary>
/// Shared physical key reservation for an explicitly managed Redis database. This is not a Redis ACL:
/// prior versions, unmanaged writers, or direct Redis calls can bypass it. It does not migrate existing keys.
/// </summary>
internal static class RedisCounterKeyspace {
    private const string GroupPrefix = "wiaoj:dc:grouped:v1:";

    public static RedisKey GroupKey(string validatedGroupId) => (RedisKey)(GroupPrefix + validatedGroupId);

    public static void ValidateScalarKey(CounterKey key) {
        if(key.Value.StartsWith(GroupPrefix, StringComparison.Ordinal))
            throw new ArgumentException("The Redis key is reserved for grouped counters.", nameof(key));
    }
}
