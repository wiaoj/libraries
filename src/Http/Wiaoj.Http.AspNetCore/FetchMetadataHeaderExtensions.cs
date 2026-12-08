using Microsoft.AspNetCore.Http;

namespace Wiaoj.Http.AspNetCore;

/// <summary>Reads Fetch Metadata fields from uncombined ASP.NET Core header values.</summary>
public static class FetchMetadataHeaderExtensions {
    public static HttpHeaderReadResult<FetchSite> ReadFetchSite(this IHeaderDictionary headers) =>
        ReadFetchSite(headers, HttpInputLimits.Unlimited);

    public static HttpHeaderReadResult<FetchSite> ReadFetchSite(this IHeaderDictionary headers, HttpInputLimits limits) =>
        FetchMetadataHeaderReader.ReadSite(Lines(headers, "Sec-Fetch-Site"), limits);

    public static HttpHeaderReadResult<FetchMode> ReadFetchMode(this IHeaderDictionary headers) =>
        ReadFetchMode(headers, HttpInputLimits.Unlimited);

    public static HttpHeaderReadResult<FetchMode> ReadFetchMode(this IHeaderDictionary headers, HttpInputLimits limits) =>
        FetchMetadataHeaderReader.ReadMode(Lines(headers, "Sec-Fetch-Mode"), limits);

    public static HttpHeaderReadResult<FetchDestination> ReadFetchDestination(this IHeaderDictionary headers) =>
        ReadFetchDestination(headers, HttpInputLimits.Unlimited);

    public static HttpHeaderReadResult<FetchDestination> ReadFetchDestination(this IHeaderDictionary headers, HttpInputLimits limits) =>
        FetchMetadataHeaderReader.ReadDestination(Lines(headers, "Sec-Fetch-Dest"), limits);

    public static HttpHeaderReadResult<bool> ReadFetchUser(this IHeaderDictionary headers) =>
        ReadFetchUser(headers, HttpInputLimits.Unlimited);

    public static HttpHeaderReadResult<bool> ReadFetchUser(this IHeaderDictionary headers, HttpInputLimits limits) =>
        FetchMetadataHeaderReader.ReadUser(Lines(headers, "Sec-Fetch-User"), limits);

    private static IEnumerable<string?>? Lines(IHeaderDictionary headers, string name) {
        ArgumentNullException.ThrowIfNull(headers);
        if(!headers.TryGetValue(name, out var values))
            return null;

        return values;
    }
}
