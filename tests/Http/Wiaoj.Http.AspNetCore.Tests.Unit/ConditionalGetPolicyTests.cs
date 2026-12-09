using Microsoft.AspNetCore.Http;

namespace Wiaoj.Http.AspNetCore.Tests.Unit;

public sealed class ConditionalScenarioTests {
    [Fact]
    public void Unsafe_methods_are_not_cached_and_invalid_vary_is_rejected() {
        var policy = new ConditionalScenario(EntityTag.Strong("revision"), "public, max-age=60");
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Headers.IfNoneMatch = "\"revision\"";
        Assert.True(ConditionalScenario.Handle(context, new ScenarioResponse(true) { Policy = policy}, HttpPreconditionOptions.Default));
        Assert.Equal(412, context.Response.StatusCode);
        Assert.Throws<ArgumentException>(() => context.Response.Headers.AppendVary("X Bad"));
    }

    [Fact]
    public void Policy_copies_caller_fields_and_rejects_invalid_configuration() {
        string[] fields = ["Accept-Language"];
        var policy = new ConditionalScenario(EntityTag.Strong("revision"), "public, max-age=60", fields);
        fields[0] = "X-Changed";
        Assert.Equal("Accept-Language", policy.VaryHeader);
        Assert.Throws<ArgumentException>(() => new ConditionalScenario(default, "no-store"));
        Assert.Throws<ArgumentException>(() => new ConditionalScenario(EntityTag.Strong("x"), "no-store\r\nX: injected"));
        Assert.Throws<ArgumentException>(() => new ConditionalScenario(EntityTag.Strong("x"), "no-store", "X Bad"));
    }

    [Fact]
    public void Prepared_304_path_allocates_no_managed_memory_after_warmup() {
        var policy = new ConditionalScenario(EntityTag.Strong("revision"), "public, max-age=60", "Accept-Language");
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Headers.IfNoneMatch = "W/\"revision\"";
        for(int i = 0; i < 100; i++) ConditionalScenario.Handle(context, new ScenarioResponse(true) { Policy = policy}, HttpPreconditionOptions.Default);
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool handled = true;
        for(int i = 0; i < 1000; i++) handled &= ConditionalScenario.Handle(context, new ScenarioResponse(true) { Policy = policy}, HttpPreconditionOptions.Default);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(handled);
        Assert.Equal(304, context.Response.StatusCode);
        Assert.Equal(0, allocated);
    }
}
