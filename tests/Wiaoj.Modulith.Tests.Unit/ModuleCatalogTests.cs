using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Wiaoj.Modulith.Tests.Unit;

public sealed class ModuleCatalogTests {
    [Fact]
    public async Task WebAdapterUsesTheSameModuleInstancesInDependencyOrder() {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton<List<string>>();
        builder.Services.AddModulith(builder.Configuration, builder.Environment, modules => modules
            .AddModule<SecondModule>()
            .AddModule<FirstModule>())
            .AddModulithAspNetCore();
        await using WebApplication app = builder.Build();

        var catalog = app.Services.GetRequiredService<IModuleCatalog>();
        Assert.Collection(catalog.Modules,
            module => Assert.Same(app.Services.GetRequiredService<FirstModule>(), module),
            module => Assert.Same(app.Services.GetRequiredService<SecondModule>(), module));
        Assert.False(catalog.GetType().IsVisible);

        await app.UseModulithAsync();
        Assert.Equal(["first", "second"], app.Services.GetRequiredService<List<string>>());
    }

    public class FirstModule : IWebModule {
        public string Name => "first";
        public void Register(IServiceCollection services, IConfiguration configuration) { }
        public Task ConfigureAsync(IApplicationBuilder app) {
            app.ApplicationServices.GetRequiredService<List<string>>().Add(this.Name);
            return Task.CompletedTask;
        }
    }

    [DependsOn(typeof(FirstModule))]
    public class SecondModule : IWebModule {
        public string Name => "second";
        public void Register(IServiceCollection services, IConfiguration configuration) { }
        public Task ConfigureAsync(IApplicationBuilder app) {
            app.ApplicationServices.GetRequiredService<List<string>>().Add(this.Name);
            return Task.CompletedTask;
        }
    }
}
