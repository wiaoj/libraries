using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Wiaoj.Http;

namespace Wiaoj.Pagination.Client;

/// <summary>Follows the server's RFC 8288 next-page links without interpreting its cursor.</summary>
public static class HttpClientPaginationExtensions {
    private const int DefaultMaxPages = 100;
    private static readonly HttpInputLimits LinkLimits = new(maxCharacters: 16 * 1024, maxItems: 64);

    /// <summary>Reads successive JSON pages, one response at a time, until there is no next link.</summary>
    /// <typeparam name="TPage">The caller's JSON page model.</typeparam>
    /// <param name="client">The HTTP client. Disable automatic redirects if the client carries credentials or must enforce an origin boundary.</param>
    /// <param name="firstPage">An absolute HTTP(S) URI, or a URI relative to the client's base address.</param>
    /// <param name="pageType">JSON type metadata for one page.</param>
    /// <param name="maxPages">Maximum pages to read before rejecting a further next link.</param>
    /// <param name="cancellationToken">Cancels requests and JSON reads.</param>
    /// <returns>A lazy sequence that owns and disposes each response, but not the HTTP client.</returns>
    /// <exception cref="ArgumentException">The first page is not a usable HTTP(S) URI.</exception>
    /// <exception cref="HttpRequestException">A request failed, or a next link is malformed, ambiguous, repeated, or outside the original origin.</exception>
    /// <exception cref="JsonException">A page does not contain a non-null JSON value of the expected type.</exception>
    public static IAsyncEnumerable<TPage> PagesAsync<TPage>(
        this HttpClient client,
        Uri firstPage,
        JsonTypeInfo<TPage> pageType,
        int maxPages = DefaultMaxPages,
        CancellationToken cancellationToken = default) {

        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(firstPage);
        ArgumentNullException.ThrowIfNull(pageType);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPages);

        Uri? start = firstPage.IsAbsoluteUri ? firstPage :
            client.BaseAddress is { } address && Uri.TryCreate(address, firstPage, out Uri? resolved) ? resolved : null;
        if(start is null || !IsUsable(start)) {
            throw new ArgumentException("An HTTP(S) URI without credentials or a fragment is required.", nameof(firstPage));
        }

        return ReadPagesAsync(client, start, pageType, maxPages, cancellationToken);
    }

    private static async IAsyncEnumerable<TPage> ReadPagesAsync<TPage>(
        HttpClient client, Uri start, JsonTypeInfo<TPage> pageType, int maxPages,
        [EnumeratorCancellation] CancellationToken cancellationToken) {
        HashSet<Uri> visited = [];
        Uri? next = start;
        int remaining = maxPages;

        while(next is { } current) {
            cancellationToken.ThrowIfCancellationRequested();
            if(remaining-- == 0) {
                throw new HttpRequestException("The pagination page limit was reached.");
            }
            if(!visited.Add(current)) {
                throw new HttpRequestException("The pagination next link repeats a page.");
            }

            TPage page;
            using(HttpResponseMessage response = await client.GetAsync(
                current, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false)) {
                response.EnsureSuccessStatusCode();
                Uri representation = response.RequestMessage?.RequestUri ?? current;
                if(!IsUsable(representation) || !IsSameOrigin(start, representation)) {
                    throw new HttpRequestException("The pagination response came from a different origin.");
                }
                if(representation != current && !visited.Add(representation)) {
                    throw new HttpRequestException("The pagination response repeats a page.");
                }

                next = ReadNext(response, representation, start);
                page = await response.Content.ReadFromJsonAsync(pageType, cancellationToken).ConfigureAwait(false)
                    ?? throw new JsonException("A pagination page cannot be null.");
            }
            yield return page;
        }
    }

    private static Uri? ReadNext(HttpResponseMessage response, Uri representation, Uri origin) {
        HttpHeaderReadResult<LinkReadResult> links = response.Headers.ReadLinks(LinkLimits, HttpParseMode.Strict);
        if(!links.IsPresent) {
            return null;
        }
        if(!links.HasValue) {
            throw new HttpRequestException("The pagination Link header could not be read.");
        }

        Uri? next = null;
        foreach(HttpLink link in links.Value) {
            if(!link.ContainsRelation("next")) {
                continue;
            }
            if(link.Anchor is { } anchor &&
                (!Uri.TryCreate(representation, anchor, out Uri? context) ||
                    !string.Equals(context.AbsoluteUri, representation.AbsoluteUri, StringComparison.Ordinal))) {
                // This relation belongs to another context, not the current page.
                continue;
            }

            if(next is not null) {
                throw new HttpRequestException("The pagination response contains more than one next link.");
            }
            if(!Uri.TryCreate(representation, link.Target, out Uri? target) ||
                !IsUsable(target) || !IsSameOrigin(origin, target)) {
                throw new HttpRequestException("The pagination next link must stay on the original HTTP(S) origin.");
            }
            next = target;
        }
        return next;
    }

    private static bool IsUsable(Uri uri) => uri.IsAbsoluteUri &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;

    private static bool IsSameOrigin(Uri first, Uri candidate) =>
        first.Port == candidate.Port &&
        string.Equals(first.Scheme, candidate.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(first.IdnHost, candidate.IdnHost, StringComparison.OrdinalIgnoreCase);
}
