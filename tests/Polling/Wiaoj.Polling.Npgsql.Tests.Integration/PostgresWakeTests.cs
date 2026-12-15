using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Testcontainers.PostgreSql;
using Wiaoj.Polling;
using Xunit;

namespace NpgsqlWakeAdapterConsumerTests;

public sealed class PostgresWakeTests {
    [Fact]
    public async Task HostManagesListenerFromStartupThroughReconnectAndShutdown() {
        ConcurrentQueue<Activity> spans = new();
        using ActivityListener activityListener = new() {
            ShouldListenTo = source => source.Name == global::Wiaoj.Polling.Npgsql.PostgresPollingTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = spans.Enqueue
        };
        ActivitySource.AddActivityListener(activityListener);
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(2));
        await using var database = new PostgreSqlBuilder("docker.io/library/postgres:18.6").Build();
        await database.StartAsync(deadline.Token);
        await using NpgsqlConnection admin = new(database.GetConnectionString());
        await admin.OpenAsync(deadline.Token);
        await using var setup = new NpgsqlCommand("CREATE TABLE work (id integer PRIMARY KEY)", admin);
        await setup.ExecuteNonQueryAsync(deadline.Token);

        const string listenerName = "host-managed-listener";
        string connectionString = new NpgsqlConnectionStringBuilder(database.GetConnectionString()) {
            ApplicationName = listenerName
        }.ConnectionString;
        var observed = System.Threading.Channels.Channel.CreateUnbounded<int>();
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddPolling(p => {
            p.AddNpgsqlWakeSource(connectionString, new Dictionary<string, string[]> { ["jobs"] = ["relay"] });
            p.AddPoller("relay", async (CancellationToken ct) => {
                await using NpgsqlConnection connection = new(database.GetConnectionString());
                await connection.OpenAsync(ct);
                await using var read = new NpgsqlCommand("SELECT count(*)::integer FROM work", connection);
                observed.Writer.TryWrite((int)(await read.ExecuteScalarAsync(ct))!);
                return PollResult.Idle;
            }, o => o.IdleMin = o.MaxSleep = TimeSpan.FromMinutes(1));
        });
        using IHost host = builder.Build();
        var control = host.Services.GetRequiredService<IPollingControl>();
        control.Pause("relay");
        using CancellationTokenSource active = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        active.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = active.Token;
        await host.StartAsync(ct);
        try {
            await using var ready = new NpgsqlCommand(
                "SELECT pid FROM pg_stat_activity WHERE application_name = 'host-managed-listener' AND query LIKE 'LISTEN %' AND wait_event = 'ClientRead'", admin);
            object? backend;
            while((backend = await ready.ExecuteScalarAsync(ct)) is not int)
                await Task.Delay(10, ct);
            int pid = (int)backend;
            // Server-side ClientRead can precede the client finishing its setup span.
            while(spans.IsEmpty)
                await Task.Delay(10, ct);
            Assert.Single(spans); // LISTEN setup has ended even while the connection remains idle.

            control.Resume("relay");
            Assert.Equal(0, await observed.Reader.ReadAsync(ct));
            await using(var tx = await admin.BeginTransactionAsync(ct)) {
                await using var write = new NpgsqlCommand("INSERT INTO work VALUES (1); SELECT pg_notify('jobs', '')", admin, tx);
                await write.ExecuteNonQueryAsync(ct);
                await tx.CommitAsync(ct);
            }
            int result;
            do result = await observed.Reader.ReadAsync(ct); while(result == 0);
            Assert.Equal(1, result);
            Assert.Single(spans); // Notification delivery adds no setup spans.

            await using var insert = new NpgsqlCommand("INSERT INTO work VALUES (2)", admin);
            await insert.ExecuteNonQueryAsync(ct);
            await using var terminate = new NpgsqlCommand("SELECT pg_terminate_backend(@pid)", admin);
            terminate.Parameters.AddWithValue("pid", pid);
            Assert.Equal(true, await terminate.ExecuteScalarAsync(ct));
            Assert.Equal(2, await observed.Reader.ReadAsync(ct));
            while((backend = await ready.ExecuteScalarAsync(ct)) is not int)
                await Task.Delay(10, ct);
            Assert.NotEqual(pid, (int)backend);
        } finally {
            await host.StopAsync(deadline.Token);
        }
        Assert.Collection(spans,
            initial => AssertListeningSpan(initial, reconnect: false),
            retry => AssertListeningSpan(retry, reconnect: true));
        await using var closed = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE application_name = 'host-managed-listener'", admin);
        while((long)(await closed.ExecuteScalarAsync(ct))! != 0)
            await Task.Delay(10, ct);

