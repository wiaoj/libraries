using System.Runtime.CompilerServices;

namespace Wiaoj.Http.Tests.Unit;

[Collection(nameof(HttpAllocationCollection))]
public sealed class HttpResultTests {
    // No discard arm: adding a public case must make this switch fail the warnings-as-errors build.
    private static string Describe<T>(HttpResult<T> result) where T : notnull => result switch {
        HttpSuccess<T> => "success",
        HttpAbsent => "absent",
        HttpInvalid => "invalid",
        HttpUnsupported => "unsupported",
        HttpLimitExceeded => "limit",
        HttpNotAcceptable => "not acceptable",
        null => "uninitialized"
    };

    [Fact]
    public void Compiler_union_conversions_patterns_and_exhaustiveness_cover_every_case_and_default() {
        HttpResult<string>[] results = [new HttpSuccess<string>("value"), new HttpAbsent(), new HttpInvalid(),
            new HttpUnsupported(), new HttpLimitExceeded(), new HttpNotAcceptable(), default];
        Assert.Equal(new[] { "success", "absent", "invalid", "unsupported", "limit", "not acceptable", "uninitialized" }, results.Select(Describe));
        Assert.True(results[0] is HttpSuccess<string>("value"));
        Assert.True(results[1] is HttpAbsent);
        Assert.True(results[^1] is null);
        Assert.False(results[1] is null);
        Assert.False(results[2].IsSuccess);
        Assert.True(((HttpResult<string>.IUnionMembers)results[2]).HasValue);
        Assert.False(((HttpResult<string>.IUnionMembers)results[^1]).HasValue);
    }

    [Fact]
    public void Success_constructor_and_union_creation_reject_null_and_uninitialized_success_cases() {
        Assert.Throws<ArgumentNullException>(() => new HttpSuccess<string>(null!));
        Assert.Throws<ArgumentException>(() => new HttpResult<string>(default(HttpSuccess<string>)));
        Assert.Throws<ArgumentException>(() => HttpResult<int>.IUnionMembers.Create(default(HttpSuccess<int>)));
        Assert.Throws<InvalidOperationException>(() => default(HttpSuccess<string>).Value);
        HttpResult<int> zero = new HttpSuccess<int>(0);
        Assert.True(zero is HttpSuccess<int>(0));
        Assert.Equal(0, zero.GetValueOrThrow());
        HttpResult<string> empty = new HttpSuccess<string>("");
        Assert.Equal("", empty.Value);
    }

    [Fact]
    public void Typed_conveniences_keep_failure_values_unavailable_and_default_distinct_from_absence() {
        HttpResult<string>[] unsuccessful = [new HttpAbsent(), new HttpInvalid(), new HttpUnsupported(),
            new HttpLimitExceeded(), new HttpNotAcceptable(), default];
        foreach(var result in unsuccessful) {
            Assert.False(result.TryGetValue(out var value));
            Assert.Null(value);
            Assert.Throws<InvalidOperationException>(() => result.Value);
            if(result is HttpLimitExceeded) Assert.Throws<ArgumentException>(() => result.GetValueOrThrow());
            else if(result is null) Assert.Throws<InvalidOperationException>(() => result.GetValueOrThrow());
            else Assert.Throws<FormatException>(() => result.GetValueOrThrow());
        }
        HttpResult<string> success = new HttpSuccess<string>("yes");
        if(success.TryGetValue(out var selected)) Assert.Equal("YES", selected.ToUpperInvariant());
        else Assert.Fail("Expected typed success.");
        Assert.True(EntityTag.Read(null) is HttpAbsent);
        Assert.True(EntityTag.Read("") is HttpInvalid);
    }

    [Fact]
    public void Recovery_diagnostics_live_on_success_and_survive_language_negotiation() {
        var result = LinkHeader.Read("</next>; rel=next, invalid", mode: HttpParseMode.Tolerant);
        if(result is HttpSuccess<LinkHeader>(var links, var diagnostics)) {
            Assert.Single(links);
            Assert.Equal(1, diagnostics.InvalidItems);
            Assert.True(diagnostics.HasRecovery);
        } else Assert.Fail("Expected recovered links.");
        var language = LanguageCatalog.Create("tr").Negotiate("tr, broken!@#");
        Assert.True(language is HttpSuccess<string> { Value: "tr", Diagnostics.InvalidItems: 1 });
        Assert.True(LanguageCatalog.Create("tr").Negotiate("*;q=0") is HttpNotAcceptable);
    }

