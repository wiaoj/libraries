using Microsoft.AspNetCore.Http;

namespace Wiaoj.Http.AspNetCore;

public static class QueryCollectionExtensions {
    /// <summary>Flattens parsed values without LINQ closures, then uses the core's escaped canonical representation.</summary>
    public static string ToCanonicalQuery(this IQueryCollection query) => ToCanonicalQuery(query,QueryCanonicalOptions.Default,HttpInputLimits.Unlimited);
    public static string ToCanonicalQuery(this IQueryCollection query, QueryCanonicalOptions options) => ToCanonicalQuery(query,options,HttpInputLimits.Unlimited);
    public static string ToCanonicalQuery(this IQueryCollection query, HttpInputLimits limits) => ToCanonicalQuery(query,QueryCanonicalOptions.Default,limits);
    public static string ToCanonicalQuery(this IQueryCollection query, QueryCanonicalOptions options, HttpInputLimits limits) {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(limits);
        return query.Count==0 ? string.Empty : QueryCanonical.Build(Flatten(query),options,limits);
    }
    public static HttpParseStatus TryToCanonicalQuery(this IQueryCollection query, out string result) => TryToCanonicalQuery(query,out result,QueryCanonicalOptions.Default,HttpInputLimits.Unlimited);
    public static HttpParseStatus TryToCanonicalQuery(this IQueryCollection query, out string result, QueryCanonicalOptions options) => TryToCanonicalQuery(query,out result,options,HttpInputLimits.Unlimited);
    public static HttpParseStatus TryToCanonicalQuery(this IQueryCollection query, out string result, HttpInputLimits limits) => TryToCanonicalQuery(query,out result,QueryCanonicalOptions.Default,limits);
    public static HttpParseStatus TryToCanonicalQuery(this IQueryCollection query, out string result, QueryCanonicalOptions options, HttpInputLimits limits) {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(limits);
        if(query.Count==0) { result=string.Empty; return HttpParseStatus.Success; }
        return QueryCanonical.TryBuild(Flatten(query),out result,options,limits);
    }
    private static IEnumerable<KeyValuePair<string, string?>> Flatten(IQueryCollection query) {
        foreach(var pair in query) {
            var values = pair.Value;
            for(int i = 0; i < values.Count; i++) yield return new(pair.Key, values[i]);
        }
    }
}
