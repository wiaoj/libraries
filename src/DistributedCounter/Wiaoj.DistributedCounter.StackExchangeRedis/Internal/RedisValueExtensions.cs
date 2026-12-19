using System.Runtime.CompilerServices;
using Wiaoj.DistributedCounter;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace StackExchange.Redis;
#pragma warning restore IDE0130

internal static class RedisValueExtensions {
    extension(RedisValue redisvalue) {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public CounterValue ToCounter() {
            return redisvalue.IsNull ? CounterValue.Zero : new CounterValue((long)redisvalue);
        }
    }
}
