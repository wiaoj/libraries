using System.Globalization;
using System.IO.Pipes;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;
using Wiaoj.Primitives;
using Wiaoj.Resilience;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Resilience;

public sealed class RedisRetryBudgetProcessWorker {
    public static bool IsChild => Environment.GetEnvironmentVariable(RedisCounterChild.PipeVariable) is not null;

    [Fact(SkipUnless = nameof(IsChild), Skip = "Only the parent Redis retry-budget integration test starts this worker.")]
    public async Task Run_child_commands() {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken ct = timeout.Token;
        await using NamedPipeClientStream pipe = new(".", Environment.GetEnvironmentVariable(RedisCounterChild.PipeVariable)!,
            PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(ct);
        using StreamReader input = new(pipe, leaveOpen: true);
        await using StreamWriter output = new(pipe, leaveOpen: true) { AutoFlush = true };
        ConfigurationOptions options = ConfigurationOptions.Parse(Assert.IsType<string>(await input.ReadLineAsync(ct)));
        _ = RedisCounterProcessWorker.LoopbackEndpoint(options);
        options.AsyncTimeout = 45_000;
        options.BacklogPolicy = BacklogPolicy.FailFast;
        options.ReconnectRetryPolicy = new LinearRetry(100);
        string prefix = Assert.IsType<string>(await input.ReadLineAsync(ct));
        await using ConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(options).WaitAsync(ct);
        var services = new ServiceCollection();
        services.AddDistributedCounter(counter => counter.UseRedis(connection));
        await using ServiceProvider provider = services.BuildServiceProvider();
        ICounterStorage storage = provider.GetRequiredService<ICounterStorage>();
        await Write(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

        string? armed = null;
        while(await input.ReadLineAsync(ct) is { } command) {
            string[] parts = command.Split(' ', 2);
            string response;
            switch(parts[0]) {
                case "arm":
                    Assert.Null(armed);
                    armed = parts[1];
                    response = "armed";
                    break;
                case "go":
                    response = await RunAsync(Assert.IsType<string>(armed));
                    armed = null;
                    break;
                case "run":
                    response = await RunAsync(parts[1]);
                    break;
                case "up":
                case "down":
                    bool required = parts[0] == "up";
                    using(var stateDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct)) {
                        stateDeadline.CancelAfter(TimeSpan.FromSeconds(15));
                        while(connection.IsConnected != required) {
                            await Task.Delay(TimeSpan.FromMilliseconds(20), stateDeadline.Token);
                        }
                    }
                    response = "ok";
                    break;
                case "exit":
                    await Write("bye");
                    return;
                default:
                    throw new InvalidOperationException("Unknown Redis retry-budget child command.");
            }
            await Write(response);
        }

        Task Write(string message) => output.WriteLineAsync(message.AsMemory(), ct);

        async Task<string> RunAsync(string key) {
            var retryOptions = new RetryOptions { Delay = TimeSpan.Zero, Jitter = Percentage.Zero };
            retryOptions.UseRetryBudget(RetryBudget.Distributed(storage, new CounterKey(prefix + key), 1, TimeSpan.FromMinutes(2)));
            var retry = new RetryStrategy(retryOptions);
            int calls = 0;
            int result = await retry.ExecuteAsync("catalog",
                _ => ValueTask.FromResult(++calls == 1 ? 503 : 200),
                static status => status == 503, ct);
            return string.Create(CultureInfo.InvariantCulture, $"{calls}:{result}");
        }
    }
}
