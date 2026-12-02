using System.Buffers;
using System.Text;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http.Internal;

internal static class UriComponentEncoding {
    private const string Hex = "0123456789ABCDEF";
    private static readonly SearchValues<char> Unreserved = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~");
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    internal static bool IsUnreserved(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~';
    internal static int GetLength(ReadOnlySpan<char> text) {
        long length = 0;
        while(!text.IsEmpty) {
            int reserved = text.IndexOfAnyExcept(Unreserved);
            if(reserved < 0) return checked((int)(length + text.Length));
            length += reserved; text = text[reserved..];
            if(Rune.DecodeFromUtf16(text, out var rune, out int consumed) != OperationStatus.Done) throw new ArgumentException("Malformed UTF-16 is not valid URI component data.", nameof(text));
            length += rune.Utf8SequenceLength * 3; text = text[consumed..];
        }
        return checked((int)length);
    }
    internal static void Write(ReadOnlySpan<char> text, Span<char> destination, ref int offset) {
        Span<byte> bytes = stackalloc byte[4];
        while(!text.IsEmpty) {
            int reserved = text.IndexOfAnyExcept(Unreserved);
            if(reserved < 0) { text.CopyTo(destination[offset..]); offset += text.Length; return; }
            text[..reserved].CopyTo(destination[offset..]); offset += reserved; text = text[reserved..];
            Rune.DecodeFromUtf16(text, out var rune, out int consumed);
            int count = rune.EncodeToUtf8(bytes);
            for(int i = 0; i < count; i++) {
                destination[offset++] = '%'; destination[offset++] = Hex[bytes[i] >> 4]; destination[offset++] = Hex[bytes[i] & 15];
            }
            text = text[consumed..];
        }
    }
    internal static bool TryDecode(ReadOnlySpan<char> text, out string value) {
        value = string.Empty;
        int bytesNeeded = 0;
        var remaining = text;
        while(!remaining.IsEmpty) {
            if(remaining[0] == '%') {
                if(remaining.Length < 3 || HexValue(remaining[1]) < 0 || HexValue(remaining[2]) < 0) return false;
                bytesNeeded = checked(bytesNeeded + 1); remaining = remaining[3..];
            } else {
                if(Rune.DecodeFromUtf16(remaining, out var rune, out int consumed) != OperationStatus.Done) return false;
                bytesNeeded = checked(bytesNeeded + rune.Utf8SequenceLength); remaining = remaining[consumed..];
            }
        }
        if(!text.Contains('%')) { value = text.ToString(); return true; }
        using var buffer = new ValueBuffer<byte>(bytesNeeded, stackalloc byte[256]);
        int offset = 0;
        while(!text.IsEmpty) {
            if(text[0] == '%') { buffer.Span[offset++] = (byte)((HexValue(text[1]) << 4) | HexValue(text[2])); text = text[3..]; }
            else {
                Rune.DecodeFromUtf16(text, out var rune, out int consumed);
                offset += rune.EncodeToUtf8(buffer.Span[offset..]); text = text[consumed..];
            }
        }
        try { value = StrictUtf8.GetString(buffer.Span[..offset]); return true; }
        catch(DecoderFallbackException) { return false; }
    }
    private static int HexValue(char c) => c is >= '0' and <= '9' ? c - '0' : c is >= 'A' and <= 'F' ? c - 'A' + 10 : c is >= 'a' and <= 'f' ? c - 'a' + 10 : -1;
}
