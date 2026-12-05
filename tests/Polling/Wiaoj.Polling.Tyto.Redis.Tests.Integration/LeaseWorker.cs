using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using Tyto.DependencyInjection;
using Wiaoj.Polling;

if(args.Length != 3 || args[0] is not ("A" or "B")
    || !int.TryParse(args[1], out int port) || port is < 1024 or > 65535
    || !args[2].StartsWith("polling454:", StringComparison.Ordinal))
    throw new ArgumentException("Expected fixture role A|B, owned loopback port, and generated fixture key.");

TimeSpan leaseTtl = Environment.GetEnvironmentVariable("POLLING454_FIXTURE_MODE") switch {
    "graceful" => TimeSpan.FromSeconds(30),
    "loss" => TimeSpan.FromSeconds(8),
    _ => throw new InvalidOperationException("Missing fixture scenario.")
};
using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(75));
CancellationToken ct = watchdog.Token;
var trace = new Trace(args[0]);
var config = new ConfigurationOptions { AbortOnConnectFail = false, ConnectTimeout = 1_000, AsyncTimeout = 1_000 };
config.EndPoints.Add("127.0.0.1", port);
config.Password = Environment.GetEnvironmentVariable("POLLING454_FIXTURE_PASSWORD")
    ?? throw new InvalidOperationException("Missing disposable Redis fixture authentication.");
using ConnectionMultiplexer redis = await ConnectionMultiplexer.ConnectAsync(config).WaitAsync(ct);
HostApplicationBuilder builder = Host.CreateApplicationBuilder();
builder.Logging.ClearProviders();
builder.Services.AddSingleton(trace);
builder.Services.AddTyto(tyto => tyto.UseDistributedLocking(locking => locking.UseRedis(_ => redis)));
builder.Services.AddWiaojPolling(p => {
    p.UseTytoLeaderElector();
    p.AddPoller<LeaseProbe>("fixture", options => {
        options.Leader(args[2], ttl: leaseTtl);
        options.ActiveInterval = TimeSpan.FromSeconds(1);
        options.IdleMin = TimeSpan.FromMilliseconds(100);
        options.MaxSleep = TimeSpan.FromSeconds(1);
    });
});
ServiceDescriptor original = builder.Services.Last(s => s.ServiceType == typeof(ILeaderElector));
if(original.ImplementationType is not { } actual)
    throw new InvalidOperationException("Expected the actual TytoLeaderElector registration.");
builder.Services.Remove(original);
builder.Services.AddSingleton<ILeaderElector>(services =>
    new ObservedElector((ILeaderElector)ActivatorUtilities.CreateInstance(services, actual), trace, ct));
using IHost host = builder.Build();
await host.StartAsync(ct);
trace.Emit("ready");
while(await Console.In.ReadLineAsync(ct) is { } command) {
    switch(command) {
        case "allow-disposal":
            trace.ReleaseGate.TrySetResult();
            break;
        case "ping-store":
            while(true) {
                ct.ThrowIfCancellationRequested();
                try {
                    await redis.GetDatabase().PingAsync().WaitAsync(ct);
                    break;
                }
                catch(RedisConnectionException) {
                    await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
                }
                catch(RedisTimeoutException) {
                    await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
                }
            }
            trace.Emit("store-restored");
            break;
        case "status":
            trace.Emit("status", $"{trace.Starts},{trace.StartsAfterLoss}");
            break;
        case "stop":
            trace.ReleaseGate.TrySetResult();
            await host.StopAsync(ct);
            trace.Emit("stopped");
            return;
        default:
            throw new InvalidOperationException("Unexpected fixture command.");
    }
}
trace.ReleaseGate.TrySetResult();
await host.StopAsync(ct);

internal sealed class Trace(string worker) {
    private readonly object _output = new();
    private int _sequence;
    internal int Starts;
    internal int StartsAfterLoss;
    internal int LossObserved;
    internal int Releasing;
    internal TaskCompletionSource ReleaseGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal bool GateDisposal => worker == "A";

    internal void Emit(string kind, string info = "") {
        lock(this._output) {
            Console.WriteLine($"FIXTURE|{worker}|{Environment.ProcessId}|{++this._sequence}|{kind}|{info}");
        }
    }
}

internal sealed class LeaseProbe(Trace trace) : IPoller {
    public async ValueTask<PollResult> PollAsync(IServiceProvider services, CancellationToken ct) {
        Interlocked.Increment(ref trace.Starts);
        if(Volatile.Read(ref trace.LossObserved) != 0) Interlocked.Increment(ref trace.StartsAfterLoss);
        trace.Emit("work");
        try {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) {
            trace.Emit("work-canceled");
            throw;
        }
        return PollResult.Idle;
    }
}

// Calls the real adapter for all operations; observes admission and gates disposal only in the fixture.
internal sealed class ObservedElector(ILeaderElector actual, Trace trace, CancellationToken watchdog) : ILeaderElector {
    public async ValueTask<ILeaderLease?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct) {
        ILeaderLease? lease = await actual.TryAcquireAsync(key, ttl, ct);
        trace.Emit(lease is null ? "contended" : "acquired");
        return lease is null ? null : new ObservedLease(lease, trace, watchdog);
    }

    private sealed class ObservedLease(ILeaderLease original, Trace trace, CancellationToken watchdog) : ILeaderLease {
        private readonly CancellationTokenRegistration _loss = original.LockLostToken.Register(() => {
            if(Volatile.Read(ref trace.Releasing) != 0) return;
            Volatile.Write(ref trace.LossObserved, 1);
            trace.Emit("provider-loss");
        });
        private int _disposed;

        public CancellationToken LockLostToken => original.LockLostToken;
        public ValueTask<bool> RenewAsync(CancellationToken ct) => original.RenewAsync(ct);

        public async ValueTask DisposeAsync() {
            if(Interlocked.Exchange(ref this._disposed, 1) != 0) return;
            trace.Emit("disposing");
            if(trace.GateDisposal) await trace.ReleaseGate.Task.WaitAsync(watchdog);
            try {
                Volatile.Write(ref trace.Releasing, 1);
                await original.DisposeAsync();
                trace.Emit("disposed-real-handle");
            }
            finally {
                await this._loss.DisposeAsync();
            }
        }
    }
}
