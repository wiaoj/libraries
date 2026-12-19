using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Wiaoj.Webhooks.AspNetCore;
using Xunit;

namespace Wiaoj.Webhooks.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class InboundBuilderRegistrationTests {
    [Fact]
    public async Task ReceiverOnlyHostStartsWithoutOutboundDispatcherOrTransport() {
        using IHost host = Host.CreateDefaultBuilder()
            .UseDefaultServiceProvider(options => {
                options.ValidateOnBuild = true;
                options.ValidateScopes = true;
            })
            .ConfigureServices((_, services) => {
                IWebhookInboundBuilder inbound = services.AddInboundReceiver();
                Assert.Same(services, inbound.Services);
                Assert.Same(inbound, inbound.AddPolicy("fluent", _ => { }));
                Assert.Same(services, services.AddInboundReceiver(child => child.AddPolicy("callback", _ => { })));
            })
            .Build();

        await host.StartAsync(TestContext.Current.CancellationToken);
        try {
            Assert.Null(host.Services.GetService<IWebhookDispatcher>());
            Assert.Null(host.Services.GetService<IWebhookTransport>());
            WebhookInboundOptions options = host.Services.GetRequiredService<IOptions<WebhookInboundOptions>>().Value;
            Assert.Equal(2, options.Policies.Count);
            Assert.Equal("fluent", options.Policies["fluent"].Name);
            Assert.Equal("callback", options.Policies["callback"].Name);
        } finally {
            await host.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void NestedAndStandaloneBuildersShareNamedInboundOptions() {
        ServiceCollection services = new();
        Assert.Same(services, services.AddWiaojWebhooks(root => {
            Assert.Same(services, root.AddInboundReceiver().Services);
            Assert.Same(root, root.AddInboundReceiver(inbound => inbound.AddPolicy("nested", _ => { })));
            root.UseInMemoryTransport();
        }));
        services.AddInboundReceiver().AddPolicy("NESTED", _ => { });

        using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        WebhookInboundOptions options = provider.GetRequiredService<IOptions<WebhookInboundOptions>>().Value;
        Assert.Equal("nested", Assert.Single(options.Policies).Value.Name);
    }
}
