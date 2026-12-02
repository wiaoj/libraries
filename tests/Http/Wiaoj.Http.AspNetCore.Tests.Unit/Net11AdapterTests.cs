using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class Net11AdapterTests {
    [Theory]
    [InlineData("GET","\"wrong\"","\"v1\"",412)]
    [InlineData("HEAD","*","*",304)]
    [InlineData("PUT","*","*",412)]
    [InlineData("GET","\"v1\"","\"different\"",200)]
    public void Both_facades_use_the_same_precondition_engine(string method,string match,string none,int expected) {
        var policy = new ConditionalGetPolicy(EntityTag.Strong("v1"),CacheControl.Public(1));
        foreach(int api in new[] {0,1,2}) {
            var context = new DefaultHttpContext(); context.Request.Method=method;
            context.Request.Headers.IfMatch=match; context.Request.Headers.IfNoneMatch=none;
            bool handled = api switch { 0=>ConditionalGet.TryHandle(context,policy),1=>ConditionalGet.TryHandle(context,policy.EntityTag,policy.CacheControl),_=>ConditionalRequest.TryHandle(context,true,policy) };
            Assert.Equal(expected != 200,handled); Assert.Equal(expected,context.Response.StatusCode);
            if(expected==412) Assert.Equal("no-store",context.Response.Headers.CacheControl.ToString());
        }
    }
    [Fact]
    public void Raw_and_prepared_policy_reject_unsafe_cache_headers_before_mutating_response() {
        foreach(string value in new[] {"public\r\nX:bad","public\0","public\u007f","public\u0080"}) {
            var context = new DefaultHttpContext(); context.Request.Method="GET";
            Assert.Throws<ArgumentException>(() => ConditionalGet.TryHandle(context,EntityTag.Strong("v1"),value));
            Assert.Throws<ArgumentException>(() => new ConditionalGetPolicy(EntityTag.Strong("v1"),value));
            Assert.Empty(context.Response.Headers);
        }
        Assert.Throws<ArgumentException>(() => ConditionalGet.TryHandle(new DefaultHttpContext(),default,"public"));
    }
    [Fact]
    public void Multiline_matching_path_allocates_no_managed_memory_after_warmup() {
        var policy = new ConditionalGetPolicy(EntityTag.Strong("v1"),CacheControl.Public(1));
        var context = new DefaultHttpContext();context.Request.Method="GET";
        context.Request.Headers.IfMatch=new StringValues(["\"other\"","\"v1\""]);
        context.Request.Headers.IfNoneMatch=new StringValues(["\"other\"","W/\"v1\""]);
        for(int i=0;i<1000;i++) ConditionalRequest.TryHandle(context,true,policy);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<1000;i++) ConditionalRequest.TryHandle(context,true,policy);
        Assert.Equal(0,GC.GetAllocatedBytesForCurrentThread()-before);
        Assert.Equal(304,context.Response.StatusCode);
    }
    [Fact]
    public void Limits_apply_before_matching_and_reject_as_431_without_validator_headers() {
        var context = new DefaultHttpContext();context.Request.Method="GET";
        context.Request.Headers.IfNoneMatch=new StringValues(["\"v1\"","\"other\""]);
        Assert.True(ConditionalRequest.TryHandle(context, true, new ConditionalGetPolicy(EntityTag.Strong("v1"),"public"), new PreconditionEvaluationOptions { Limits = new(100,1) }));
        Assert.Equal(431,context.Response.StatusCode);Assert.Empty(context.Response.Headers);
    }
    [Fact]
    public void Query_try_adapter_reports_limits_and_success_without_partial_results() {
        var query = new QueryCollection(new Dictionary<string,StringValues> { ["q"]="ü",["a"]="1" });
        Assert.Equal(HttpParseStatus.Success,query.TryToCanonicalQuery(out var canonical));
        Assert.Equal("a=1&q=%C3%BC",canonical);
        Assert.Equal(HttpParseStatus.LimitExceeded,query.TryToCanonicalQuery(out canonical,limits:new(100,1)));
        Assert.Equal("",canonical);
        Assert.Throws<ArgumentNullException>(() => QueryCollectionExtensions.TryToCanonicalQuery(null!,out _));
    }
}
