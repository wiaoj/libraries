using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Mediator.Tests.Unit;

public sealed class MediatorPipelineTests {
    [Fact]
    public async Task Assembly_Scanning_Registers_Handlers() {
        ServiceCollection services = new();
        services.AddSingleton<BehaviorLog>();
        services.AddMediator(builder => builder.RegisterHandlersFromAssemblyContaining<PingHandler>());

        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Equal(
            "Pong: scanned",
            await provider.GetRequiredService<IMediator>().Send(new Ping("scanned"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Pre_And_Post_Processors_Run_Around_The_Handler() {
        ServiceCollection services = new();
        services.AddSingleton<BehaviorLog>();
        services.AddMediator(builder => builder
            .RegisterHandler<PingHandler>()
            .RegisterPreProcessor<PingPreProcessor>()
            .RegisterPostProcessor<PingPostProcessor>());

        using ServiceProvider provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IMediator>().Send(new Ping("processors"), TestContext.Current.CancellationToken);

        Assert.Equal(["pre", "post"], provider.GetRequiredService<BehaviorLog>().Entries);
    }

    [Fact]
    public async Task Exception_Handler_Recovers_The_Response() {
        ServiceCollection services = new();
        services.AddMediator(builder => builder.RegisterHandlersFromAssemblyContaining<BoomHandler>());

        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Equal(
            "recovered: boom",
            await provider.GetRequiredService<IMediator>().Send(new Boom(), TestContext.Current.CancellationToken));
    }
}
