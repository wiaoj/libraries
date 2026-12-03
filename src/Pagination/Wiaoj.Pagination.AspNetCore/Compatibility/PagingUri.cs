using System.Buffers;
using System.Text;
using Microsoft.AspNetCore.Http;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Pagination.AspNetCore.Compatibility;

// Temporary .NET 10 copy of the paging-specific HTTP behavior. See libraries#301.
internal sealed class PagingUri {
    private static readonly SearchValues<char> PathCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~:/[]@!$&'()*+,;=%");
    private static readonly SearchValues<char> Unreserved =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~");
    private const string Hex = "0123456789ABCDEF";
    private readonly string _path;
    private readonly Pair[] _pairs;

    private PagingUri(string path, Pair[] pairs) { _path = path; _pairs = pairs; }

    internal static PagingUri FromRequest(HttpRequest request) {
        string path = request.PathBase.Add(request.Path).ToUriComponent();
        if(path.AsSpan().ContainsAnyExcept(PathCharacters) || !HasValidEscapes(path)
            || !Uri.TryCreate(path, UriKind.RelativeOrAbsolute, out _)) {
            throw new FormatException("Invalid encoded URI reference.");
        }
        List<Pair> pairs = [];
        foreach(var pair in request.Query) {
            string encodedKey = Encode(pair.Key);
            if(pair.Value.Count == 0) pairs.Add(new(pair.Key, encodedKey));
            else foreach(string? value in pair.Value) {
                pairs.Add(new(pair.Key, value is null ? encodedKey : string.Concat(encodedKey, "=", Encode(value))));
            }
        }
        return new(path, pairs.ToArray());
    }

    internal string Format(string name, string value) => FormatCore(name, value, null, null);

    internal string Format(string name, string value, string secondName, string secondValue) =>
        FormatCore(name, value, secondName, secondValue);

    private string FormatCore(string name, string value, string? secondName, string? secondValue) {
        string first = string.Concat(Encode(name), "=", Encode(value));
        string? second = secondName is null ? null : string.Concat(Encode(secondName), "=", Encode(secondValue!));
        int length = checked(_path.Length + 1 + first.Length + (second is null ? 0 : 1 + second.Length));
        foreach(var pair in _pairs) {
            if(!Matches(pair.Name, name) && !Matches(pair.Name, secondName)) length = checked(length + 1 + pair.Wire.Length);
        }
        return string.Create(length, (Owner: this, name, first, secondName, second), static (output, state) => {
            var owner = state.Owner;
            owner._path.AsSpan().CopyTo(output);
            int offset = owner._path.Length;
            output[offset++] = '?';
            int written = 0;
            bool firstWritten = false, secondWritten = false;
            foreach(var pair in owner._pairs) {
                if(Matches(pair.Name, state.name)) {
                    if(!firstWritten) { Write(state.first, output, ref offset, ref written); firstWritten = true; }
                } else if(Matches(pair.Name, state.secondName)) {
                    if(!secondWritten) { Write(state.second!, output, ref offset, ref written); secondWritten = true; }
                } else Write(pair.Wire, output, ref offset, ref written);
            }
            if(!firstWritten) Write(state.first, output, ref offset, ref written);
            if(!secondWritten && state.second is not null) Write(state.second, output, ref offset, ref written);
        });
    }

    private static bool Matches(string key, string? name) => key.Equals(name, StringComparison.OrdinalIgnoreCase);

    private static void Write(string value, Span<char> destination, ref int offset, ref int written) {
        if(written++ > 0) destination[offset++] = '&';
        value.AsSpan().CopyTo(destination[offset..]);
        offset += value.Length;
    }

    private static bool HasValidEscapes(ReadOnlySpan<char> value) {
        for(int i = 0; i < value.Length; i++) if(value[i] == '%') {
            if(i + 2 >= value.Length || !char.IsAsciiHexDigit(value[i + 1]) || !char.IsAsciiHexDigit(value[i + 2])) return false;
            i += 2;
        }
        return true;
    }

    private static string Encode(string value) {
        if(!value.AsSpan().ContainsAnyExcept(Unreserved)) return value;
        int length = 0;
        var remaining = value.AsSpan();
        while(!remaining.IsEmpty) {
            int reserved = remaining.IndexOfAnyExcept(Unreserved);
            if(reserved < 0) { length = checked(length + remaining.Length); break; }
            remaining = remaining[reserved..];
            if(Rune.DecodeFromUtf16(remaining, out var rune, out int consumed) != OperationStatus.Done)
                throw new ArgumentException("Malformed UTF-16 is not valid URI component data.", nameof(value));
            length = checked(length + reserved + rune.Utf8SequenceLength * 3);
            remaining = remaining[consumed..];
        }
        return string.Create(length, value, static (output, original) => {
            var text = original.AsSpan();
            Span<byte> bytes = stackalloc byte[4];
            int offset = 0;
            while(!text.IsEmpty) {
                int reserved = text.IndexOfAnyExcept(Unreserved);
                if(reserved < 0) { text.CopyTo(output[offset..]); break; }
                text[..reserved].CopyTo(output[offset..]); offset += reserved; text = text[reserved..];
                Rune.DecodeFromUtf16(text, out var rune, out int consumed);
                int count = rune.EncodeToUtf8(bytes);
                for(int i = 0; i < count; i++) {
                    output[offset++] = '%';
                    output[offset++] = Hex[bytes[i] >> 4];
                    output[offset++] = Hex[bytes[i] & 15];
                }
                text = text[consumed..];
            }
        });
    }

    private readonly record struct Pair(string Name, string Wire);
}
