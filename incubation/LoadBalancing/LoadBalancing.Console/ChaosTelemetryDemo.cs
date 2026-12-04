using System.Diagnostics.Metrics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.Testing;

internal static class ChaosTelemetryDemo {
    private const string DemoMeter = "Wiaoj.LoadBalancing.LocalChaos";
    private const string PrimaryLabel = "primary";
    private const string BackupLabel = "backup";
    private const string PrimaryHost = "primary.example.test";
    private const string BackupHost = "backup.example.test";
    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(4);

    internal static async Task RunAsync(CancellationToken token) {
        using var meter = new Meter(DemoMeter);
        Counter<long> deliveries = meter.CreateCounter<long>("wiaoj.load_balancing.demo.deliveries", "{request}");
        using var metrics = Sdk.CreateMeterProviderBuilder()
            .SetResourceBuilder(ResourceBuilder.CreateEmpty().AddService("wiaoj-load-balancing-chaos-demo"))
            .AddMeter(DemoMeter, "Wiaoj.LoadBalancing", "Wiaoj.LoadBalancing.Http")
            .AddOtlpExporter(options => TelemetryDemo.Configure(options, "metrics"))
            .Build();

        var clock = new ScenarioClock();
        var services = new ServiceCollection();
        services.AddLoadBalancing(builder => builder.AddPool<Uri>(
            [new(EndpointId.From(PrimaryLabel), new Uri($"https://{PrimaryHost}/")),
             new(EndpointId.From(BackupLabel), new Uri($"https://{BackupHost}/"))],
            _ => new RoundRobinPolicy<Uri>(), options => options.Pool = new() {
                TimeProvider = clock,
                PassiveHealth = new() { FailureThreshold = 1, Cooldown = Cooldown }
            }));
        await using var provider = services.BuildServiceProvider();
        var balancer = provider.GetRequiredService<ILoadBalancer<Uri>>();
        var pool = provider.GetRequiredService<IEndpointPool<Uri>>();
        using var backend = new SyntheticBackendHandler(new Dictionary<string, string> {
            [PrimaryLabel] = PrimaryHost,
            [BackupLabel] = BackupHost
        });
        using var handler = new LoadBalancedHttpMessageHandler(balancer) { InnerHandler = backend };
        using var client = new HttpMessageInvoker(handler, disposeHandler: false);

        await RequireBothAsync("baseline");
        backend.SetStatus(PrimaryLabel, HttpStatusCode.ServiceUnavailable);
        bool observedFailure = false;
        for(int i = 0; i < 2 && !observedFailure; i++) {
            var response = await RequestAsync("fault");
            observedFailure = response is (PrimaryLabel, HttpStatusCode.ServiceUnavailable);
            Require(observedFailure || response is (BackupLabel, HttpStatusCode.OK), "Unexpected fault response.");
        }
        Require(observedFailure, "Primary did not fail.");
        Console.WriteLine("Fault: the original request returned HTTP 503 (no automatic retry).");

        for(int i = 0; i < 6; i++)
            Require(await RequestAsync("failover") is (BackupLabel, HttpStatusCode.OK), "Traffic did not stay on backup.");
        Console.WriteLine("Failover: backup returned HTTP 200 for all 6 requests.");

        backend.SetStatus(PrimaryLabel, HttpStatusCode.OK);
        clock.Advance(Cooldown + TimeSpan.FromMilliseconds(1));
        await RequireBothAsync("recovered");
        Require(pool.Endpoints.All(endpoint => endpoint.InFlight == 0), "Leases were not released.");
        Require(metrics.ForceFlush(3000), "Metrics flush timed out.");

        async Task RequireBothAsync(string phase) {
            int primary = 0;
            int backup = 0;
            for(int i = 0; i < 4; i++) {
                switch(await RequestAsync(phase)) {
                    case (PrimaryLabel, HttpStatusCode.OK): primary++; break;
                    case (BackupLabel, HttpStatusCode.OK): backup++; break;
                    default: throw new InvalidOperationException($"Unexpected response in {phase}.");
                }
            }
            Require(primary == 2 && backup == 2, $"Expected two successful requests per backend in {phase}.");
            Console.WriteLine($"{phase}: primary {primary}, backup {backup}; all HTTP 200.");
        }

        async Task<(string Label, HttpStatusCode Status)> RequestAsync(string phase) {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://logical.example.test/health");
            using var response = await client.SendAsync(request, token);
            string label = await response.Content.ReadAsStringAsync(token);
            deliveries.Add(1,
                new KeyValuePair<string, object?>("phase", phase),
                new KeyValuePair<string, object?>("backend", label),
                new KeyValuePair<string, object?>("status", ((int)response.StatusCode).ToString()));
            return (label, response.StatusCode);
        }
    }

    private static void Require(bool condition, string error) {
        if(!condition)
            throw new InvalidOperationException(error);
    }

    // Move past cooldown without tying correctness to wall-clock sleeps.
    private sealed class ScenarioClock : TimeProvider {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        internal void Advance(TimeSpan elapsed) => _timestamp += elapsed.Ticks;
    }
}
