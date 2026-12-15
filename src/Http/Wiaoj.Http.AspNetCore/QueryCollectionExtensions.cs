using Microsoft.AspNetCore.Http;
using Wiaoj.Preconditions;

namespace Wiaoj.Http.AspNetCore;

public static class QueryCollectionExtensions {
    public static string ToCanonicalQuery(this IQueryCollection query, QueryCanonicalOptions? options = null, HttpInputLimits? limits = null) {
        Preca.ThrowIfNull(query, static () => new ArgumentNullException(nameof(query)));
        return query.Count == 0 ? string.Empty : QueryCanonical.Build(Flatten(query), options ?? QueryCanonicalOptions.Default, limits ?? HttpInputLimits.Unlimited);
    }
    public static bool TryToCanonicalQuery(this IQueryCollection query, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out string result, QueryCanonicalOptions? options = null, HttpInputLimits? limits = null) =>
        ReadCanonicalQuery(query, options, limits).TryGetValue(out result!);
    public static HttpResult<string> ReadCanonicalQuery(this IQueryCollection query, QueryCanonicalOptions? options = null, HttpInputLimits? limits = null) {
        Preca.ThrowIfNull(query, static () => new ArgumentNullException(nameof(query)));
        if(query.Count == 0) return HttpResult<string>.Success(string.Empty);
        var status = QueryCanonical.TryBuild(Flatten(query), out var result, options ?? QueryCanonicalOptions.Default, limits ?? HttpInputLimits.Unlimited);
        return new(status, result);
    }
    private static IEnumerable<KeyValuePair<string, string?>> Flatten(IQueryCollection query) {
        foreach(var pair in query) {
            if(pair.Value.Count == 0) yield return new(pair.Key, null);
            else for(int i = 0; i < pair.Value.Count; i++) yield return new(pair.Key, pair.Value[i]);
        }
    }
}
