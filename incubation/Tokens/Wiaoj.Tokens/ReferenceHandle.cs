using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;

namespace Wiaoj.Tokens;

/// <summary>A stable, lower-ASCII, application-owned namespace for opaque references.</summary>
public interface IReferencePurpose {
    static abstract string Name { get; }
}

/// <summary>An opaque lookup reference. It does not grant permission or contain claims.</summary>
public readonly record struct ReferenceHandle<TPurpose> where TPurpose : IReferencePurpose {
    private const int KeyBytes = 16;
    private const int EncodedKeyChars = 22;
    private static readonly string Prefix = BuildPrefix(TPurpose.Name);
    private readonly string? _text;

    private ReferenceHandle(string text) => this._text = text;

    public static ReferenceHandle<TPurpose> Create() {
        Span<byte> key = stackalloc byte[KeyBytes];
        RandomNumberGenerator.Fill(key);
        return new(Prefix + Base64Url.EncodeToString(key));
    }

    public static bool TryParse(ReadOnlySpan<char> text, out ReferenceHandle<TPurpose> value) {
        value = default;
        if(text.Length != Prefix.Length + EncodedKeyChars || !text.StartsWith(Prefix, StringComparison.Ordinal)) {
            return false;
        }

        ReadOnlySpan<char> encoded = text[Prefix.Length..];
        Span<byte> bytes = stackalloc byte[KeyBytes];
        OperationStatus status = Base64Url.DecodeFromChars(encoded, bytes, out int consumed, out int written);
        if(status != OperationStatus.Done || consumed != encoded.Length || written != KeyBytes) {
            return false;
        }

        string canonical = Base64Url.EncodeToString(bytes);
        if(!encoded.SequenceEqual(canonical)) return false;

        value = new(Prefix + canonical);
        return true;
    }

    /// <summary>Returns the storage/transport representation. Do not log it.</summary>
    public string Export() => this._text ?? throw new InvalidOperationException("The reference is uninitialized.");

    /// <inheritdoc />
    public override string ToString() => "[opaque reference]";

    private static string BuildPrefix(string name) {
        if(name is null || name.Length is < 1 or > 32) {
            throw new InvalidOperationException("A reference purpose must have 1–32 lower-ASCII letters, digits or hyphens.");
        }

        foreach(char c in name) {
            if(c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-')) {
                throw new InvalidOperationException("Invalid reference purpose.");
            }
        }

        return "r1." + name + ".";
    }
}
