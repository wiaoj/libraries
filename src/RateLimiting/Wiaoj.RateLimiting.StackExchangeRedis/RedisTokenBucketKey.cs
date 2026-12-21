using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using StackExchange.Redis;
using Wiaoj.Preconditions;

namespace Wiaoj.RateLimiting.StackExchangeRedis;

internal static class RedisTokenBucketKey {
    private const int MaxUtf8 = 256;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static void ValidateText(string value, string paramName) {
        Preca.ThrowIfNull(value, paramName);
        if(value.Length > MaxUtf8 || string.IsNullOrWhiteSpace(value) || Utf8.GetByteCount(value) > MaxUtf8)
            throw new ArgumentException("Redis rate bucket identities must contain 1–256 UTF-8 bytes.", paramName);
    }

    internal static RedisKey Create(string scope, string policy, string partition) {
        ValidateText(partition, nameof(partition));
        Span<byte> frame = stackalloc byte[3 * (MaxUtf8 + sizeof(ushort))];
        int n = Write(scope, frame);
        n += Write(policy, frame[n..]);
        n += Write(partition, frame[n..]);
        return "rltb1:" + Convert.ToHexString(SHA256.HashData(frame[..n]));
    }

    private static int Write(string value, Span<byte> output) {
        int size = Utf8.GetBytes(value, output[sizeof(ushort)..]);
        BinaryPrimitives.WriteUInt16BigEndian(output, (ushort)size);
        return sizeof(ushort) + size;
    }
}
