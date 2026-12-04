using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wiaoj.Pagination.AspNetCore;

namespace Wiaoj.Pagination.AspNetCore.Tests.Unit;

public sealed class PaginationRegistrationTests {
    [Fact]
    public void Bare_builder_is_transport_neutral_even_when_the_aspnet_adapter_is_imported() {
        var services = new ServiceCollection();
        IPaginationBuilder builder = services.AddPagination();

        Assert.Same(services, builder.Services);
        Assert.Empty(services);
    }

    [Fact]
    public void Callback_configures_pagination_once_and_allows_unrelated_service_chaining() {
        var services = new ServiceCollection();
        int callbacks = 0;
        IServiceCollection configured = services.AddPagination(pagination => {
            Assert.Same(services, pagination.Services);
            callbacks++;
            pagination.AddAspNetCoreDefaults(options => options.EnableETag = false);
        });
        configured.AddSingleton(new ChainedService());

        Assert.Same(services, configured);
        Assert.Equal(1, callbacks);
        using ServiceProvider provider = configured.BuildServiceProvider();
        Assert.NotNull(provider.GetRequiredService<ChainedService>());
        Assert.False(provider.GetRequiredService<IOptions<PaginationOptions>>().Value.EnableETag);
    }

    private sealed class ChainedService;

    [Fact]
    public void Aspnet_defaults_layer_in_order_and_are_isolated_per_container() {
        var firstServices = new ServiceCollection();
        IPaginationBuilder first = firstServices.AddPagination();
        Assert.Same(first, first.AddAspNetCoreDefaults(options => {
            options.EnableETag = false;
            options.EnableLinkHeaders = false;
        }));
        Assert.Same(first, first.AddAspNetCoreDefaults(options => options.EnableLinkHeaders = true));
        using ServiceProvider firstProvider = firstServices.BuildServiceProvider();

        var secondServices = new ServiceCollection();
        secondServices.AddPagination().AddAspNetCoreDefaults();
        using ServiceProvider secondProvider = secondServices.BuildServiceProvider();

        PaginationOptions firstOptions = firstProvider.GetRequiredService<IOptions<PaginationOptions>>().Value;
        PaginationOptions secondOptions = secondProvider.GetRequiredService<IOptions<PaginationOptions>>().Value;
        Assert.True(firstOptions.EnableLinkHeaders);
        Assert.False(firstOptions.EnableETag);
        Assert.True(secondOptions.EnableLinkHeaders);
        Assert.True(secondOptions.EnableETag);
    }
}
