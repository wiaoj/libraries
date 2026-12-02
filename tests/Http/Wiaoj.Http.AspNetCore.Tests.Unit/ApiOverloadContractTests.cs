using System.Reflection;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class ApiOverloadContractTests {
    [Fact]
    public void Adapter_has_no_optional_parameters_other_than_cancellation_tokens() {
        var offenders = typeof(ConditionalRequest).Assembly.GetTypes().SelectMany(type => type.GetMethods(BindingFlags.DeclaredOnly|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance).Cast<MethodBase>()
            .Concat(type.GetConstructors(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance)))
            .SelectMany(method => method.GetParameters().Where(p=>(p.IsOptional || p.HasDefaultValue) && p.ParameterType!=typeof(CancellationToken)).Select(p=>$"{method.DeclaringType!.Name}.{method.Name}: {p.Name}"));
        Assert.Empty(offenders);
    }
    [Fact]
    public void One_handler_accepts_selected_response_and_explicit_evaluation_options() {
        Assert.Equal("TryHandle", Assert.Single(typeof(ConditionalRequest).GetMethods(
            BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Static)).Name);
        var policy = new ConditionalGetPolicy(EntityTag.Strong("v1"), CacheControl.Public(1));
        var date = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        var options = new PreconditionEvaluationOptions { Limits = new HttpInputLimits(100, 3) };
        foreach(bool hasPolicy in new[] {false, true}) foreach(bool hasDate in new[] {false, true}) {
            var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            context.Request.Method = "GET";
            context.Request.Headers.IfNoneMatch = "*";
            Assert.True(ConditionalRequest.TryHandle(context, new ConditionalResponse(true) {
                Policy = hasPolicy ? policy : null, LastModified = hasDate ? date : null
            }, options));
            Assert.Equal(304, context.Response.StatusCode);
            Assert.Equal(hasPolicy, context.Response.Headers.ContainsKey("ETag"));
            Assert.Equal(hasDate, context.Response.Headers.ContainsKey("Last-Modified"));
        }
    }
    [Fact]
    public void Empty_query_overloads_validate_configuration_without_allocating_iterators() {
        var query=new Microsoft.AspNetCore.Http.QueryCollection();
        var options=QueryCanonicalOptions.Default;var limits=HttpInputLimits.Unlimited;
        Assert.Equal("",query.ToCanonicalQuery(options));Assert.Equal("",query.ToCanonicalQuery(limits));Assert.Equal("",query.ToCanonicalQuery(options,limits));
        Assert.Equal(HttpParseStatus.Success,query.TryToCanonicalQuery(out var value));Assert.Equal("",value);
        Assert.Equal(HttpParseStatus.Success,query.TryToCanonicalQuery(out value,options));
        Assert.Equal(HttpParseStatus.Success,query.TryToCanonicalQuery(out value,limits));
        Assert.Throws<ArgumentNullException>(()=>query.ToCanonicalQuery((QueryCanonicalOptions)null!));
        Assert.Throws<ArgumentNullException>(()=>query.ToCanonicalQuery((HttpInputLimits)null!));
        for(int i=0;i<100;i++)query.ToCanonicalQuery();
        long before=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<1000;i++)query.ToCanonicalQuery();
        Assert.Equal(0,GC.GetAllocatedBytesForCurrentThread()-before);
    }
}
