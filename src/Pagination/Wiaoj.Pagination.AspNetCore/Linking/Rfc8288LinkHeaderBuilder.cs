using Wiaoj.Pagination.AspNetCore.Compatibility;
using Wiaoj.Preconditions;
using Wiaoj.Preconditions.Exceptions;

namespace Wiaoj.Pagination.AspNetCore.Linking;

/// <summary>
/// Provides standard IANA relation type constants defined in RFC 8288 (Web Linking).
/// </summary>
public static class Rfc8288Relations {
    /// <summary>Refers to the first page in a pagination sequence.</summary>
    public const string First = "first";

    /// <summary>Refers to the immediately preceding page in a pagination sequence.</summary>
    public const string Prev = "prev";

    /// <summary>Refers to the immediately succeeding page in a pagination sequence.</summary>
    public const string Next = "next";

    /// <summary>Refers to the final page in a pagination sequence.</summary>
    public const string Last = "last";
}

/// <summary>
/// Provides utility methods for formatting standard RFC 8288 (Web Linking) HTTP <c>Link</c> header strings.
/// </summary>
/// <remarks>
/// <para>
/// Formats links according to the IANA standard link relations (<c>first</c>, <c>prev</c>, <c>next</c>, <c>last</c>).
/// The resulting header string can be set directly onto <c>HttpResponse.Headers.Link</c>.
/// </para>
/// </remarks>
public static class Rfc8288LinkHeaderBuilder {
    /// <summary>Selects offset-page relations and delegates their wire formatting to the internal paging formatter.</summary>
    public static string Build(PageMetadata metadata, Func<long, string> pageUriFactory) {
        Preca.ThrowIfNull(pageUriFactory);
        if(metadata.IsEmpty || metadata.TotalCount == 0) return string.Empty;
        string first = pageUriFactory(1);
        string? previous = metadata.HasPrevious ? pageUriFactory(metadata.Page - 1) : null;
        string? next = metadata.HasNext ? pageUriFactory(metadata.Page + 1) : null;
        string? last = metadata.TotalPages > 1 ? pageUriFactory(metadata.TotalPages) : null;
        return PagingLinkHeader.BuildPaging(first, previous, next, last) ?? string.Empty;
    }
    /// <summary>Selects available cursor directions and delegates their wire formatting to the internal paging formatter.</summary>
    public static string Build(CursorMetadata metadata, Func<CursorToken, CursorDirection, string> cursorUriFactory) {
        Preca.ThrowIfNull(cursorUriFactory);
        if(metadata.IsEmpty) return string.Empty;
        string? previous = metadata.HasPrevious && !metadata.StartCursor.IsEmpty ? cursorUriFactory(metadata.StartCursor, CursorDirection.Backward) : null;
        string? next = metadata.HasNext && !metadata.EndCursor.IsEmpty ? cursorUriFactory(metadata.EndCursor, CursorDirection.Forward) : null;
        return PagingLinkHeader.BuildPaging(null, previous, next, null) ?? string.Empty;
    }
}
