using System.Net.Http;

namespace Wiaoj.Http.Tests.Unit;

public sealed class PublicApiTests {
    [Fact]
    public void Default_and_failed_reads_never_expose_a_value() {
        var absent = default(HttpReadResult<EntityTag>);
        Assert.Equal(HttpReadStatus.Absent, absent.Status);
        Assert.False(absent.IsPresent);
        Assert.False(absent.TryGetValue(out _));
        Assert.Throws<InvalidOperationException>(() => absent.Value);
        var invalid = EntityTag.Read("bad");
        Assert.True(invalid.IsPresent);
        Assert.Equal(HttpReadStatus.Invalid, invalid.Status);
        Assert.False(invalid.HasValue);
        Assert.Throws<FormatException>(() => invalid.GetValueOrThrow());
    }
    [Fact]
    public void Cache_read_exposes_known_values_without_discarding_extensions_or_qualified_fields() {
        var value = CacheControl.Parse("private=\"Set-Cookie\", max-age=60, custom=\"a,b\"");
        Assert.Equal(CacheVisibility.Private, value.Visibility);
        Assert.Equal(60, value.MaxAge);
        Assert.Equal(TimeSpan.FromMinutes(1), value.ReadDuration("max-age").Value);
        Assert.Equal(3, value.Directives.Count);
        Assert.Equal("Set-Cookie", value.Directives[0].Value);
        Assert.Contains("custom=\"a,b\"", value.ToString());
        Assert.Equal(HttpReadStatus.Absent, value.ReadDuration("s-maxage").Status);
    }
    [Fact]
    public void Cache_edits_preserve_other_directives_and_replace_only_the_selected_field() {
        var original = CacheControl.Parse("private=\"Set-Cookie\", max-age=60, stale-if-error=30, custom=yes");
        var edited = original with { MaxAge = 120 };
        Assert.Equal(60, original.MaxAge);
        Assert.Equal(120, edited.MaxAge);
        Assert.Equal(30, edited.StaleIfError);
        Assert.Equal("Set-Cookie", edited.Directives[0].Value);
        Assert.Contains("custom=\"yes\"", edited.ToString());
        Assert.Equal(1, edited.Directives.Count(d => d.Name == "max-age"));
        Assert.DoesNotContain("custom", edited.WithoutDirective("custom").ToString());
        Assert.Contains("custom=\"new\"", edited.WithDirective(new("custom", "new")).ToString());
        var publicValue = edited with { Visibility = CacheVisibility.Public };
        Assert.DoesNotContain("private", publicValue.ToString());
        Assert.Equal(CacheVisibility.Public, publicValue.Visibility);
    }
    [Fact]
    public void Cache_large_duration_is_retained_and_typed_duration_reports_its_range() {
        var value = CacheControl.Parse("max-age=2147483648, custom=yes");
        Assert.Equal(TimeSpan.FromSeconds(2147483648L), value.ReadDuration("max-age").Value);
        Assert.Contains("2147483648", value.ToString());
        var huge = CacheControl.Parse("max-age=999999999999999999999999999999");
        Assert.Equal(HttpReadStatus.Unsupported, huge.ReadDuration("max-age").Status);
        Assert.Contains("999999999999999999999999999999", huge.ToString());
        Assert.Equal("private, max-age=60", CacheControl.Private(TimeSpan.FromMinutes(1)).ToString());
    }
    [Fact]
    public void Link_read_and_write_use_the_same_model_and_recovery_is_explicit() {
        var header = LinkHeader.Create(HttpLink.Create("/next", "next"));
        var parsed = LinkHeader.Parse(header.ToString());
        Assert.Equal("/next", parsed[0].Target);
        Assert.Equal(HttpReadStatus.Invalid, LinkHeader.Read(header + ", broken").Status);
        var recovered = LinkHeader.Read(header + ", broken", mode: HttpParseMode.Tolerant);
        Assert.Single(recovered.Value);
        Assert.True(recovered.Diagnostics.HasRecovery);
        Assert.Equal(1, recovered.Diagnostics.InvalidItems);
        Assert.False(LinkHeader.TryParse("broken", out _));
        Assert.Empty(LinkHeader.Parse(""));
    }
    [Fact]
    public void Language_catalog_owns_negotiation_and_preserves_exclusions() {
        var catalog = LanguageCatalog.Create("en", "tr", "zh-Hant");
        var language = AcceptLanguage.Parse("tr-TR, en;q=0");
        Assert.Equal("tr", catalog.Negotiate(language, "en").Language);
        Assert.Equal(LanguageSelectionStatus.NotAcceptable, catalog.Negotiate(AcceptLanguage.Parse("*;q=0"), "en").Status);
        Assert.Equal(LanguageSelectionStatus.LimitExceeded, catalog.Negotiate("tr,en", "en", new(100,1)).Status);
        Assert.Equal(HttpReadStatus.Invalid, AcceptLanguage.Read("tr, broken!@#").Status);
        Assert.Equal(1, AcceptLanguage.Read("tr, broken!@#", mode:HttpParseMode.Tolerant).Diagnostics.InvalidItems);
    }
    [Theory]
    [InlineData("GET", HttpPreconditionOutcome.NotModified)]
    [InlineData("HEAD", HttpPreconditionOutcome.NotModified)]
    [InlineData("QUERY", HttpPreconditionOutcome.PreconditionFailed)]
    [InlineData("PUT", HttpPreconditionOutcome.PreconditionFailed)]
    public void Conditional_evaluation_has_one_outcome_and_no_separate_parse_result(string method, HttpPreconditionOutcome expected) {
        var conditions = HttpPreconditions.FromHeaders(ifNoneMatch: "W/\"v1\"");
        var representation = HttpRepresentation.Existing(EntityTag.Strong("v1"));
        Assert.Equal(expected, conditions.Evaluate(new HttpMethod(method), representation).Outcome);
        Assert.Equal(HttpPreconditionOutcome.Continue, conditions.Evaluate(new HttpMethod(method), HttpRepresentation.Missing).Outcome);
    }
    [Fact]
    public void Existence_date_only_validators_and_aggregate_limits_are_preserved() {
        var date = new DateTimeOffset(2026,12,1,0,0,0,TimeSpan.Zero);
        var conditions = HttpPreconditions.FromHeaders(ifModifiedSince: date.ToString("r"));
        Assert.Equal(HttpPreconditionOutcome.NotModified, conditions.Evaluate(HttpMethod.Get, HttpRepresentation.Existing(lastModified:date)).Outcome);
        var options = new HttpPreconditionOptions { Limits = new(1,1) };
        var wildcard = HttpPreconditions.FromHeaders(ifNoneMatch:"*", ifModifiedSince:date.ToString("r"));
        Assert.Equal(HttpPreconditionOutcome.LimitExceeded, wildcard.Evaluate(HttpMethod.Get, HttpRepresentation.Existing(), options).Outcome);
        Assert.Throws<ArgumentException>(() => HttpRepresentation.Existing(default(EntityTag)));
    }
    [Fact]
    public void Query_and_uri_reads_report_encoding_and_limits_without_partial_values() {
        var query = HttpQuery.Empty.Append("tag", "b").Append("tag", "a").Append("flag");
        Assert.Equal("flag&tag=b&tag=a", query.ToCanonicalString(new() { NullValues = QueryNullValueHandling.KeyOnly }));
        Assert.Equal(HttpReadStatus.Invalid, HttpQuery.ReadEncoded("q=%FF").Status);
        Assert.Equal("q=a%2Bb", HttpQuery.ParseEncoded("q=a+b").ToString());
        Assert.Equal(HttpReadStatus.LimitExceeded, HttpUriReference.ReadEncoded("/items?a=1&b=2", new(100,1)).Status);
        Assert.Equal(HttpReadStatus.Invalid, HttpUriReference.ReadEncoded("/items?q=%FF").Status);
        Assert.False(HttpQuery.TryParseEncoded("%", out _));
    }
    [Fact]
    public void Prepared_public_formatting_and_revalidation_remain_allocation_free() {
        var cache = CacheControl.Parse("public, max-age=60, custom=yes");
        var representation = HttpRepresentation.Existing(EntityTag.Strong("v1"));
        var conditions = HttpPreconditions.FromHeaders(ifNoneMatch:"W/\"v1\"");
        Span<char> buffer = stackalloc char[100];
        for(int i=0;i<100;i++) { cache.TryFormat(buffer,out _); conditions.Evaluate(HttpMethod.Get,representation); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<1000;i++) { cache.TryFormat(buffer,out _); conditions.Evaluate(HttpMethod.Get,representation); }
        Assert.Equal(0,GC.GetAllocatedBytesForCurrentThread()-before);
    }
    [Theory]
    [InlineData("en;q=.5")]
    [InlineData("en;q=0.1234")]
    [InlineData("en;q=1.001")]
    public void Strict_language_weights_reject_nonstandard_syntax(string text) {
        Assert.Equal(HttpReadStatus.Invalid, AcceptLanguage.Read(text).Status);
        Assert.False(AcceptLanguage.TryParse(text, out _));
    }
    [Fact]
    public void Authentication_read_limits_count_raw_items_and_never_return_partial_challenges() {
        var valid = AuthenticationChallenges.Read(new[] { "Bearer realm=\"one\", Basic realm=\"two\"" });
        Assert.Equal(2, valid.Value.Count);
        var limited = AuthenticationChallenges.Read(new[] { "Bearer realm=\"one\", Basic realm=\"two\"" }, new(100,1));
        Assert.Equal(HttpReadStatus.LimitExceeded, limited.Status);
        Assert.False(limited.TryGetValue(out _));
        Assert.Equal(HttpReadStatus.Invalid, AuthenticationChallenges.Read(new[] { "Bearer realm=\"open" }).Status);
    }

}
