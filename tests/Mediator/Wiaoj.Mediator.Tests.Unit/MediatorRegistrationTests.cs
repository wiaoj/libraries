using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Mediator.Tests.Unit;

public sealed class MediatorRegistrationTests {
    [Fact]
    public void Fluent_Overload_Returns_A_Builder_Attached_To_The_Service_Collection() {
        ServiceCollection services = new();

        IMediatorBuilder builder = services.AddMediator();

        Assert.Same(services, builder.Services);
        Assert.Single(services, d => d.ServiceType == typeof(IMediatorBuilder));
    }

    [Fact]
    public void AddMediator_Returns_The_Same_Builder_For_The_Same_Service_Collection() {
        ServiceCollection services = new();

        IMediatorBuilder first = services.AddMediator();
        IMediatorBuilder second = services.AddMediator();

        Assert.Same(first, second);
    }

    [Fact]
    public void Callback_Overload_Returns_The_Service_Collection() {
        ServiceCollection services = new();

        IServiceCollection returned = services.AddMediator(_ => { });

        Assert.Same(services, returned);
    }

    [Fact]
    public async Task Callback_Overload_Registers_The_Configured_Handler() {
        ServiceCollection services = new();
        services.AddMediator(builder => builder.RegisterHandler<PingHandler>());

        using ServiceProvider provider = services.BuildServiceProvider();
        IMediator mediator = provider.GetRequiredService<IMediator>();

        string response = await mediator.Send(new Ping("callback"), TestContext.Current.CancellationToken);

        Assert.Equal("Pong: callback", response);
    }

    [Fact]
    public async Task Fluent_Overload_Registers_The_Configured_Handler() {
        ServiceCollection services = new();

        services.AddMediator()
            .RegisterHandler<PingHandler>();

        using ServiceProvider provider = services.BuildServiceProvider();
        IMediator mediator = provider.GetRequiredService<IMediator>();

        string response = await mediator.Send(new Ping("fluent"), TestContext.Current.CancellationToken);

        Assert.Equal("Pong: fluent", response);
    }
}
