using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Wiaoj.Polling.Postgres.Tests.Integration;

public sealed class PostgresWakeTests {
    [Fact]
    public async Task Notification_and_reconnect_wake_the_idle_host_before_max_sleep() {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(2));
        await using var database = new PostgreSqlBuilder("docker.io/library/postgres:18.6").Build();
        await database.StartAsync(deadline.Token);
        await using NpgsqlConnection admin = new(database.GetConnectionString());
        await admin.OpenAsync(deadline.Token);
        using SemaphoreSlim ticks = new(0);
        using SemaphoreSlim other = new(0);
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddPolling(p => {
            p.AddPoller("relay", (CancellationToken _) => {
                ticks.Release();
                return ValueTask.FromResult(PollResult.Idle);
            }, options => options.IdleMin = options.MaxSleep = TimeSpan.FromMinutes(1));
            p.AddPoller("other", (CancellationToken _) => {
                other.Release();
                return ValueTask.FromResult(PollResult.Idle);
            }, options => options.IdleMin = options.MaxSleep = TimeSpan.FromMinutes(1));
        });
        using IHost host = builder.Build();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await host.StartAsync(ct);
        await ticks.WaitAsync(ct);
        await other.WaitAsync(ct);
        string connectionString = new NpgsqlConnectionStringBuilder(database.GetConnectionString()) {
            ApplicationName = "polling-reconnect"
        }.ConnectionString;
        var source = new PostgresWakeSource(connectionString,
            new Dictionary<string, string[]> { ["work-channel"] = ["relay"], ["more"] = ["relay", "other"] },
            NullLogger<PostgresWakeSource>.Instance);
        var listener = source.RunAsync(host.Services.GetRequiredService<IPollingControl>(), ct);
        try {
            await ticks.WaitAsync(ct);
            await other.WaitAsync(ct);
            await using(var mapped = new NpgsqlCommand("SELECT pg_notify('more', 'Relay'), pg_notify('more', 'other')", admin))
                await mapped.ExecuteNonQueryAsync(ct);
            await other.WaitAsync(ct);
            Assert.False(await ticks.WaitAsync(TimeSpan.FromMilliseconds(200), ct));
            await using var notify = new NpgsqlCommand("SELECT pg_notify('work-channel', '')", admin);
            await notify.ExecuteNonQueryAsync(ct);
            await ticks.WaitAsync(ct);
            await using var drop = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE application_name = 'polling-reconnect'", admin);
            Assert.Equal(true, await drop.ExecuteScalarAsync(ct));
            await ticks.WaitAsync(ct);
            await other.WaitAsync(ct);
            Assert.False(await ticks.WaitAsync(TimeSpan.FromMilliseconds(200), ct));
            Assert.Equal(0, other.CurrentCount);
        } finally {
            await timeout.CancelAsync();
            await listener.WaitAsync(deadline.Token);
            await host.StopAsync(deadline.Token);
        }
    }
}
