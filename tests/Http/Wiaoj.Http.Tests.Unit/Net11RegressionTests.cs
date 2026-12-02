using System.Globalization;

namespace Wiaoj.Http.Tests.Unit;

public sealed class Net11RegressionTests {
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
    [Theory]
    [InlineData(-1, PreconditionResult.NotModified)]
    [InlineData(0, PreconditionResult.NotModified)]
    [InlineData(1, PreconditionResult.Continue)]
    public void Rfc850_fifty_year_cutoff_uses_full_timestamp(int offset, PreconditionResult expected) {
        var now = new DateTimeOffset(2026,12,2,12,0,0,TimeSpan.Zero);
        var date = now.AddYears(50).AddSeconds(offset).ToString("dddd, dd-MMM-yy HH:mm:ss 'GMT'",CultureInfo.InvariantCulture);
        Assert.Equal(expected,TestEvaluation.Evaluate(new RequestPreconditions { IfModifiedSince = date }, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(now.AddDays(-1))), new PreconditionEvaluationOptions { TimeProvider = new FixedClock(now) }));
        Assert.Equal(expected == PreconditionResult.Continue ? PreconditionResult.PreconditionFailed : PreconditionResult.Continue,
            TestEvaluation.Evaluate(new RequestPreconditions { IfUnmodifiedSince = date }, new PreconditionFacts(PreconditionMethod.Other, true, new RepresentationValidators(now)), new PreconditionEvaluationOptions { TimeProvider = new FixedClock(now) }));
    }
    [Fact]
    public void Century_rollover_and_leap_day_are_deterministic() {
        var now = new DateTimeOffset(2099,12,31,23,59,59,TimeSpan.Zero);
        var date = now.AddYears(50).ToString("dddd, dd-MMM-yy HH:mm:ss 'GMT'",CultureInfo.InvariantCulture);
        Assert.Equal(PreconditionResult.NotModified,TestEvaluation.Evaluate(new RequestPreconditions { IfModifiedSince = date }, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(now)), new PreconditionEvaluationOptions { TimeProvider = new FixedClock(now) }));
        now = new(2024,2,29,12,0,0,TimeSpan.Zero);
        date = now.AddYears(50).AddSeconds(1).ToString("dddd, dd-MMM-yy HH:mm:ss 'GMT'",CultureInfo.InvariantCulture);
        Assert.Equal(PreconditionResult.Continue,TestEvaluation.Evaluate(new RequestPreconditions { IfModifiedSince = date }, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(now)), new PreconditionEvaluationOptions { TimeProvider = new FixedClock(now) }));
    }
    [Fact]
    public void Empty_tag_is_valid_and_distinct_from_default_and_round_trips() {
        var tag = EntityTag.Strong("");
        Assert.False(tag.IsEmpty);
        Assert.True(EntityTag.TryParse("\"\"",out var parsed));
        Assert.Equal(tag,parsed);
        Assert.True(EntityTag.MatchesAnyCondition("W/\"\"",tag));
        Assert.False(tag.Equals(default(EntityTag)));
        Assert.Equal(PreconditionResult.NotModified,TestEvaluation.Evaluate(new RequestPreconditions { IfNoneMatch = "\"\"" }, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(tag)), PreconditionEvaluationOptions.Default));
        Span<char> buffer = stackalloc char[2];
        Assert.True(tag.TryFormat(buffer,out int written));
        Assert.Equal(2,written);
        Assert.False(default(EntityTag).TryFormat(buffer,out written));
        Assert.Equal(0,written);
        Assert.Throws<InvalidOperationException>(() => default(EntityTag).ToString());
    }
    [Theory]
    [InlineData("w/\"v1\"", false, true)]
    [InlineData("W/\"v1\"", true, true)]
    [InlineData(" \t\"v1\" \t", true, true)]
    [InlineData("\u00a0\"v1\"", false, false)]
    [InlineData("\"v1\"\r\n", false, false)]
    public void Strict_and_tolerant_tag_parsing_are_explicit(string text,bool strict,bool tolerant) {
        Assert.Equal(strict,EntityTag.TryParse(text,out _));
        Assert.Equal(tolerant,EntityTag.TryParse(text,out _,HttpParseMode.Tolerant));
        Assert.Throws<ArgumentOutOfRangeException>(() => EntityTag.TryParse(text,out _,(HttpParseMode)42));
    }
    [Fact]
    public void Try_apis_reject_limits_without_partial_results_or_exceptions() {
        Assert.Equal(HttpParseStatus.LimitExceeded,AcceptLanguageHeader.TryParse("en,tr",out var languages,new(20,1)));
        Assert.Empty(languages);
        Assert.Equal(HttpParseStatus.LimitExceeded,EntityTag.TryParseList("\"a\",\"b\"",out var tags,new HttpInputLimits(30,1)));
        Assert.Empty(tags);
        Assert.Equal(HttpParseStatus.LimitExceeded,QueryCanonical.TryBuild([new("a","b"),new("c","d")],out var query,limits:new HttpInputLimits(20,1)));
        Assert.Equal("",query);
        var conditions = new RequestPreconditions { IfNoneMatch = "\"v1\",\"second\"" };
        Assert.Equal(HttpParseStatus.LimitExceeded,PreconditionEvaluator.TryEvaluate(conditions, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(EntityTag.Strong("v1"))), new PreconditionEvaluationOptions { Limits = new(100,1) }, out var result));
        Assert.Equal(PreconditionResult.Continue,result);
        Assert.Throws<ArgumentException>(() => TestEvaluation.Evaluate(conditions, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(EntityTag.Strong("v1"))), new PreconditionEvaluationOptions { Limits = new(2,100) }));
        Assert.Equal(HttpParseStatus.Success,EntityTag.TryParseList("w/\"v1\"",out tags,mode:HttpParseMode.Tolerant));
        Assert.Single(tags);
    }
    [Fact]
    public void Try_limit_failure_path_does_not_allocate_after_warmup() {
        var input = new RequestPreconditions { IfNoneMatch = "\"v1\",\"second\"" };
        var limits = new HttpInputLimits(3,1);
        var tag = EntityTag.Strong("v1");
        var options = new PreconditionEvaluationOptions { Limits = limits };
        for(int i=0;i<1000;i++) _ = PreconditionEvaluator.TryEvaluate(input, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(tag)), options, out _);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<1000;i++) _ = PreconditionEvaluator.TryEvaluate(input, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(tag)), options, out _);
        Assert.Equal(0,GC.GetAllocatedBytesForCurrentThread()-before);
    }
    [Fact]
    public void Pooled_query_encoding_matches_bcl_for_surrogates_and_large_inputs() {
        string[] values = ["\ud800", "\udc00", "a\ud800b", "\ud800\ud800", "😀", new string('ü',2000), "\0\t\r\n", "é", "e\u0301"];
        foreach(string value in values) {
            Assert.Equal(Uri.EscapeDataString(value)+"="+Uri.EscapeDataString(value),QueryCanonical.Build([new(value,value)]));
            var pooled = Enumerable.Repeat(new KeyValuePair<string,string?>(value,value),10).ToArray();
            Assert.Equal(string.Join('&',Enumerable.Repeat(Uri.EscapeDataString(value)+"="+Uri.EscapeDataString(value),10)),QueryCanonical.Build(pooled));
        }
    }
    [Fact]
    public void Multiline_preconditions_are_evaluated_without_joining_or_losing_precedence() {
        var source = new Lines(["\"wrong\"","\"v1\""],["W/\"v1\""],[]);
        Assert.Equal(PreconditionResult.NotModified,TestEvaluation.Evaluate(source, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(EntityTag.Strong("v1"))), PreconditionEvaluationOptions.Default));
        Assert.Equal(HttpParseStatus.LimitExceeded,PreconditionEvaluator.TryEvaluate(source, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(EntityTag.Strong("v1"))), new PreconditionEvaluationOptions { Limits = new(100,2) }, out _));
        source = new([],[],["Wed, 02 Dec 2026 12:00:00 GMT","Wed, 02 Dec 2026 12:00:00 GMT"]);
        Assert.Equal(PreconditionResult.Continue,TestEvaluation.Evaluate(source, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(new DateTimeOffset(2026,12,2,0,0,0,TimeSpan.Zero))), PreconditionEvaluationOptions.Default));
    }
    [Fact]
    public void Rfc850_does_not_clamp_an_invalid_leap_day_in_the_past_century() {
        var clock = new FixedClock(new DateTimeOffset(1950,2,28,12,0,0,TimeSpan.Zero));
        var modified = new DateTimeOffset(1800,1,1,0,0,0,TimeSpan.Zero);
        Assert.Equal(PreconditionResult.Continue,TestEvaluation.Evaluate(new RequestPreconditions { IfModifiedSince = "Tuesday, 29-Feb-00 12:00:00 GMT" }, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(modified)), new PreconditionEvaluationOptions { TimeProvider = clock }));
    }
    [Fact]
    public void Pooled_query_size_and_policy_boundaries_match_bcl_reference() {
        foreach(int count in new[] {0,1,8,9,16,17,100})
        foreach(bool sort in new[] {false,true}) {
            var pairs = Enumerable.Range(0,count).Select(i=>new KeyValuePair<string,string?>("k",(count-i).ToString(CultureInfo.InvariantCulture))).ToArray();
            var ordered = sort ? pairs.OrderBy(p=>p.Key+"="+p.Value,StringComparer.Ordinal) : pairs.AsEnumerable();
            Assert.Equal(string.Join('&',ordered.Select(p=>p.Key+"="+p.Value)),QueryCanonical.Build(pairs,new QueryCanonicalOptions() {SortValues=sort}));
            Assert.Equal(HttpParseStatus.Success,QueryCanonical.TryBuild(pairs,out var result,new QueryCanonicalOptions() {SortValues=sort}));
            Assert.Equal(QueryCanonical.Build(pairs,new QueryCanonicalOptions() {SortValues=sort}),result);
        }
    }
    [Fact]
    public void Precondition_view_bounds_and_limit_arguments_are_explicit() {
        var conditions = new RequestPreconditions { IfMatch = "" };
        Assert.Equal(1,conditions.GetCount(PreconditionHeader.IfMatch));
        Assert.Equal(0,conditions.GetCount(PreconditionHeader.IfNoneMatch));
        Assert.Equal("",conditions.GetValue(PreconditionHeader.IfMatch,0));
        Assert.Throws<ArgumentOutOfRangeException>(() => conditions.GetValue(PreconditionHeader.IfMatch,1));
        Assert.Throws<ArgumentOutOfRangeException>(() => conditions.GetCount((PreconditionHeader)99));
        var limits = new HttpInputLimits(1,1);
        Assert.False(limits.Allows(-1,0));Assert.False(limits.Allows(0,-1));Assert.True(limits.Allows(1,1));
    }
    private readonly struct Lines(string[] match,string[] none,string[] modified) : IPreconditionHeaders {
        private string[] Values(PreconditionHeader h) => h switch { PreconditionHeader.IfMatch=>match,PreconditionHeader.IfNoneMatch=>none,PreconditionHeader.IfModifiedSince=>modified,_=>[] };
        public int GetCount(PreconditionHeader h) => Values(h).Length;
        public string? GetValue(PreconditionHeader h,int index) => Values(h)[index];
    }
}
