using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.Primitives;

internal static class TelemetryDemo {
    private const string Source = "Wiaoj.LoadBalancing";
    private const string HttpMeter = "Wiaoj.LoadBalancing.Http";
    private const int ReceiverPort = 14318;

    internal static Task RunWithoutExportAsync(CancellationToken token) => RunAsync(export: false, token);
    internal static Task RunWithExportAsync(CancellationToken token) => RunAsync(export: true, token);

    private static async Task RunAsync(bool export, CancellationToken cancellationToken) {
        ResourceBuilder resource = ResourceBuilder.CreateEmpty().AddService("wiaoj-load-balancing-local-demo");
        using TracerProvider? tracing = export ? Sdk.CreateTracerProviderBuilder().SetResourceBuilder(resource)
            .AddSource(Source).AddOtlpExporter(o => Configure(o, "traces")).Build() : null;
        using MeterProvider? metrics = export ? Sdk.CreateMeterProviderBuilder().SetResourceBuilder(resource)
            .AddMeter(Source, HttpMeter).AddOtlpExporter(o => Configure(o, "metrics")).Build() : null;
        using ILoggerFactory? logs = export ? LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Debug)
            .AddOpenTelemetry(o => {
                o.SetResourceBuilder(resource);
                o.IncludeFormattedMessage = true;
                o.AddOtlpExporter(e => Configure(e, "logs"));
            })) : null;

        var clock = new DemoClock();
        EndpointId id = EndpointId.From("synthetic-primary");
        var services = new ServiceCollection();
        if(logs is not null)
            services.AddSingleton(logs);
        services.AddLoadBalancing(builder => {
            builder.AddPool<Uri>([new(id, new Uri("https://backend.example.test/v1/"))],
                _ => new SmoothWeightedRoundRobinPolicy<Uri>(), options => options.Pool = new() {
                    TimeProvider = clock,
                    SlowStart = new(TimeSpan.FromSeconds(5), Percentage.FromInt(25)),
                    PassiveHealth = new() { FailureThreshold = 1, Cooldown = TimeSpan.FromSeconds(2) }
                });
            builder.AddCoalescingExecutor<string, Uri, int>(
                static (_, _, _) => ValueTask.FromResult(42), 2, TimeSpan.FromSeconds(5));
        });
        await using var provider = services.BuildServiceProvider();
        var balancer = provider.GetRequiredService<ILoadBalancer<Uri>>();
        var pool = provider.GetRequiredService<IEndpointPool<Uri>>();

        if(!balancer.TryAcquire(default, out var held))
            throw new InvalidOperationException("The demo backend was not eligible.");
        using(held) {
            if(pool.Endpoints[0].InFlight != 1)
                throw new InvalidOperationException("Expected exactly one active lease.");
            metrics?.ForceFlush(2000);
        }

        using var inner = new SyntheticBackend();
        using var handler = logs is null ? new LoadBalancedHttpMessageHandler(balancer) :
            new LoadBalancedHttpMessageHandler(balancer, new LoadBalancedHttpOptions(), logs);
        handler.InnerHandler = inner;
        using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);

        await SendAsync(HttpStatusCode.ServiceUnavailable);
        if(balancer.TryAcquire(default, out var premature)) {
            premature.Dispose();
            throw new InvalidOperationException("The cooling backend admitted traffic.");
        }
        clock.Advance(TimeSpan.FromSeconds(2));
        await SendAsync(HttpStatusCode.OK);
        await SendAsync(HttpStatusCode.TooManyRequests);
        var executor = provider.GetRequiredService<ICoalescingExecutor<string, int>>();
        var result = await executor.ExecuteAsync("synthetic-private-work-key", cancellationToken);
        if(result.Status != CoalescingStatus.Succeeded || result.Value != 42 || pool.Endpoints[0].InFlight != 0)
            throw new InvalidOperationException("The demo did not complete and release its work.");

        tracing?.ForceFlush(2000);
        metrics?.ForceFlush(2000);
        Console.WriteLine($"Telemetry export {(export ? "enabled for loopback" : "disabled")}. Local outcomes: 503, 200, 429; coalesced value 42; active leases 0.");

        async Task SendAsync(HttpStatusCode expected) {
            inner.Status = expected;
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://logical.example.test/items?secret=fixture-private");
            using var response = await invoker.SendAsync(request, cancellationToken);
            if(response.StatusCode != expected)
                throw new InvalidOperationException("The HTTP adapter altered the synthetic status.");
        }
    }

    internal static void Configure(OtlpExporterOptions options, string signal) {
        options.Endpoint = new Uri($"http://127.0.0.1:{ReceiverPort}/v1/{signal}");
        options.Protocol = OtlpExportProtocol.HttpProtobuf;
        options.Headers = "";
        options.TimeoutMilliseconds = 1000;
        options.HttpClientFactory = static () => new HttpClient(new SocketsHttpHandler {
            AllowAutoRedirect = false, UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(1),
            ConnectCallback = static async (context, token) => {
                if(context.DnsEndPoint.Host != "127.0.0.1" || context.DnsEndPoint.Port != ReceiverPort)
                    throw new HttpRequestException("The demo exporter may only connect to its loopback collector.");
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try {
                    await socket.ConnectAsync(IPAddress.Loopback, ReceiverPort, token);
                    return new NetworkStream(socket, ownsSocket: true);
                } catch {
                    socket.Dispose();
                    throw;
                }
            }
        }) { Timeout = TimeSpan.FromSeconds(1) };
    }

    private sealed class SyntheticBackend : HttpMessageHandler {
        internal HttpStatusCode Status { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(Status));
    }

    private sealed class DemoClock : TimeProvider {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan duration) => _ticks += duration.Ticks;
    }
}
