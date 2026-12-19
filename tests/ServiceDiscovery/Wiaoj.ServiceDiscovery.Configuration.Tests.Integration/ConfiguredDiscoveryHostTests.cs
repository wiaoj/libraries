using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Wiaoj.ServiceDiscovery.Configuration.Tests.Integration;

public sealed class ConfiguredDiscoveryHostTests {
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Fact]
    public async Task HostReadsAppsettingsAndKeepsNamedServicesSeparated() {
        var builder = CreateBuilder();
        foreach(string scope in new[] { "windows", "container", "disabled" }) {
            builder.Services.AddConfiguredServiceDiscovery(scope, builder.Configuration.GetSection($"Discovery:{scope}"));
        }
        using IHost host = builder.Build();
        await host.StartAsync(Stop);

        IServiceEndpointSource windows = host.Services.GetRequiredKeyedService<IServiceEndpointSource>("windows");
        IServiceEndpointSource container = host.Services.GetRequiredKeyedService<IServiceEndpointSource>("container");
        IServiceEndpointSource disabled = host.Services.GetRequiredKeyedService<IServiceEndpointSource>("disabled");
        Assert.Same(windows, host.Services.GetRequiredKeyedService<IServiceEndpointSource>("windows"));
        Assert.NotSame(windows, container);
        Assert.Null(host.Services.GetKeyedService<IServiceEndpointSource>("Windows"));
        Assert.Null(host.Services.GetKeyedService<IServiceEndpointSource>("unset"));
        Assert.Null(host.Services.GetService<IServiceEndpointSource>());

        EndpointSnapshot local = await ReadAsync(windows);
        Assert.Equal(new ServiceEndpoint("localhost", 5080), Assert.Single(local.Endpoints));
        EndpointSnapshot compose = await ReadAsync(container);
        Assert.Equal(new ServiceEndpoint("preview", 8080), Assert.Single(compose.Endpoints));
        EndpointSnapshot empty = await ReadAsync(disabled);
        Assert.False(empty.IsWithdrawn);
        Assert.Empty(empty.Endpoints);
        await host.StopAsync(Stop);
    }

    [Fact]
    public async Task ConfigChangesAfterValidationDoNotChangeNamedMembership() {
        var builder = CreateBuilder();
        builder.Services.AddConfiguredServiceDiscovery("container", builder.Configuration.GetSection("Discovery:container"));
        using IHost host = builder.Build();
        await host.StartAsync(Stop);

        // No source has been resolved yet. The startup-wide options snapshot still owns its input.
        builder.Configuration["Discovery:container:Endpoints:0:Host"] = "new-address";
        EndpointSnapshot first = await ReadAsync(host.Services.GetRequiredKeyedService<IServiceEndpointSource>("container"));
        Assert.Equal("preview", Assert.Single(first.Endpoints).Host);
        await host.StopAsync(Stop);
    }

    [Fact]
    public async Task HigherPriorityDisabledOverrideDoesNotAdmitInheritedEndpoints() {
        var builder = CreateBuilder(); // the first appsettings.json configures both scopes
        using var overlay = new MemoryStream(Encoding.UTF8.GetBytes("""
            {
              "Discovery": {
                "container": { "Disabled": true, "Endpoints": [] },
                "invalidPort": { "Disabled": true }
              }
            }
            """));
        builder.Configuration.AddJsonStream(overlay);
        Assert.Equal("Preview", builder.Configuration["Discovery:container:Endpoints:0:Host"]);

        foreach(string scope in new[] { "container", "invalidPort", "windows" }) {
            builder.Services.AddConfiguredServiceDiscovery(scope, builder.Configuration.GetSection($"Discovery:{scope}"));
        }
        using IHost host = builder.Build();
        await host.StartAsync(Stop);
        foreach (string scope in new[] { "container", "invalidPort" }) {
            EndpointSnapshot disabled = await ReadAsync(host.Services.GetRequiredKeyedService<IServiceEndpointSource>(scope));
            Assert.False(disabled.IsWithdrawn);
            Assert.Empty(disabled.Endpoints);
        }
        EndpointSnapshot local = await ReadAsync(host.Services.GetRequiredKeyedService<IServiceEndpointSource>("windows"));
        Assert.Equal(new ServiceEndpoint("localhost", 5080), Assert.Single(local.Endpoints));
        await host.StopAsync(Stop);
    }

    [Theory]
    [InlineData("missingEndpoints")]
    [InlineData("nullEndpoints")]
    [InlineData("duplicate")]
    [InlineData("invalid")]
    public async Task HostStartupRejectsEvenInvalidUnresolvedScopes(string scope) {
        var builder = CreateBuilder();
        builder.Services.AddConfiguredServiceDiscovery(scope, builder.Configuration.GetSection($"Discovery:{scope}"));
        using IHost host = builder.Build();
        await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(Stop));
    }

    [Theory]
    [InlineData("unbound")]
    [InlineData("invalidPort")]
    public async Task BindFailureDoesNotSilentlySkipAnInvalidEntry(string scope) {
        var builder = CreateBuilder();
        builder.Services.AddConfiguredServiceDiscovery(scope, builder.Configuration.GetSection($"Discovery:{scope}"));
        using IHost host = builder.Build();
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Stop));
    }

    [Fact]
    public void DuplicateScopeRegistrationIsRejectedRatherThanUnioned() {
        var builder = CreateBuilder();
        builder.Services.AddConfiguredServiceDiscovery("one", builder.Configuration.GetSection("Discovery:windows"));
        Assert.Throws<ArgumentException>(() =>
            builder.Services.AddConfiguredServiceDiscovery("one", builder.Configuration.GetSection("Discovery:container")));
    }

    private static HostApplicationBuilder CreateBuilder() {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json", false, false);
        return builder;
    }

    private static async Task<EndpointSnapshot> ReadAsync(IServiceEndpointSource source) {
        await using var watch = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await watch.MoveNextAsync());
        return watch.Current;
    }
}
