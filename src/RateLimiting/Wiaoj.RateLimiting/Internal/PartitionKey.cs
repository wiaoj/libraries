using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace Wiaoj.RateLimiting.Internal;

// Writes the framed partition value for one request. Implemented once per configured
// selector so the request path never boxes the selected value as object.
internal interface IPartitionSelector<in TRequest> {
    int Write(TRequest request, Span<byte> destination);
}

internal sealed record PartitionRule<TRequest, TSettings>(
    int Parent, IPartitionSelector<TRequest>? Select, TSettings? Settings, Func<TRequest, bool>? Condition, int SubtreeEnd = 0)
    where TSettings : class;

// Bounded stack storage for one resolved rule tree. Most policies have few scopes,
// so the common buffer stays small; a policy has at most 64 scopes.
[InlineArray(8)]
internal struct SmallPartitionKeyBuffer {
    private string? _element;
}

[InlineArray(PartitionKey.MaxRules)]
internal struct PartitionKeyBuffer {
    private string? _element;
}

// Each digest commits to its parent and preorder index. Only the fixed-size digest survives acquisition.
internal static class PartitionKey {
    internal const int MaxRules = 64;
    private const int MaxBytes = 256;
    private const int MaxChildBytes = 64 + 2 + 2 * (MaxBytes + 3);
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

    // Build a non-boxing selector for a validated key type. Pair selectors are created
    // by reflection once at configuration time; the request path stays fully typed.
    internal static IPartitionSelector<TRequest> Selector<TRequest, TKey>(Func<TRequest, TKey> selector) {
        Type type = typeof(TKey);
        if(type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueTuple<,>)) {
            Type[] components = type.GetGenericArguments();
            Type pair = typeof(PairSelector<,,>).MakeGenericType(typeof(TRequest), components[0], components[1]);
            return (IPartitionSelector<TRequest>)Activator.CreateInstance(pair, selector)!;
        }
        return new ScalarSelector<TRequest, TKey>(selector);
    }

    // Resolve the entire tree once before any algorithm can commit a charge.
    internal static string?[] Resolve<TRequest, TSettings>(string root, PartitionRule<TRequest, TSettings>[] rules, TRequest request)
        where TSettings : class {
        string?[] keys = new string?[rules.Length];
        Resolve(root, rules, request, keys);
        return keys;
    }

    // Caller-owned bounded storage. No key array is allocated when the caller can keep it on the stack.
    internal static void Resolve<TRequest, TSettings>(string root, PartitionRule<TRequest, TSettings>[] rules, TRequest request, Span<string?> keys)
        where TSettings : class {
        // Null slots are inactive. Branches inherit their parent key and own independent state by rule index.
        keys[0] = root;
        for(int i = 1; i < rules.Length; i++) {
            var rule = rules[i];
            if(rule.Condition is { } matches && !matches(request)) {
                i = rule.SubtreeEnd - 1;
                continue;
            }
            string parent = keys[rule.Parent]!;
            keys[i] = rule.Select is null ? parent : Child(parent, i, rule.Select, request);
        }
    }

    internal static string Root(string name) {
        Span<byte> bytes = stackalloc byte[MaxBytes + 4];
        "rl1:"u8.CopyTo(bytes);
        int length = Utf8.GetBytes(name, bytes[4..]);
        return Convert.ToHexString(SHA256.HashData(bytes[..(4 + length)]));
    }

    internal static string Child<TRequest>(string parent, int index, IPartitionSelector<TRequest> select, TRequest request) {
        Span<byte> bytes = stackalloc byte[MaxChildBytes];
        int offset = WriteParent(bytes, parent);
        bytes[offset++] = checked((byte)index);
        offset += select.Write(request, bytes[offset..]);
        return Digest(bytes[..offset]);
    }

    // Test/diagnostic convenience for one already-selected value. Production resolves through IPartitionSelector.
    internal static string Child<T>(string parent, int index, T value) {
        Span<byte> bytes = stackalloc byte[MaxChildBytes];
        int offset = WriteParent(bytes, parent);
        bytes[offset++] = checked((byte)index);
        if(value is ITuple pair) {
            bytes[offset++] = 2;
            offset += WriteBoxedScalar(bytes[offset..], pair[0]);
            offset += WriteBoxedScalar(bytes[offset..], pair[1]);
        }
        else {
            bytes[offset++] = 1;
            offset += WriteBoxedScalar(bytes[offset..], value);
        }
        return Digest(bytes[..offset]);
    }

    private static int WriteParent(Span<byte> bytes, string parent) => Encoding.ASCII.GetBytes(parent, bytes);

    private static string Digest(ReadOnlySpan<byte> bytes) {
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(bytes, digest);
        return Convert.ToHexString(digest);
    }

    private static int WriteScalar<T>(Span<byte> bytes, T value) {
        if(typeof(T) == typeof(string)) {
            string? text = Unsafe.As<T, string?>(ref value);
            if(text is null) throw new ArgumentException("A partition selector returned a missing or unsupported value.");
            ValidateText(text);
            bytes[0] = 1;
            int length = Utf8.GetBytes(text, bytes[3..]);
            BinaryPrimitives.WriteUInt16BigEndian(bytes[1..], (ushort)length);
            return length + 3;
        }
        if(typeof(T) == typeof(int)) {
            bytes[0] = 2;
            BinaryPrimitives.WriteInt32BigEndian(bytes[1..], Unsafe.As<T, int>(ref value));
            return 5;
        }
        if(typeof(T) == typeof(long)) {
            bytes[0] = 3;
            BinaryPrimitives.WriteInt64BigEndian(bytes[1..], Unsafe.As<T, long>(ref value));
            return 9;
        }
        if(typeof(T) == typeof(Guid)) {
            bytes[0] = 4;
            Unsafe.As<T, Guid>(ref value).TryWriteBytes(bytes[1..], bigEndian: true, out _);
            return 17;
        }
        throw new ArgumentException("A partition selector returned a missing or unsupported value.");
    }

    // Only the Child<T>(parent, index, value) convenience uses the boxed path.
    private static int WriteBoxedScalar(Span<byte> bytes, object? value) {
        switch(value) {
            case string text:
                return WriteScalar(bytes, text);
            case int number:
                return WriteScalar(bytes, number);
            case long number:
                return WriteScalar(bytes, number);
            case Guid id:
                return WriteScalar(bytes, id);
            default:
                throw new ArgumentException("A partition selector returned a missing or unsupported value.");
        }
    }

    private sealed class ScalarSelector<TRequest, TKey>(Func<TRequest, TKey> selector) : IPartitionSelector<TRequest> {
        public int Write(TRequest request, Span<byte> destination) {
            destination[0] = 1;
            return 1 + WriteScalar(destination[1..], selector(request));
        }
    }

    private sealed class PairSelector<TRequest, TFirst, TSecond>(Func<TRequest, (TFirst, TSecond)> selector) : IPartitionSelector<TRequest> {
        public int Write(TRequest request, Span<byte> destination) {
            (TFirst first, TSecond second) = selector(request);
            destination[0] = 2;
            int offset = 1;
            offset += WriteScalar(destination[offset..], first);
            offset += WriteScalar(destination[offset..], second);
            return offset;
        }
    }
}
