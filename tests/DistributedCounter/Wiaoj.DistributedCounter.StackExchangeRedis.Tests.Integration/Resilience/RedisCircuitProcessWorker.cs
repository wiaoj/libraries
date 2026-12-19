using System.Globalization;
using System.IO.Pipes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using StackExchange.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;
using Wiaoj.Resilience;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Resilience;

public sealed class RedisCircuitProcessWorker {
    private static readonly TimeSpan BreakDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CompositeRetry = TimeSpan.FromSeconds(4);
    public static bool IsChild => Environment.GetEnvironmentVariable(RedisCounterChild.PipeVariable) is not null;

    [Fact(SkipUnless = nameof(IsChild), Skip = "Only the parent Redis circuit integration test starts this worker.")]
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
        options.BacklogPolicy = BacklogPolicy.FailFast;
        string prefix = Assert.IsType<string>(await input.ReadLineAsync(ct));
        await using ConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(options).WaitAsync(ct);
        const string policyName = "redis-circuit-process";
        var services = new ServiceCollection();
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 9, 10, 1, 2, 3, TimeSpan.Zero));
        services.AddSingleton<TimeProvider>(clock);
        services.AddDistributedCounter(counter => counter.UseRedisConnection(connection));
        // Use the same registration as a real consumer: the Resilience builder
        // selects immediate storage for circuit state, not the counter default.
        services.AddWiaojResilience(resilience => resilience.AddConsecutiveBreaker(policyName, circuit => {
            circuit.BreakDuration = BreakDuration;
            circuit.FailureThreshold = 2;
            circuit.KeyPrefix = prefix;
        }));
        await using ServiceProvider provider = services.BuildServiceProvider();
        ICircuitBreaker breaker = provider.GetRequiredService<ICircuitBreakerFactory>().Create(policyName);
        var downstream = new DenyingTier();
        var composite = new CompositeCircuitBreaker(breaker, downstream);
        await Write(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

        string? armedKey = null;
        while(await input.ReadLineAsync(ct) is { } command) {
            string[] parts = command.Split(' ', 2);
            string key = parts.Length == 2 ? parts[1] : "";
            string result;
            switch(parts[0]) {
                case "acquire":
                    result = Format(await breaker.TryAcquireAsync(key, ct));
                    break;
                case "trip":
                    await breaker.OnFailureAsync(key, ct);
                    await breaker.OnFailureAsync(key, ct);
                    result = "ok";
                    break;
                case "advance":
                    clock.Advance(BreakDuration);
                    result = "ok";
                    break;
                case "composite":
                    int calls = downstream.Calls;
                    var decision = await composite.TryAcquireAsync(key, ct);
                    Assert.False(decision.IsAllowed);
                    Assert.Equal(CompositeRetry, decision.RetryAfter);
                    Assert.Equal(calls + 1, downstream.Calls);
                    result = "RolledBack";
                    break;
                case "arm":
                    Assert.Null(armedKey);
                    armedKey = key;
                    result = "armed";
                    break;
                case "go":
                    result = Format(await breaker.TryAcquireAsync(Assert.IsType<string>(armedKey), ct));
                    armedKey = null;
                    break;
                case "success":
                    await breaker.OnSuccessAsync(key, ct);
                    result = "ok";
                    break;
                case "exit":
                    await Write("bye");
                    return;
                default:
                    throw new InvalidOperationException("Unknown Redis circuit child command.");
            }
            await Write(result);
        }

        Task Write(string message) => output.WriteLineAsync(message.AsMemory(), ct);
    }

    private static string Format(CircuitExecutionDecision decision) =>
        decision.IsAllowed ? decision.State.ToString() : "Denied";

    private sealed class DenyingTier : ICircuitBreaker {
        public int Calls { get; private set; }

        public ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            this.Calls++;
            return ValueTask.FromResult(CircuitExecutionDecision.Denied(CompositeRetry));
        }

        public ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(CircuitState.Closed);

        public ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Unexpected downstream success.");

        public ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Unexpected downstream failure.");
    }
}
