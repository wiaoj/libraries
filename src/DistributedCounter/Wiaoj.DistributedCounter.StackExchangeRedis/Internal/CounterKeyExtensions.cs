using StackExchange.Redis;
using System.Runtime.CompilerServices;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.DistributedCounter;
#pragma warning restore IDE0130

internal static class CounterKeyExtensions {
    extension(CounterKey key) {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RedisKey ToRedisKey() {
            return key.Value;
        }
    }
}
