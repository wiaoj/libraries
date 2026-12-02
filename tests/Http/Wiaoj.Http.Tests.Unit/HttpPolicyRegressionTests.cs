namespace Wiaoj.Http.Tests.Unit;

public sealed class HttpPolicyRegressionTests {
    [Theory]
    [InlineData("en;q=0,en-US;q=1", "en", false)]
    [InlineData("en;q=0,en-US;q=1", "en-US", true)]
    [InlineData("*;q=0,tr;q=1", "tr", true)]
    [InlineData("*;q=0,tr;q=1", "en", false)]
    [InlineData("en;q=0,*;q=1", "en-US", false)]
    [InlineData("en;q=0,en;q=1", "en", false)]
    [InlineData("en;q=1,en;q=0", "en", false)]
    [InlineData("en;q=0,en-US;q=1", "en-GB", false)]
    public void Exclusions_survive_parsing_and_specificity(string header, string candidate, bool expected) {
        var ranges = AcceptLanguageHeader.Parse(header);
        Assert.Equal(expected, LanguageMatcher.IsAcceptable(candidate, ranges));
        Assert.Equal(expected, LanguageMatcher.TryNegotiate(ranges, new[] { candidate }, candidate, out _));
    }
    [Fact]
    public void Lookup_cannot_reintroduce_excluded_parent() {
        var ranges = AcceptLanguageHeader.Parse("en;q=0,en-US;q=1,tr;q=.5");
        Assert.True(LanguageMatcher.TryLookupBest(ranges, (IReadOnlyCollection<string>)new[] { "en", "tr" }, out var match));
        Assert.Equal("tr", match);
        Assert.False(LanguageMatcher.TryLookupBest(ranges, (IReadOnlySet<string>)new HashSet<string>(["en"]), out _));
    }
    [Fact]
    public void Lookup_continues_past_an_excluded_existing_candidate() {
        var ranges = AcceptLanguageHeader.Parse("en-US-u-ca-gregory, en-US;q=0, tr;q=0.5");
        string[] languages = ["en-US", "en", "tr"];
        Assert.True(LanguageMatcher.TryLookupBest(ranges, languages, out string collectionMatch));
        Assert.Equal("en", collectionMatch);
        IReadOnlySet<string> available = new HashSet<string>(languages, StringComparer.OrdinalIgnoreCase);
        Assert.True(LanguageMatcher.TryLookupBest(ranges, available, out string setMatch));
        Assert.Equal("en", setMatch);
    }
    [Fact]
    public void Wildcard_uses_explicit_default_and_does_not_override_exclusion() {
        Assert.True(LanguageMatcher.TryNegotiate(AcceptLanguageHeader.Parse("*"), new[] { "tr", "en" }, "en", out var match));
        Assert.Equal("en", match);
        Assert.False(LanguageMatcher.TryNegotiate(AcceptLanguageHeader.Parse("en;q=0,*"), new[] { "en" }, "en", out _));
        Assert.False(LanguageMatcher.TryNegotiate([], new[] { "tr" }, "en", out _));
    }
    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Every_duration_is_validated_at_construction_and_with(int value) {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CacheControl { MaxAge = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new CacheControl { SharedMaxAge = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new CacheControl { StaleWhileRevalidate = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => new CacheControl { StaleIfError = value });
        var valid = CacheControl.Public(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => valid with { MaxAge = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => valid with { SharedMaxAge = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => valid with { StaleWhileRevalidate = value });
        Assert.Throws<ArgumentOutOfRangeException>(() => valid with { StaleIfError = value });
        Assert.Equal(1, valid.MaxAge);
    }
    [Fact]
    public void Visibility_and_default_and_integer_boundaries_are_safe() {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CacheControl { Visibility = (CacheVisibility)99 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new CacheControl { Visibility = (CacheVisibility)(-1) });
        Assert.Equal("", default(CacheControl).ToString());
        Assert.Equal("max-age=0, s-maxage=2147483647", new CacheControl { MaxAge = 0, SharedMaxAge = int.MaxValue }.ToString());
        Assert.Equal(new CacheControl { MaxAge = 1 }, new CacheControl { MaxAge = 1 });
    }
    [Fact]
    public void Default_query_distinguishes_case_and_repeated_order() {
        KeyValuePair<string,string?>[] pairs = [new("a", "2"), new("A", "1"), new("a", "1")];
        Assert.Equal("A=1&a=2&a=1", QueryCanonical.Build(pairs));
        Assert.Equal("a=1&a=1&a=2", QueryCanonical.Build(pairs, QueryCanonicalOptions.CaseInsensitiveSorted));
        Assert.NotEqual(QueryCanonical.Build([new("id", "1")]), QueryCanonical.Build([new("ID", "1")]));
        Assert.NotEqual(QueryCanonical.Build([new("a", "1"), new("a", "2")]), QueryCanonical.Build([new("a", "2"), new("a", "1")]));
    }
    [Theory]
    [InlineData(QueryNullValueHandling.Empty, "a=&a=")]
    [InlineData(QueryNullValueHandling.KeyOnly, "a&a=")]
    [InlineData(QueryNullValueHandling.Omit, "a=")]
    public void Null_and_empty_values_follow_explicit_policy(QueryNullValueHandling handling, string expected) {
        Assert.Equal(expected, QueryCanonical.Build([new("a", null), new("a", "")], new QueryCanonicalOptions() { NullValues = handling }));
    }
    [Fact]
    public void Query_encoding_prevents_separator_collisions_and_preserves_unicode() {
        Assert.Equal("%C4%B0=%C3%BC%26%3D%2B%20%25", QueryCanonical.Build([new("İ", "ü&=+ %")]));
        Assert.NotEqual(QueryCanonical.Build([new("a", "x&b=y")]), QueryCanonical.Build([new("a", "x"),new("b", "y")]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new QueryCanonicalOptions { NullValues = (QueryNullValueHandling)99 });
    }
    [Fact]
    public void Limits_count_invalid_elements_before_allocating_results() {
        Assert.Single(AcceptLanguageHeader.Parse("en", new(2,1)));
        Assert.Throws<ArgumentException>(() => AcceptLanguageHeader.Parse("en", new(1,1)));
        Assert.Throws<ArgumentException>(() => AcceptLanguageHeader.Parse("?,en", new(10,1)));
        Assert.Throws<ArgumentException>(() => AcceptLanguageHeader.Parse(",,en", new(10,1)));
        Assert.Single(EntityTag.ParseList("\"a\"", new HttpInputLimits(3,1)));
        Assert.Throws<ArgumentException>(() => EntityTag.ParseList("?,\"a\"", new HttpInputLimits(20,1)));
        Assert.Throws<ArgumentException>(() => EntityTag.ParseList("\"a\"", new HttpInputLimits(2,1)));
        Assert.Equal("a=b", QueryCanonical.Build([new("a", "b")], limits: new HttpInputLimits(2,1)));
        Assert.Throws<ArgumentException>(() => QueryCanonical.Build([new("a", "bb")], limits: new HttpInputLimits(2,1)));
        Assert.Throws<ArgumentException>(() => QueryCanonical.Build([new("a", null),new("b", null)], new QueryCanonicalOptions() { NullValues = QueryNullValueHandling.Omit }, new(10,1)));
        Assert.Empty(AcceptLanguageHeader.Parse("", new(0,0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HttpInputLimits(-1,1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HttpInputLimits(1,-1));
    }
    [Fact]
    public void Empty_key_only_pair_still_occupies_a_query_position() {
        Assert.Equal("&a=b", QueryCanonical.Build([new("",null),new("a","b")],new QueryCanonicalOptions() { NullValues = QueryNullValueHandling.KeyOnly }));
        Assert.Equal("&", QueryCanonical.Build([new("",null),new("",null)],new QueryCanonicalOptions() { NullValues = QueryNullValueHandling.KeyOnly }));
    }
    [Fact]
    public void Entity_list_item_limit_counts_trailing_empty_elements_and_wildcard() {
        Assert.Throws<ArgumentException>(() => EntityTag.ParseList("\"a\",",new HttpInputLimits(20,1)));
        Assert.Throws<ArgumentException>(() => EntityTag.ParseList("*",new HttpInputLimits(1,0)));
    }
    [Fact]
    public void Query_policy_combinations_agree_with_reference_for_3600_seeded_inputs() {
        var random = new Random(20261202);
        string[] atoms = ["", "a", "A", "a-", "a0", "ü", "İ", "&=", "%", "😀", "+ "];
        foreach(bool lowercase in new[] { false,true })
        foreach(bool sortValues in new[] { false,true })
        foreach(var nullHandling in Enum.GetValues<QueryNullValueHandling>()) {
            var options = new QueryCanonicalOptions { LowercaseKeys = lowercase, SortValues = sortValues, NullValues = nullHandling };
            for(int sample=0;sample<300;sample++) {
                var pairs = Enumerable.Range(0,random.Next(0,60)).Select(_ => new KeyValuePair<string,string?>(atoms[random.Next(atoms.Length)],random.Next(4)==0 ? null : atoms[random.Next(atoms.Length)])).ToArray();
                var encoded = pairs.Where(p => p.Value is not null || nullHandling != QueryNullValueHandling.Omit)
                    .Select(p => new { Key = Uri.EscapeDataString(lowercase ? p.Key.ToLowerInvariant() : p.Key), Value = p.Value is null && nullHandling == QueryNullValueHandling.KeyOnly ? "" : "="+Uri.EscapeDataString(p.Value ?? "") });
                var ordered = sortValues ? encoded.OrderBy(p => p.Key+p.Value,StringComparer.Ordinal) : encoded.OrderBy(p => p.Key,StringComparer.Ordinal);
                Assert.Equal(string.Join('&',ordered.Select(p => p.Key+p.Value)),QueryCanonical.Build(pairs,options));
            }
        }
    }
    [Fact]
    public void Default_ranges_and_bounded_null_entity_list_are_safe() {
        Assert.True(LanguageMatcher.IsAcceptable("en",[default]));
        Assert.True(LanguageMatcher.IsAcceptable(string.Empty,[default]));
        Assert.Empty(EntityTag.ParseList(null,new HttpInputLimits(0,0)));
    }
    [Fact]
    public void Cache_control_deconstruction_preserves_the_positional_contract() {
        var original = new CacheControl(CacheVisibility.Private,0,1,2,3,true,true,true,true);
        var (visibility,max,shared,revalidate,error,must,noCache,noStore,immutable) = original;
        Assert.Equal((CacheVisibility.Private,(int?)0,(int?)1,(int?)2,(int?)3,true,true,true,true),
            (visibility,max,shared,revalidate,error,must,noCache,noStore,immutable));
    }
    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NaN)]
    [InlineData(-1d)]
    [InlineData(2d)]
    public void Manually_constructed_invalid_quality_cannot_select_a_language(double quality) {
        AcceptLanguageRange[] ranges = [new("en",quality)];
        Assert.False(LanguageMatcher.TryLookupBest(ranges,(IReadOnlyCollection<string>)new[] {"en"},out _));
        Assert.False(LanguageMatcher.TryLookupBest(ranges,(IReadOnlySet<string>)new HashSet<string>(["en"]),out _));
    }
}
