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
    public void Explicit_existence_overloads_use_the_same_evaluator_and_metadata() {
        var policy=new ConditionalGetPolicy(EntityTag.Strong("v1"),CacheControl.Public(1));
        var date=new DateTimeOffset(2026,12,2,0,0,0,TimeSpan.Zero);
        var options=new PreconditionEvaluationOptions { Limits=new HttpInputLimits(100,3) };
        for(int api=0;api<8;api++) {
            var context=new Microsoft.AspNetCore.Http.DefaultHttpContext();context.Request.Method="GET";context.Request.Headers.IfNoneMatch="*";
            bool handled=api switch {
                0=>ConditionalRequest.TryHandle(context,true),1=>ConditionalRequest.TryHandle(context,true,options),
                2=>ConditionalRequest.TryHandle(context,true,date),3=>ConditionalRequest.TryHandle(context,true,date,options),
                4=>ConditionalRequest.TryHandle(context,true,policy),5=>ConditionalRequest.TryHandle(context,true,policy,options),
                6=>ConditionalRequest.TryHandle(context,true,policy,date),_=>ConditionalRequest.TryHandle(context,true,policy,date,options)
            };
            Assert.True(handled);Assert.Equal(304,context.Response.StatusCode);
            Assert.Equal(api>=4,context.Response.Headers.ContainsKey("ETag"));
            Assert.Equal(api is 2 or 3 or 6 or 7,context.Response.Headers.ContainsKey("Last-Modified"));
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
