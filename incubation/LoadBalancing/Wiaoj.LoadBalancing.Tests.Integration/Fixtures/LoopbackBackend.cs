using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Fixtures;

internal sealed class LoopbackBackend(WebApplication app, Uri address) : IAsyncDisposable {
    public Uri Address { get; } = address;

    public static async Task<LoopbackBackend> StartAsync(RequestDelegate respond) {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        WebApplication app = builder.Build();
        app.Run(respond);

        try {
            await app.StartAsync(TestContext.Current.CancellationToken);
            IServer server = app.Services.GetRequiredService<IServer>();
            IServerAddressesFeature addresses = server.Features.Get<IServerAddressesFeature>()!;
            return new(app, new Uri(addresses.Addresses.Single()));
        } catch {
            await app.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync() {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(5));
        try {
            await app.StopAsync(cts.Token);
        } finally {
            await app.DisposeAsync();
        }
    }
}
