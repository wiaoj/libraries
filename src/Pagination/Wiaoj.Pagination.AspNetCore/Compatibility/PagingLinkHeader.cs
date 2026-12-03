// Temporary .NET 10 copy of LinkHeader.BuildPaging. See libraries#301.
using System.Buffers;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Pagination.AspNetCore.Compatibility;

/// <summary>Validated Link header formatting for paging relationships.</summary>
internal static class PagingLinkHeader {
    private const string TargetPrefix = "<";
    private const string RelationPrefix = ">; rel=\"";
    private const int StackCapacity = 256;
    private static readonly SearchValues<char> UnsafeUri = SearchValues.Create("<>\"\\");

    private const string RelFirst = "first", RelNext = "next", RelPrev = "prev", RelLast = "last";

    internal static string? BuildPaging(string? firstUri, string? previousUri, string? nextUri, string? lastUri) {
        int length = 0, count = 0;
        Count(firstUri, RelFirst, ref length, ref count);
        Count(previousUri, RelPrev, ref length, ref count);
        Count(nextUri, RelNext, ref length, ref count);
        Count(lastUri, RelLast, ref length, ref count);
        if(count == 0) return null;
        length = checked(length + (count - 1) * 2);
        using var buffer = new ValueBuffer<char>(length, stackalloc char[StackCapacity]);
        Span<char> destination = buffer.Span;
        int written = 0;
        Append(destination, ref written, firstUri, RelFirst);
        Append(destination, ref written, previousUri, RelPrev);
        Append(destination, ref written, nextUri, RelNext);
        Append(destination, ref written, lastUri, RelLast);
        return new string(destination);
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
        if(offset > 0) { destination[offset++] = ','; destination[offset++] = ' '; }
        Write(destination, ref offset, uri, rel);
    }
    private static void Write(Span<char> destination, ref int offset, string uri, string rel) {
        destination[offset++] = '<';
        uri.AsSpan().CopyTo(destination[offset..]); offset += uri.Length;
        RelationPrefix.AsSpan().CopyTo(destination[offset..]); offset += RelationPrefix.Length;
        rel.AsSpan().CopyTo(destination[offset..]); offset += rel.Length;
        destination[offset++] = '"';
    }
}
