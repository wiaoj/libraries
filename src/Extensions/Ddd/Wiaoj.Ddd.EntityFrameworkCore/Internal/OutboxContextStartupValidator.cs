using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Wiaoj.Ddd.EntityFrameworkCore.Internal;

/// <summary>
/// Forces the effective per-context outbox options to be built and validated during host startup.
/// </summary>
internal sealed class OutboxContextStartupValidator<TContext>(
    IOutboxContextRuntime<TContext> runtime) : IHostedLifecycleService where TContext : DbContext {

    public Task StartingAsync(CancellationToken cancellationToken) {
        _ = runtime.CurrentOptions;
        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