        spans.Clear();
        const string missingDatabase = "missing-polling-telemetry-test";
        string unavailable = new NpgsqlConnectionStringBuilder(connectionString) { Database = missingDatabase }.ConnectionString;
        var failedServices = new ServiceCollection();
        failedServices.AddPolling(p => p.AddNpgsqlWakeSource(unavailable,
            new Dictionary<string, string[]> { ["jobs"] = ["relay"] }));
        using var failedProvider = failedServices.BuildServiceProvider();
        using CancellationTokenSource stopAttempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var failedWakeSource = Assert.Single(failedProvider.GetServices<IWakeSource>());
        Task attempt = failedWakeSource.RunAsync(control, stopAttempt.Token);
        Activity failed;
        try {
            while(!spans.TryDequeue(out failed!))
                await Task.Delay(10, ct);
        } finally {
            await stopAttempt.CancelAsync();
            await attempt.WaitAsync(deadline.Token);
        }
        Assert.Equal(ActivityStatusCode.Error, failed.Status);
        Assert.Equal("failed", failed.GetTagItem("polling.postgres.outcome"));
        Assert.Equal("postgres", failed.GetTagItem("error.type"));
        Assert.Null(failed.StatusDescription);
        Assert.Empty(failed.Events);
        Assert.Equal(3, failed.TagObjects.Count());
    }

    private static void AssertListeningSpan(Activity span, bool reconnect) {
        Assert.Equal("Wiaoj.Polling.Npgsql.ConnectAndListen", span.OperationName);
        Assert.Equal(ActivityKind.Internal, span.Kind);
        Assert.Equal(reconnect, span.GetTagItem("polling.postgres.reconnect"));
        Assert.Equal("listening", span.GetTagItem("polling.postgres.outcome"));
        Assert.Equal(2, span.TagObjects.Count());
        Assert.Null(span.StatusDescription);
    }

    [Fact]
    public void EachRegistrationKeepsItsOwnListener() {
        var services = new ServiceCollection();
        Dictionary<string, string[]> routes = new() { ["jobs"] = ["relay"] };
        const string first = "Host=localhost;Database=first";
        services.AddPolling(p => {
            Assert.Same(p, p.AddNpgsqlWakeSource(first, routes));
            p.AddNpgsqlWakeSource("Host=localhost;Database=second", routes);
            p.AddNpgsqlWakeSource(first, routes);
        });
        using var provider = services.BuildServiceProvider();
        Assert.Equal(3, provider.GetServices<IWakeSource>().Distinct().Count());
    }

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
        string[] mutableRoutes = ["relay", "other"];
        var registrations = new ServiceCollection();
        registrations.AddPolling(p => p.AddNpgsqlWakeSource(connectionString,
            new Dictionary<string, string[]> { ["work-channel"] = ["relay"], ["more"] = mutableRoutes }));
        mutableRoutes[1] = "not-configured";
        using var provider = registrations.BuildServiceProvider();
        var source = Assert.Single(provider.GetServices<IWakeSource>());
        Assert.Same(source, Assert.Single(provider.GetServices<IWakeSource>()));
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
