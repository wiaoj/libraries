using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace Wiaoj.RateLimiting.Internal;

internal sealed record PartitionRule<TRequest, TSettings>(
    int Parent, Func<TRequest, object?>? Select, TSettings? Settings, Func<TRequest, bool>? Condition, int SubtreeEnd = 0)
    where TSettings : class;

// Each digest commits to its parent and preorder index. Only the fixed-size digest survives acquisition.
internal static class PartitionKey {
    private const int MaxBytes = 256;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static int Depth<TRequest, TSettings>(PartitionRule<TRequest, TSettings>[] rules, int index)
        where TSettings : class {
        int depth = 0;
        while(index > 0) {
            index = rules[index].Parent;
            depth++;
        }
        return depth;
    }

    internal static void ValidateName(string name) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ValidateText(name);
    }

    internal static void ValidateType(Type type) {
        if(type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueTuple<,>)) {
            foreach(Type component in type.GetGenericArguments()) {
                ValidateScalar(component);
            }
        }
        else {
            ValidateScalar(type);
        }
    }

    private static void ValidateScalar(Type type) {
        if(type != typeof(string) && type != typeof(int) && type != typeof(long) && type != typeof(Guid)) {
            throw new ArgumentException("Use string, int, long, Guid or a pair of those types as a partition key.");
        }
    }

    private static void ValidateText(string text) {
        if(text.Length > MaxBytes || string.IsNullOrWhiteSpace(text) || Utf8.GetByteCount(text) > MaxBytes) {
            throw new ArgumentException("Partition text must be nonblank and at most 256 UTF-8 bytes.");
        }
    }

    // Resolve the entire tree once before any algorithm can commit a charge.
    internal static string?[] Resolve<TRequest, TSettings>(string root, PartitionRule<TRequest, TSettings>[] rules, TRequest request)
        where TSettings : class {
        // Null slots are inactive. Branches inherit their parent key and own independent state by rule index.
        string?[] keys = new string?[rules.Length];
        keys[0] = root;
        for(int i = 1; i < rules.Length; i++) {
            var rule = rules[i];
            if(rule.Condition is { } matches && !matches(request)) {
                i = rule.SubtreeEnd - 1;
                continue;
            }
            string parent = keys[rule.Parent]!;
            keys[i] = rule.Select is null ? parent : Child(parent, i, rule.Select(request));
        }
        return keys;
    }

    internal static string Root(string name) {
        Span<byte> bytes = stackalloc byte[MaxBytes + 4];
        "rl1:"u8.CopyTo(bytes);
        int length = Utf8.GetBytes(name, bytes[4..]);
        return Convert.ToHexString(SHA256.HashData(bytes[..(4 + length)]));
    }

    internal static string Child(string parent, int index, object? value) {
        Span<byte> bytes = stackalloc byte[64 + 2 + 2 * (MaxBytes + 3)];
        int offset = Encoding.ASCII.GetBytes(parent, bytes);
        bytes[offset++] = checked((byte)index);
        if(value is ITuple pair) {
            bytes[offset++] = 2;
            offset += WriteScalar(bytes[offset..], pair[0]);
            offset += WriteScalar(bytes[offset..], pair[1]);
        }
        else {
            bytes[offset++] = 1;
            offset += WriteScalar(bytes[offset..], value);
        }
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(bytes[..offset], digest);
        return Convert.ToHexString(digest);
    }

    private static int WriteScalar(Span<byte> bytes, object? value) {
        switch(value) {
            case string text:
                ValidateText(text);
                bytes[0] = 1;
                int length = Utf8.GetBytes(text, bytes[3..]);
                BinaryPrimitives.WriteUInt16BigEndian(bytes[1..], (ushort)length);
                return length + 3;
            case int number:
                bytes[0] = 2;
                BinaryPrimitives.WriteInt32BigEndian(bytes[1..], number);
                return 5;
            case long number:
                bytes[0] = 3;
                BinaryPrimitives.WriteInt64BigEndian(bytes[1..], number);
                return 9;
            case Guid id:
                bytes[0] = 4;
                id.TryWriteBytes(bytes[1..], bigEndian: true, out _);
                return 17;
            default:
                throw new ArgumentException("A partition selector returned a missing or unsupported value.");
        }
    }
}