    [Fact]
    public void One_generic_consumer_handles_reading_negotiation_and_precondition_results() {
        Assert.Equal("success", Describe(EntityTag.Read("\"v1\"")));
        Assert.Equal("not acceptable", Describe(LanguageCatalog.Create("en").Negotiate("*;q=0")));
        Assert.Equal("success", Describe(HttpPreconditions.Empty.Evaluate(HttpMethod.Get, HttpRepresentation.Missing)));
        var limited = HttpPreconditions.Empty.WithIfMatch(EntityTagCondition.Any)
            .Evaluate(HttpMethod.Put, HttpRepresentation.Missing, new() { Limits = new(0, 0) });
        Assert.Equal("limit", Describe(limited));
        Assert.False(limited.TryGetValue(out _));
    }

    [Fact]
    public void Public_surface_contains_the_union_cases_and_no_legacy_result_or_status_types() {
        string[] obsolete = ["HttpReadResult`1", "HttpReadStatus", "HttpParseStatus", "LanguageSelection",
            "LanguageSelectionStatus", "HttpPreconditionOutcome", "HttpPreconditionEvaluation"];
        Assert.DoesNotContain(typeof(HttpResult<>).Assembly.GetExportedTypes(), t => obsolete.Contains(t.Name));
    }

    [Fact]
    public void Inline_value_and_reference_payloads_failure_cases_and_real_evaluation_do_not_allocate_when_warm() {
        var tag = EntityTag.Strong("v1");
        var representation = HttpRepresentation.Existing(tag);
        var conditions = HttpPreconditions.Empty.WithIfNoneMatch(EntityTagCondition.Of(tag));
        var options = new HttpPreconditionOptions { Limits = new(0, 0) };
        // Warm the exact measurement block, including its loop and counter calls, before asserting.
        for(int i = 0; i < 10; i++) MeasureInlineResults(tag, representation, conditions, options, out _);
        long allocated = MeasureInlineResults(tag, representation, conditions, options, out int sink);
        Assert.NotEqual(0, sink);
        Assert.Equal(0, allocated);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long MeasureInlineResults(EntityTag tag, HttpRepresentation representation,
        HttpPreconditions conditions, HttpPreconditionOptions options, out int sink) {
        long before = GC.GetAllocatedBytesForCurrentThread();
        sink = 0;
        for(int i = 0; i < 4096; i++) {
            sink += Observe(Create(42)) + Observe(Create("existing reference")) + Observe(Create(tag));
            sink += Observe(conditions.Evaluate(HttpMethod.Get, representation));
            sink += Observe(conditions.Evaluate(HttpMethod.Get, representation, options));
            sink += Observe(CreateFailure<int>(0)) + Observe(CreateFailure<EntityTag>(1)) + Observe(CreateFailure<string>(2));
            sink += Observe(CreateFailure<int>(3)) + Observe(CreateFailure<int>(4)) + Observe(default(HttpResult<int>));
        }
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static HttpResult<T> Create<T>(T value) where T : notnull => new HttpSuccess<T>(value);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static HttpResult<T> CreateFailure<T>(int kind) where T : notnull => kind switch {
        0 => new HttpAbsent(), 1 => new HttpInvalid(), 2 => new HttpUnsupported(),
        3 => new HttpLimitExceeded(), 4 => new HttpNotAcceptable(), _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Observe<T>(HttpResult<T> result) where T : notnull => result switch {
        HttpSuccess<T> success => success.Value is not null && result.TryGetValue(out _) ? 1 : 0,
        HttpAbsent => 2, HttpInvalid => 3, HttpUnsupported => 4, HttpLimitExceeded => 5, HttpNotAcceptable => 6, null => 7
    };
}
