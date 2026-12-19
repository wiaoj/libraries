using System.Globalization;
using System.IO.Pipes;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

public sealed class RedisCounterProcessWorker {
    public static bool IsChild => Environment.GetEnvironmentVariable(RedisCounterChild.PipeVariable) is not null;

    [Fact(SkipUnless = nameof(IsChild), Skip = "Only the parent Redis integration test starts this worker.")]
    public async Task Run_child_commands() {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        CancellationToken ct = timeout.Token;
        string pipeName = Environment.GetEnvironmentVariable(RedisCounterChild.PipeVariable)!;
        await using NamedPipeClientStream pipe = new(".", pipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(ct);
        using StreamReader input = new(pipe, leaveOpen: true);
        await using StreamWriter output = new(pipe, leaveOpen: true) { AutoFlush = true };

        ConfigurationOptions options = ConfigurationOptions.Parse(Assert.IsType<string>(await input.ReadLineAsync(ct)));
        _ = LoopbackEndpoint(options);
        options.AsyncTimeout = 45_000;
        options.BacklogPolicy = BacklogPolicy.FailFast;
        options.ReconnectRetryPolicy = new LinearRetry(100);
        string name = Assert.IsType<string>(await input.ReadLineAsync(ct));
        await using ConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(options).WaitAsync(ct);
        IServiceCollection services = new ServiceCollection();
        services.AddSingleton<IConnectionMultiplexer>(connection);
        services.AddDistributedCounter(builder => {
            builder.UseRedisConnection();
            builder.AddBufferedCounter<ProcessCounterTag>();
        });
        await using ServiceProvider node = services.BuildServiceProvider();
        IDistributedCounter counter = node.GetRequiredService<IDistributedCounter<ProcessCounterTag>>().ForKey(name);
        IDistributedCounterService service = node.GetRequiredService<IDistributedCounterService>();
        Assert.Equal(0, (await counter.GetValueAsync(ct)).Value);
        await output.WriteLineAsync($"{Environment.ProcessId}\t{counter.Key.Value}".AsMemory(), ct);

        while(await input.ReadLineAsync(ct) is { } line) {
            string[] command = line.Split(' ');
            string response;
            try {
                switch(command[0]) {
                    case "work": {
                        int writes = int.Parse(command[1], CultureInfo.InvariantCulture);
                        int stride = int.Parse(command[2], CultureInfo.InvariantCulture);
                        for(int i = 1; i <= writes; i++) {
                            await counter.IncrementAsync(1, CounterExpiry.FromMinutes(3), ct);
                            if(i % stride == 0) await service.FlushAllAsync(ct);
                        }
                        await service.FlushAllAsync(ct);
                        response = "ok";
                        break;
                    }
                    case "refresh":
                        await counter.IncrementAsync(0, CounterExpiry.FromMinutes(3), ct);
                        await service.FlushAllAsync(ct);
                        response = (await counter.GetValueAsync(ct)).Value.ToString(CultureInfo.InvariantCulture);
                        break;
                    case "value":
                        response = (await counter.GetValueAsync(ct)).Value.ToString(CultureInfo.InvariantCulture);
                        break;
                    case "add":
                        CounterExpiry expiry = command[2] == "ttl" ? CounterExpiry.FromMinutes(3) : CounterExpiry.Infinite;
                        await counter.IncrementAsync(long.Parse(command[1], CultureInfo.InvariantCulture), expiry, ct);
                        response = "ok";
                        break;
                    case "flush":
                        await service.FlushAllAsync(ct);
                        response = "ok";
                        break;
                    case "up":
                    case "down":
                        bool required = command[0] == "up";
                        while(connection.IsConnected != required) await Task.Delay(TimeSpan.FromMilliseconds(20), ct);
                        response = "ok";
                        break;
                    case "reconcile":
                        await counter.SetAsync(long.Parse(command[1], CultureInfo.InvariantCulture), CounterExpiry.FromMinutes(3), ct);
                        response = "ok";
                        break;
                    case "exit":
                        await output.WriteLineAsync("bye".AsMemory(), ct);
                        return;
                    default: throw new InvalidOperationException("Unknown child process command.");
                }
            }
            catch(RedisException ex) { response = "redis-error:" + ex.GetType().Name; }
            catch(InvalidOperationException ex) when(ex.Message.Contains("unknown storage outcome", StringComparison.Ordinal)) {
                response = "unknown";
            }
            await output.WriteLineAsync(response.AsMemory(), ct);
        }
    }

    internal static IPEndPoint LoopbackEndpoint(ConfigurationOptions options) => Assert.Single(options.EndPoints) switch {
        IPEndPoint address when IPAddress.IsLoopback(address.Address) => address,
        DnsEndPoint dns when StringComparer.OrdinalIgnoreCase.Equals(dns.Host, "localhost") => new(IPAddress.Loopback, dns.Port),
        _ => throw new InvalidOperationException("Counter child processes only use a single loopback Redis endpoint.")
    };

    private sealed class ProcessCounterTag;
}
