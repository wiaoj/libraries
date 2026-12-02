using System.Globalization;

namespace Wiaoj.Http.Tests.Unit;

public sealed class QueryCanonicalTests {
    internal static string Build(params (string Key, string? Value)[] pairs)
        => QueryCanonical.Build(pairs.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value)), QueryCanonicalOptions.CaseInsensitiveSorted);

    [Fact]
    public void Empty_input_and_query_produce_empty_string() {
        Assert.Equal("", Build());
    }

    [Fact]
    public void Keys_are_lowercased_and_pairs_sorted_ordinally_but_values_preserved() {
        Assert.Equal("lang=tr-TR&page=1&size=2", Build(("Size", "2"), ("PAGE", "1"), ("Lang", "tr-TR")));
        Assert.Equal("a=1&a=10&a=2", Build(("a", "2"), ("a", "10"), ("A", "1")));
        Assert.Equal("a=A&a=a", Build(("a", "a"), ("a", "A")));
        Assert.Equal("a=1&a=1", Build(("a", "1"), ("a", "1")));
        Assert.Equal("a=", Build(("a", null)));
        Assert.Equal("=x", Build(("", "x")));
    }

    [Fact]
    public void Binding_case_rules_do_not_depend_on_turkish_current_culture() {
        var before = CultureInfo.CurrentCulture;
        try {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Assert.Equal("id=I&size=2", Build(("SIZE", "2"), ("ID", "I")));
        } finally {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Every_permutation_of_distinct_pairs_has_same_canonical_form() {
        (string, string?)[] pairs = [("Z", "3"), ("a", "2"), ("B", "1")];
        foreach(var a in pairs)
            foreach(var b in pairs.Where(p => p != a))
                foreach(var c in pairs.Where(p => p != a && p != b))
                    Assert.Equal("a=2&b=1&z=3", Build(a, b, c));
    }
}
