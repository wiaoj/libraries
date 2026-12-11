namespace Wiaoj.Http.Tests.Unit;

// A per-thread allocation budget is a steady-state measurement. Keep these checks outside
// overlapping test collections; retain the same warmup, workload, and strict zero-byte budget.
[CollectionDefinition(nameof(HttpAllocationCollection), DisableParallelization = true)]
public sealed class HttpAllocationCollection;

[Collection(nameof(HttpAllocationCollection))]
public sealed class HttpAllocationTests {
    [Fact]
    public void Raw_if_none_match_scans_without_materializing_the_current_or_candidate_tags() {
        const int iterations = 1000;
        const string condition = "\"other\", W/\"target,tag\"";
        const string current = "\"target,tag\"";
        for(int i = 0; i < iterations; i++) _ = EntityTag.MatchesIfNoneMatch(condition, current);

        int matches = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i = 0; i < iterations; i++) {
            if(EntityTag.MatchesIfNoneMatch(condition, current)) matches++;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(iterations, matches);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Strong_and_weak_condition_scanners_do_not_allocate_after_warmup() {
        var tag = EntityTag.Strong("v1");
        var conditions = new RequestPreconditions { IfMatch = "\"other\", \"v1\"", IfNoneMatch = "W/\"v1\"" };
        for(int i=0;i<1000;i++) _ = TestEvaluation.Evaluate(conditions, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(tag)), HttpPreconditionOptions.Default);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<1000;i++) _ = TestEvaluation.Evaluate(conditions, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(tag)), HttpPreconditionOptions.Default);
        Assert.Equal(0,GC.GetAllocatedBytesForCurrentThread()-before);
    }

    [Fact]
    public void Prepared_conditions_and_date_sets_evaluate_without_allocating() {
        var date = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var tag = EntityTag.Strong("a,b");
        var condition = EntityTagCondition.Of(tag);
        var set = HttpPreconditions.Empty.WithIfMatch(condition).WithIfModifiedSince(date);
        Span<char> output = stackalloc char[64];
        for(int i = 0; i < 1000; i++) { condition.TryFormat(output, out _); _ = TestEvaluation.Evaluate(set, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(tag, date)), HttpPreconditionOptions.Default); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i = 0; i < 1000; i++) { condition.TryFormat(output, out _); _ = TestEvaluation.Evaluate(set, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(tag, date)), HttpPreconditionOptions.Default); }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Try_limit_failure_path_does_not_allocate_after_warmup() {
        var input = new RequestPreconditions { IfNoneMatch = "\"v1\",\"second\"" };
        var limits = new HttpInputLimits(3,1);
        var tag = EntityTag.Strong("v1");
        var options = new HttpPreconditionOptions { Limits = limits };
        for(int i=0;i<1000;i++) _ = PreconditionEvaluator.TryEvaluate(input, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(tag)), options, out _);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<1000;i++) _ = PreconditionEvaluator.TryEvaluate(input, new PreconditionFacts(PreconditionMethod.GetOrHead, true, new RepresentationValidators(tag)), options, out _);
        Assert.Equal(0,GC.GetAllocatedBytesForCurrentThread()-before);
    }

    [Fact]
    public void Result_does_not_allocate_for_empty_query_or_immediate_failures() {
        static int Observe(HttpResult<HttpQuery> result) => result switch {
            HttpSuccess<HttpQuery> success => success.Value.Count,
            HttpInvalid => 1,
            HttpLimitExceeded => 2,
            HttpAbsent or HttpUnsupported or HttpNotAcceptable => -1,
            null => -2
        };
        var limits = new HttpInputLimits(0, 0);
        static int Exercise(HttpInputLimits limits) => Observe(HttpQuery.ReadEncoded(""))
            + Observe(HttpQuery.ReadEncoded("%x"))
            + Observe(HttpQuery.ReadEncoded("a", limits));
        for(int i = 0; i < 512; i++) Exercise(limits);
        long before = GC.GetAllocatedBytesForCurrentThread();
        int sum = 0;
        for(int i = 0; i < 512; i++) sum += Exercise(limits);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(1536, sum);
        Assert.Equal(0, allocated);
    }
}
