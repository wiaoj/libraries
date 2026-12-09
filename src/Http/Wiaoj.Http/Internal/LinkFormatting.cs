using Wiaoj.Http.Internal;
using System.Buffers;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http;

/// <summary>Validated Link header formatting for paging relationships.</summary>
internal static class LinkFormatting {
    private const string TargetPrefix = "<";
    private const string RelationPrefix = ">; rel=\"";
    private const int StackCapacity = 256;
    private static readonly SearchValues<char> UnsafeUri = SearchValues.Create("<>\"\\");
    private static readonly SearchValues<char> UnsafeRelation = SearchValues.Create("\"\\");
    public const string RelFirst = "first", RelNext = "next", RelPrev = "prev", RelLast = "last";
    public static string? BuildPaging(string? nextUri, string? previousUri) => BuildPaging(null, previousUri, nextUri, null);
    public static string? BuildPaging(string? firstUri, string? previousUri, string? nextUri, string? lastUri) {
        int length = 0, count = 0;
        Count(firstUri, RelFirst, ref length, ref count);
        Count(previousUri, RelPrev, ref length, ref count);
        Count(nextUri, RelNext, ref length, ref count);
        Count(lastUri, RelLast, ref length, ref count);
        if(count == 0) return null;
        length = checked(length + (count - 1) * HttpSyntax.ListDelimiter.Length);
        using var buffer = new ValueBuffer<char>(length, stackalloc char[StackCapacity]);
        Span<char> destination = buffer.Span;
        int written = 0;
        Append(destination, ref written, firstUri, RelFirst);
        Append(destination, ref written, previousUri, RelPrev);
        Append(destination, ref written, nextUri, RelNext);
        Append(destination, ref written, lastUri, RelLast);
        return new string(destination);
    }
    public static string Format(string uri, string rel) {
        int length = GetFormattedLength(uri, rel);
        return string.Create(length, (uri,rel), static (destination,state) => {
            int offset = 0;
            Write(destination, ref offset, state.uri, state.rel);
        });
    }
    public static int GetFormattedLength(string uri, string rel) {
        ValidateUri(uri);
        ArgumentException.ThrowIfNullOrWhiteSpace(rel);
        if(ContainsOutsidePrintableAscii(rel, ' ') || rel.AsSpan().ContainsAny(UnsafeRelation)) throw new ArgumentException("Invalid Link relation.", nameof(rel));
        return checked(uri.Length + rel.Length + TargetPrefix.Length + RelationPrefix.Length + 1);
    }
    public static bool TryFormat(string uri, string rel, Span<char> destination, out int charsWritten) {
        charsWritten = 0;
        int length = GetFormattedLength(uri, rel);
        if(destination.Length < length) return false;
        Write(destination, ref charsWritten, uri, rel);
        return true;
    }
    public static bool TryFormatPaging(string? firstUri, string? previousUri, string? nextUri, string? lastUri, Span<char> destination, out int charsWritten) {
        charsWritten = 0;
        int length = 0, count = 0;
        Count(firstUri, RelFirst, ref length, ref count);
        Count(previousUri, RelPrev, ref length, ref count);
        Count(nextUri, RelNext, ref length, ref count);
        Count(lastUri, RelLast, ref length, ref count);
        if(count == 0) return true;
        length = checked(length + (count - 1) * HttpSyntax.ListDelimiter.Length);
        if(destination.Length < length) return false;
        Append(destination, ref charsWritten, firstUri, RelFirst);
        Append(destination, ref charsWritten, previousUri, RelPrev);
        Append(destination, ref charsWritten, nextUri, RelNext);
        Append(destination, ref charsWritten, lastUri, RelLast);
        return true;
    }
    private static void ValidateUri(string uri) {
        ArgumentNullException.ThrowIfNull(uri);
        if(uri.Length == 0 || ContainsOutsidePrintableAscii(uri, '!') || uri.AsSpan().ContainsAny(UnsafeUri)) throw new ArgumentException("Invalid Link target; percent-encode unsafe URI characters.", nameof(uri));
    }
    private static bool ContainsOutsidePrintableAscii(ReadOnlySpan<char> value, char minimum) {
        foreach(char c in value) if(c < minimum || c > '~') return true;
        return false;
    }
    private static void Count(string? uri, string rel, ref int length, ref int count) {
        if(string.IsNullOrEmpty(uri)) return;
        ValidateUri(uri);
        length = checked(length + uri.Length + rel.Length + TargetPrefix.Length + RelationPrefix.Length + 1);
        count++;
    }
    private static void Append(Span<char> destination, ref int offset, string? uri, string rel) {
        if(string.IsNullOrEmpty(uri)) return;
        if(offset > 0) { destination[offset++] = HttpSyntax.ListSeparator; destination[offset++] = HttpSyntax.Space; }
        Write(destination, ref offset, uri, rel);
    }
    private static void Write(Span<char> destination, ref int offset, string uri, string rel) {
        destination[offset++] = '<';
        uri.AsSpan().CopyTo(destination[offset..]); offset += uri.Length;
        RelationPrefix.AsSpan().CopyTo(destination[offset..]); offset += RelationPrefix.Length;
        rel.AsSpan().CopyTo(destination[offset..]); offset += rel.Length;
        destination[offset++] = HttpSyntax.Quote;
    }
    internal static void WriteValidated(Span<char> destination, string uri, string relation) {
        int offset = 0;
        Write(destination, ref offset, uri, relation);
    }
}
