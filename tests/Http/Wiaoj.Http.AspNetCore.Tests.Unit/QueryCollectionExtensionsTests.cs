using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class QueryCollectionExtensionsTests {
    [Fact]
    public void Empty_query_produces_empty_string()
        => Assert.Equal("", new QueryCollection().ToCanonicalQuery(QueryCanonicalOptions.CaseInsensitiveSorted));

    [Fact]
    public void Query_collection_flattens_multivalues_and_preserves_key_only_values() {
        var query = new QueryCollection(new Dictionary<string, StringValues> {
            ["Size"] = "2", ["PAGE"] = new StringValues(["3", "1"]),
            ["absent"] = StringValues.Empty, ["empty"] = ""
        });
        Assert.Equal("absent=&empty=&page=1&page=3&size=2", query.ToCanonicalQuery(QueryCanonicalOptions.CaseInsensitiveSorted));
    }

    [Fact]
    public void Adapter_preserves_core_normalization_and_sorting() {
        IQueryCollection query = new QueryCollection(new Dictionary<string, StringValues> {
            ["LANG"] = "tr-TR", ["Page"] = new StringValues(["2", "1"])
        });
        KeyValuePair<string, string?>[] flattened = [new("LANG", "tr-TR"), new("Page", "2"), new("Page", "1")];
        Assert.Equal(QueryCanonical.Build(flattened, QueryCanonicalOptions.CaseInsensitiveSorted), query.ToCanonicalQuery(QueryCanonicalOptions.CaseInsensitiveSorted));
    }
}
