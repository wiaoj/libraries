using Wiaoj.Http;
using Wiaoj.Querying.Parsers;

#pragma warning disable IDE0130 // Keep the extension in the public Wiaoj.Querying namespace.
namespace Wiaoj.Querying;
#pragma warning restore IDE0130

/// <summary>Formats a query request for the GET query-string grammar.</summary>
public static class QueryRequestUrlExtensions {
    /// <summary>
    /// Returns a percent-encoded query string with a leading <c>?</c>, or an empty string for an empty request.
    /// The result can be appended to a request path that has no query or fragment.
    /// </summary>
    /// <param name="request">The search, sort and filter terms to encode.</param>
    /// <returns>The query string to send to the server.</returns>
    /// <exception cref="ArgumentException">
    /// A sort or filter cannot be represented without change in the GET grammar, or repeated occurrences of a key are not adjacent with identical spelling.
    /// </exception>
    /// <remarks>This does not validate endpoint schemas or alter <see cref="QueryRequest.ToString"/>.</remarks>
    public static string ToQueryString(this QueryRequest request) {
        if(request.IsEmpty) {
            return string.Empty;
        }

        IReadOnlyList<FilterConditionNode> filters = request.Filters;
        int count = checked(filters.Count + (request.Q.IsEmpty ? 0 : 1) + (request.Sort.IsEmpty ? 0 : 1));
        QueryParameter[] parameters = new QueryParameter[count];
        int index = 0;

        if(!request.Q.IsEmpty) {
            parameters[index++] = new(QuerySyntax.Parameters.Q, request.Q.Value);
        }

        if(!request.Sort.IsEmpty) {
            string sort = request.Sort.ToString();
            if(!Sort.TryParse(sort, out Sort parsed) || !parsed.Equals(request.Sort)) {
                throw new ArgumentException("The sort cannot be represented in the GET query grammar.", nameof(request));
            }

            parameters[index++] = new(QuerySyntax.Parameters.Sort, sort);
        }

        HashSet<string>? keys = filters.Count > 1 ? new(StringComparer.OrdinalIgnoreCase) : null;
        string? previousKey = null;
        foreach(FilterConditionNode filter in filters) {
            if(filter.IsEmpty || filter.Field.AsSpan().IndexOfAny("[]=") >= 0 ||
                (filter.IsUnary ? filter.RawValue is not null :
                    filter.RawValue is not { } value || value.AsSpan().Trim().Length != value.Length)) {
                throw new ArgumentException("A filter cannot be represented in the GET query grammar.", nameof(request));
            }

            string token = QuerySyntax.GetOperatorToken(filter.Operator);
            string key = $"{filter.Field}{QuerySyntax.OpenBracket}{token}{QuerySyntax.CloseBracket}";
            // ASP.NET groups keys case-insensitively. Only an adjacent, identically spelled run round-trips as-is.
            if(keys is not null && !string.Equals(key, previousKey, StringComparison.Ordinal) && !keys.Add(key)) {
                throw new ArgumentException("Repeated filter keys must be adjacent and use identical spelling.", nameof(request));
            }
            previousKey = key;

            parameters[index++] = new(key, filter.RawValue);
        }

        return QuerySyntax.QueryStart + HttpQuery.Create(parameters).ToString();
    }
}
