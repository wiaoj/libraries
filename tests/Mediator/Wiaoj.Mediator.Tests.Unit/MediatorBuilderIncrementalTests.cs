using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;

namespace Wiaoj.Mediator.Tests.Unit;

public sealed class MediatorBuilderIncrementalTests {
    [Fact]
    public async Task Handler_Registered_After_The_Fluent_Call_Is_Registered_And_Resolvable() {
        ServiceCollection services = new();

        IMediatorBuilder builder = services.AddMediator();
        builder.RegisterHandler<PingHandler>();

        Assert.Contains(services, d => d.ServiceType == typeof(PingHandler));

        using ServiceProvider provider = services.BuildServiceProvider();
        IMediator mediator = provider.GetRequiredService<IMediator>();

        Assert.Equal("Pong: after", await mediator.Send(new Ping("after"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Configuration_After_The_Callback_Still_Registers_Services() {
        ServiceCollection services = new();
        IMediatorBuilder? captured = null;

        services.AddMediator(builder => captured = builder);
        captured!.RegisterHandler<PingHandler>();

        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Equal(
            "Pong: callback-after",
            await provider.GetRequiredService<IMediator>().Send(new Ping("callback-after"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Behavior_Added_After_Handler_Registration_Is_Compiled_Into_The_Pipeline() {
        ServiceCollection services = new();
        services.AddSingleton<BehaviorLog>();

        IMediatorBuilder builder = services.AddMediator();
        builder.RegisterHandler<PingHandler>();
        builder.AddOpenBehavior(typeof(RecordingBehavior<,>));

        using ServiceProvider provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IMediator>().Send(new Ping("behavior"), TestContext.Current.CancellationToken);

        Assert.Contains(nameof(Ping), provider.GetRequiredService<BehaviorLog>().Entries);
    }

    [Fact]
    public void Default_Lifetime_Changed_After_Handler_Registration_Applies_To_The_Handler() {
        ServiceCollection services = new();

        IMediatorBuilder builder = services.AddMediator();
        builder.RegisterHandler<PingHandler>();
        builder.WithDefaultLifetime(ServiceLifetime.Transient);

        Assert.Contains(
            services,
            d => d.ServiceType == typeof(PingHandler) && d.Lifetime == ServiceLifetime.Transient);
    }

    [Fact]
    public async Task OpenTelemetry_Enabled_After_The_Fluent_Call_Selects_The_Tracing_Mediator() {
        ServiceCollection services = new();
        List<string> started = [];

        using ActivityListener listener = new() {
            ShouldListenTo = source => source.Name == "Wiaoj.Mediator",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity => started.Add(activity.OperationName)
        };
        ActivitySource.AddActivityListener(listener);

        IMediatorBuilder builder = services.AddMediator();
        builder.RegisterHandler<PingHandler>();
        builder.WithOpenTelemetry();

        using ServiceProvider provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IMediator>().Send(new Ping("traced"), TestContext.Current.CancellationToken);

        Assert.Contains(started, name => name.StartsWith("Mediator Send Ping"));
    }
}
