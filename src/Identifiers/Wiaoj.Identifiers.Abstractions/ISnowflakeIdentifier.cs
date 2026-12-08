using Wiaoj.Primitives.Snowflake;

namespace Wiaoj.Identifiers;

/// <summary>
/// A strongly typed, prefixed identifier over a <see cref="SnowflakeId"/>. Implemented by the source generator for Snowflake-backed
/// structs marked with <see cref="IdentifierAttribute"/>.
/// </summary>
/// <typeparam name="TSelf">The identifier type.</typeparam>
public interface ISnowflakeIdentifier<TSelf> : ITypedIdentifier<TSelf> where TSelf : struct, ISnowflakeIdentifier<TSelf> {
    /// <summary>Gets the prefix written before every identifier of this type.</summary>
    static abstract string Prefix { get; }

    /// <summary>Gets the underlying Snowflake value — what the database stores.</summary>
    SnowflakeId Value { get; }

    /// <summary>Creates an identifier from its underlying Snowflake value.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The identifier.</returns>
    static abstract TSelf From(SnowflakeId value);

    static string ITypedIdentifier<TSelf>.EncodeUsingCodec(IdCodec codec, TSelf id) =>
        codec.Encode(TSelf.Prefix, id.Value);

    static bool ITypedIdentifier<TSelf>.TryDecodeUsingCodec(IdCodec codec, ReadOnlySpan<char> text, out TSelf id) {
        if(codec.TryDecode(TSelf.Prefix, text, out SnowflakeId value)) {
            id = TSelf.From(value);
            return true;
        }

        id = default;
        return false;
    }

    static bool ITypedIdentifier<TSelf>.TryDecodeUsingCodec(IdCodec codec, ReadOnlySpan<byte> utf8Text, out TSelf id) {
        if(codec.TryDecode(TSelf.Prefix, utf8Text, out SnowflakeId value)) {
            id = TSelf.From(value);
            return true;
        }

        id = default;
        return false;
    }
}
