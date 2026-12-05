using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Serialization.Tests.Unit;

public sealed class SerializerDefaultSelectionTests {
    [Fact]
    public void OneNamedSerializerIsAlsoTheUntypedSingleton() {
        var services = new ServiceCollection();
        services.AddWiaojSerializer().UseSystemTextJson<PrimaryKey>();
        using ServiceProvider provider = services.BuildServiceProvider();

        ISerializer untyped = provider.GetRequiredService<ISerializer>();
        var named = provider.GetRequiredService<ISerializer<PrimaryKey>>();

        Assert.Same(named, untyped);
        Assert.Same(untyped, provider.GetRequiredService<ISerializer>());
        Assert.Same(named, provider.GetRequiredService<ISerializer<PrimaryKey>>());
    }

    [Fact]
    public void TwoNamedSerializersKeepTheirOwnSingletonsWithoutAnUntypedDefault() {
        var services = new ServiceCollection();
        var builder = services.AddWiaojSerializer();
        builder.UseSystemTextJson<PrimaryKey>();
        builder.UseSystemTextJson<SecondaryKey>();
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Null(provider.GetService<ISerializer>());

        var primary = provider.GetRequiredService<ISerializer<PrimaryKey>>();
        var secondary = provider.GetRequiredService<ISerializer<SecondaryKey>>();

        Assert.NotSame(primary, secondary);
        Assert.Same(primary, provider.GetRequiredService<ISerializer<PrimaryKey>>());
        Assert.Same(secondary, provider.GetRequiredService<ISerializer<SecondaryKey>>());
        Assert.Null(provider.GetService<ISerializer>());
    }

    private readonly struct PrimaryKey : ISerializerKey;
    private readonly struct SecondaryKey : ISerializerKey;
}
