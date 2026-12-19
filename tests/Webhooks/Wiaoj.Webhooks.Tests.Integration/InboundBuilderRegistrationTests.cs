using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wiaoj.Webhooks.AspNetCore;
using Xunit;

namespace Wiaoj.Webhooks.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class InboundBuilderRegistrationTests {
    [Fact]
    public void TypedAndCompatibilityRegistrationsComposeInOneOptionsInstance() {
        ServiceCollection services = new();
        IWebhookInboundBuilder standalone = services.AddInboundReceiver();
        Assert.Same(services, standalone.Services);
        Assert.Same(standalone, standalone.AddPolicy("fluent", _ => { }));
        Assert.Same(services, services.AddInboundReceiver(inbound => inbound.AddPolicy("callback", _ => { })));
        Assert.Same(services, services.AddInboundWebhooks(inbound => inbound.AddPolicy("oldStandalone", _ => { })));

        IWebhookBuilder root = services.AddWiaojWebhooks();
        Assert.Same(services, root.AddInboundReceiver().Services);
        Assert.Same(root, root.AddInboundReceiver(inbound => inbound.AddPolicy("nested", _ => { })));
        Assert.Same(root, root.AddInbound(inbound => inbound.AddPolicy("oldNested", _ => { })));
        root.AddInboundReceiver().AddPolicy("NESTED", _ => { });
        root.UseInMemoryTransport();

        using ServiceProvider provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true });
        WebhookInboundOptions options = provider.GetRequiredService<IOptions<WebhookInboundOptions>>().Value;

        Assert.Equal(5, options.Policies.Count);
        Assert.Equal("fluent", options.Policies["fluent"].Name);
        Assert.Equal("callback", options.Policies["callback"].Name);
        Assert.Equal("oldStandalone", options.Policies["oldStandalone"].Name);
        Assert.Equal("nested", options.Policies["NESTED"].Name);
        Assert.Equal("oldNested", options.Policies["oldNested"].Name);
    }
}
