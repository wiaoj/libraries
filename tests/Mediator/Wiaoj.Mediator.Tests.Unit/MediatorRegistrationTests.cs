using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;

namespace Wiaoj.Mediator.Tests.Unit;

public sealed class MediatorRegistrationTests {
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
    public void Calling_AddMediator_Twice_Does_Not_Duplicate_Registrations() {
        ServiceCollection services = new();

        services.AddMediator(builder => builder.RegisterHandler<PingHandler>());
        services.AddMediator(builder => builder.RegisterHandler<PingHandler>());

        Assert.Single(services, d => d.ServiceType == typeof(PingHandler));
        Assert.Single(services, d => d.ServiceType == typeof(IMediator));
    }

    [Fact]
    public async Task OpenTelemetry_Enabled_In_The_Callback_Emits_An_Activity() {
        List<string> started = [];
        using ActivityListener listener = new() {
            ShouldListenTo = source => source.Name == "Wiaoj.Mediator",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity => started.Add(activity.OperationName)
        };
        ActivitySource.AddActivityListener(listener);

        using ServiceProvider provider = new ServiceCollection()
            .AddMediator(builder => builder.RegisterHandler<PingHandler>().WithOpenTelemetry())
            .BuildServiceProvider();

        await provider.GetRequiredService<IMediator>().Send(new Ping("traced"), TestContext.Current.CancellationToken);

        Assert.Contains(started, name => name.StartsWith("Mediator Send Ping", StringComparison.Ordinal));
    }
}
