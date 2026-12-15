using Microsoft.AspNetCore.Http;
using Wiaoj.Preconditions;

namespace Wiaoj.Http.AspNetCore;

/// <summary>Reads Fetch Metadata fields from uncombined ASP.NET Core header values.</summary>
public static class FetchMetadataHeaderExtensions {
    public static HttpResult<FetchSite> ReadFetchSite(this IHeaderDictionary headers, HttpInputLimits? limits = null) =>
        FetchMetadataHeaderReader.ReadSite(Lines(headers, "Sec-Fetch-Site"), limits);

    public static HttpResult<FetchMode> ReadFetchMode(this IHeaderDictionary headers, HttpInputLimits? limits = null) =>
        FetchMetadataHeaderReader.ReadMode(Lines(headers, "Sec-Fetch-Mode"), limits);

    public static HttpResult<FetchDestination> ReadFetchDestination(this IHeaderDictionary headers, HttpInputLimits? limits = null) =>
        FetchMetadataHeaderReader.ReadDestination(Lines(headers, "Sec-Fetch-Dest"), limits);

    public static HttpResult<bool> ReadFetchUser(this IHeaderDictionary headers, HttpInputLimits? limits = null) =>
        FetchMetadataHeaderReader.ReadUser(Lines(headers, "Sec-Fetch-User"), limits);

    private static IEnumerable<string?>? Lines(IHeaderDictionary headers, string name) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        if(!headers.TryGetValue(name, out var values))
            return null;

        return values;
    }
}
