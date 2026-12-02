namespace Wiaoj.Http.Tests.Unit;

public sealed class PreconditionEvaluatorTests {
    private static readonly DateTimeOffset Modified = new(2026,12,2,12,0,0,TimeSpan.Zero);
    [Theory]
    [InlineData("GET", true, "*", 304)]
    [InlineData("HEAD", true, "*", 304)]
    [InlineData("PUT", true, "*", 412)]
    [InlineData("DELETE", true, "*", 412)]
    [InlineData("GET", false, "*", 200)]
    [InlineData("PUT", false, "*", 200)]
    [InlineData("GET", true, "W/\"v1\"", 304)]
    [InlineData("PUT", true, "W/\"v1\"", 412)]
    [InlineData("GET", true, "\"other\"", 200)]
    public void None_match_matrix(string method, bool exists, string condition, int expected) {
        var result = PreconditionEvaluator.Evaluate(new() { IfNoneMatch = condition }, method is "GET" or "HEAD", exists, EntityTag.Strong("v1"));
        Assert.Equal(expected, Status(result));
    }
    [Theory]
    [InlineData(true, "*", false, 200)]
    [InlineData(false, "*", false, 412)]
    [InlineData(true, "\"v1\"", false, 200)]
    [InlineData(true, "W/\"v1\"", false, 412)]
    [InlineData(true, "\"v1\"", true, 412)]
    [InlineData(true, "\"other\", \"v1\"", false, 200)]
    [InlineData(true, "garbage", false, 412)]
    public void Match_uses_strong_comparison(bool exists, string condition, bool weak, int expected) {
        Assert.Equal(expected, Status(PreconditionEvaluator.Evaluate(new() { IfMatch = condition }, false, exists, weak ? EntityTag.Weak("v1") : EntityTag.Strong("v1"))));
    }
    [Fact]
    public void Preconditions_obey_order_and_present_tag_conditions_suppress_dates() {
        var old = Modified.AddDays(-1).ToString("r"); var future = Modified.AddDays(1).ToString("r");
        Assert.Equal(412, Status(Evaluate(new() { IfMatch = "\"bad\"", IfNoneMatch = "*" })));
        Assert.Equal(200, Status(Evaluate(new() { IfMatch = "\"v1\"", IfUnmodifiedSince = old })));
        Assert.Equal(412, Status(Evaluate(new() { IfNoneMatch = "*", IfUnmodifiedSince = old })));
        Assert.Equal(200, Status(Evaluate(new() { IfNoneMatch = "\"bad\"", IfModifiedSince = future })));
        Assert.Equal(200, Status(Evaluate(new() { IfNoneMatch = "", IfModifiedSince = future })));
    }
    [Theory]
    [InlineData(-1, 200)]
    [InlineData(0, 304)]
    [InlineData(1, 304)]
    public void Modified_since_uses_second_precision(int offset, int expected) {
        Assert.Equal(expected, Status(PreconditionEvaluator.Evaluate(new() { IfModifiedSince = Modified.AddSeconds(offset).ToString("r") }, true,true, lastModified:Modified.AddMilliseconds(900))));
    }
    [Theory]
    [InlineData(-1, 412)]
    [InlineData(0, 200)]
    [InlineData(1, 200)]
    public void Unmodified_since_uses_second_precision(int offset, int expected) {
        Assert.Equal(expected, Status(Evaluate(new() { IfUnmodifiedSince = Modified.AddSeconds(offset).ToString("r") })));
    }
    [Theory]
    [InlineData("invalid")]
    [InlineData("2026-12-02")]
    [InlineData("")]
    [InlineData(null)]
    public void Invalid_dates_are_ignored(string? value) {
        Assert.Equal(PreconditionResult.Continue, Evaluate(new() { IfModifiedSince = value, IfUnmodifiedSince = value }));
    }
    [Fact]
    public void Missing_metadata_and_write_methods_ignore_modified_since() {
        var date = Modified.ToString("r");
        Assert.Equal(PreconditionResult.Continue, PreconditionEvaluator.Evaluate(new() { IfModifiedSince = date }, false,true,lastModified:Modified));
        Assert.Equal(PreconditionResult.Continue, PreconditionEvaluator.Evaluate(new() { IfModifiedSince = date }, true,true));
        Assert.Equal(PreconditionResult.Continue, PreconditionEvaluator.Evaluate(new() { IfModifiedSince = date }, true,false,lastModified:Modified));
        Assert.Equal(PreconditionResult.NotModified, PreconditionEvaluator.Evaluate(new() { IfNoneMatch = "*" },true,true));
    }
    [Fact]
    public void Quoted_commas_and_multi_tag_conditions_are_not_split_inside_opaque_values() {
        Assert.Equal(PreconditionResult.NotModified, PreconditionEvaluator.Evaluate(new() { IfNoneMatch = "\"x,y\", \"z\"" },true,true,EntityTag.Strong("x,y")));
    }
    [Theory]
    [InlineData("Sun, 06 Nov 1994 08:49:37 GMT")]
    [InlineData("Sunday, 06-Nov-94 08:49:37 GMT")]
    [InlineData("Sun Nov  6 08:49:37 1994")]
    public void All_three_http_date_forms_are_understood(string date) {
        var modified = new DateTimeOffset(1994,11,6,8,49,37,TimeSpan.Zero);
        Assert.Equal(PreconditionResult.NotModified,PreconditionEvaluator.Evaluate(new() { IfModifiedSince = date },true,true,lastModified:modified));
    }
    [Fact]
    public void Strong_and_weak_condition_scanners_do_not_allocate_after_warmup() {
        var tag = EntityTag.Strong("v1");
        var conditions = new RequestPreconditions { IfMatch = "\"other\", \"v1\"", IfNoneMatch = "W/\"v1\"" };
        for(int i=0;i<1000;i++) _ = PreconditionEvaluator.Evaluate(conditions,true,true,tag);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<1000;i++) _ = PreconditionEvaluator.Evaluate(conditions,true,true,tag);
        Assert.Equal(0,GC.GetAllocatedBytesForCurrentThread()-before);
    }
    [Theory]
    [InlineData(false,false,true)]
    [InlineData(false,true,true)]
    [InlineData(true,false,true)]
    [InlineData(true,true,true)]
    [InlineData(false,false,false)]
    [InlineData(false,true,false)]
    [InlineData(true,false,false)]
    [InlineData(true,true,false)]
    public void None_match_uses_weak_comparison_for_all_tag_strengths(bool currentWeak,bool conditionWeak,bool read) {
        var current = currentWeak ? EntityTag.Weak("v1") : EntityTag.Strong("v1");
        var condition = conditionWeak ? "W/\"v1\"" : "\"v1\"";
        Assert.Equal(read ? PreconditionResult.NotModified : PreconditionResult.PreconditionFailed,
            PreconditionEvaluator.Evaluate(new() { IfNoneMatch = condition },read,true,current));
        Assert.Equal(PreconditionResult.Continue,PreconditionEvaluator.Evaluate(new() { IfNoneMatch = condition },read,false,current));
    }
    private static PreconditionResult Evaluate(RequestPreconditions conditions) => PreconditionEvaluator.Evaluate(conditions,true,true,EntityTag.Strong("v1"),Modified);
    private static int Status(PreconditionResult result) => result switch { PreconditionResult.Continue => 200, PreconditionResult.NotModified => 304, _ => 412 };
}
