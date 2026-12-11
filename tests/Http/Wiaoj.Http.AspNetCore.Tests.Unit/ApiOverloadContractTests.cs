using System.Reflection;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class ApiOverloadContractTests {
    [Fact]
    public void Exported_try_methods_return_boolean() {
        var methods = typeof(HttpContextExtensions).Assembly.GetExportedTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly));
        Assert.All(methods.Where(m => m.Name.StartsWith("Try", StringComparison.Ordinal)), m => Assert.Equal(typeof(bool), m.ReturnType));
    }
    [Fact]
    public void One_handler_accepts_selected_response_and_explicit_evaluation_options() {
        Assert.Equal("HandlePreconditions", Assert.Single(typeof(HttpContextExtensions).GetMethods(
            BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Static)).Name);
        var policy = new ConditionalScenario(EntityTag.Strong("v1"), CacheControl.Public(1));
        var date = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        var options = new HttpPreconditionOptions { Limits = new HttpInputLimits(100, 3) };
        foreach(bool hasPolicy in new[] {false, true}) foreach(bool hasDate in new[] {false, true}) {
            var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            context.Request.Method = "GET";
            context.Request.Headers.IfNoneMatch = "*";
            Assert.True(ConditionalScenario.Handle(context, new ScenarioResponse(true) {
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
        Assert.Equal("",query.ToCanonicalQuery(options));Assert.Equal("",query.ToCanonicalQuery(limits: limits));Assert.Equal("",query.ToCanonicalQuery(options,limits));
        Assert.True(query.TryToCanonicalQuery(out var value));Assert.Equal("",value);
        Assert.True(query.TryToCanonicalQuery(out value,options));
        Assert.True(query.TryToCanonicalQuery(out value,limits: limits));
        Assert.Equal("", query.ToCanonicalQuery(options: null));
        Assert.Equal("", query.ToCanonicalQuery(limits: null));
        for(int i=0;i<100;i++)query.ToCanonicalQuery();
        long before=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<1000;i++)query.ToCanonicalQuery();
        Assert.Equal(0,GC.GetAllocatedBytesForCurrentThread()-before);
    }
}
