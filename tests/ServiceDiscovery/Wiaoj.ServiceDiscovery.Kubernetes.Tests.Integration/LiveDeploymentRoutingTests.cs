using System.Diagnostics;
using System.Net;
using System.Net.Http;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.ServiceDiscovery;
using Wiaoj.ServiceDiscovery.Kubernetes;

namespace Wiaoj.ServiceDiscovery.Kubernetes.Tests;

public sealed class LiveDeploymentRoutingTests {
    private static readonly TimeSpan MaximumLease = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan ExpirySlack = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(150);

    [Fact]
    public async Task ARealPodReplacementChangesRoutingAndStalledDiscoveryStopsNewTraffic() {
        string fixture = Environment.GetEnvironmentVariable("WIAOJ_KIND_ROLLOUT_FIXTURE") ??
            throw new InvalidOperationException("Use the isolated Kind rollout workflow entry point.");
        var upstream = new Uri((await File.ReadAllTextAsync(Path.Combine(fixture, "rollout-origin"),
            TestContext.Current.CancellationToken)).Trim());
        Assert.True(upstream.Scheme == Uri.UriSchemeHttps && IPAddress.TryParse(upstream.Host, out IPAddress? ip) &&
            IPAddress.IsLoopback(ip) && upstream.Port == 6443);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(150));
        CancellationToken ct = timeout.Token;
        await using var relay = new StalledDiscoveryRelay(new IPEndPoint(IPAddress.Loopback, upstream.Port));
        var source = new KubernetesEndpointSliceSource(new() {
            ApiServer = relay.Origin,
            Namespace = "discovery-rollout",
            ServiceName = "ready-probe",
            ServiceUid = (await File.ReadAllTextAsync(Path.Combine(fixture, "rollout-service-uid"), ct)).Trim(),
            PortName = "http",
            CertificateAuthorityFile = Path.Combine(fixture, "ca.pem"),
            TokenFile = Path.Combine(fixture, "rollout-token")
        });

        var view = new ServiceMembershipView();
        Task observing = view.ObserveAsync(source, ct);
        using HttpClient probe = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) {
            Timeout = TimeSpan.FromSeconds(3)
        };
        probe.DefaultRequestHeaders.ConnectionClose = true;
        int dispatched = 0;
        try {
            EndpointSnapshot old = await WaitForAsync(view, s => s?.Endpoints.Length == 1, ct)
                ?? throw new InvalidOperationException("Initial Pod membership is missing.");
            ServiceEndpoint oldEndpoint = Assert.Single(old.Endpoints);
            string oldPod = Assert.IsType<string>(await RouteAsync());
            Assert.StartsWith("ready-probe-", oldPod, StringComparison.Ordinal);

            await KubectlAsync(fixture, ct, "rollout", "restart", "deployment/ready-probe");
            await KubectlAsync(fixture, ct, "rollout", "status", "deployment/ready-probe", "--timeout=65s");
            EndpointSnapshot cut = await WaitForAsync(view, s => s is { Endpoints.Length: 1 } && !s.Endpoints.Contains(oldEndpoint), ct)
                ?? throw new InvalidOperationException("Replacement Pod membership is missing.");
            ServiceEndpoint replacement = Assert.Single(cut.Endpoints);
            Assert.NotEqual(oldEndpoint, replacement);
            string newPod = Assert.IsType<string>(await RouteAsync());
            Assert.StartsWith("ready-probe-", newPod, StringComparison.Ordinal);
            Assert.NotEqual(oldPod, newPod);
            Assert.Equal(newPod, await RouteAsync());

            // Stall only this consumer's real API connections. The backend stays reachable.
            relay.Stall();
            await Task.Delay(MaximumLease + ExpirySlack, ct);
            Assert.Null(view.Read());
            int before = dispatched;
            for(int attempt = 0; attempt < 3; attempt++)
                Assert.Null(await RouteAsync());
            Assert.Equal(before, dispatched);
            Assert.Equal(newPod, await HostnameAsync(replacement));
        }
        finally {
            await timeout.CancelAsync();
            try { await observing; }
            catch(OperationCanceledException) when (ct.IsCancellationRequested) { }
        }

        async Task<string?> RouteAsync() {
            EndpointSnapshot? current = view.Read();
            if(current is null || current.Endpoints.IsEmpty)
                return null;

            ServiceEndpoint selected = Assert.Single(current.Endpoints);
            dispatched++;
            return await HostnameAsync(selected);
        }

        async Task<string> HostnameAsync(ServiceEndpoint endpoint) {
            Uri uri = new UriBuilder(Uri.UriSchemeHttp, endpoint.Host, endpoint.Port, "/").Uri;
            using HttpResponseMessage response = await probe.GetAsync(uri, ct);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadAsStringAsync(ct)).Trim();
        }
    }

    [Fact]
    public async Task TheRealProviderFeedsTheBridgeIntoAnEndpointPool() {
        string fixture = Environment.GetEnvironmentVariable("WIAOJ_KIND_ROLLOUT_FIXTURE") ??
            throw new InvalidOperationException("Use the isolated Kind rollout workflow entry point.");
        var upstream = new Uri((await File.ReadAllTextAsync(Path.Combine(fixture, "rollout-origin"),
            TestContext.Current.CancellationToken)).Trim());

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken ct = timeout.Token;
        await using var relay = new StalledDiscoveryRelay(new IPEndPoint(IPAddress.Loopback, upstream.Port));
        var source = new KubernetesEndpointSliceSource(new() {
            ApiServer = relay.Origin,
            Namespace = "discovery-rollout",
            ServiceName = "ready-probe",
            ServiceUid = (await File.ReadAllTextAsync(Path.Combine(fixture, "rollout-service-uid"), ct)).Trim(),
            PortName = "http",
            CertificateAuthorityFile = Path.Combine(fixture, "ca.pem"),
            TokenFile = Path.Combine(fixture, "rollout-token")
        });

        BridgePool pool = new();
        var bridge = new ServiceDiscoveryEndpointPoolBridge<string>(pool,
            endpoint => $"{endpoint.Host}:{endpoint.Port}");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task run = bridge.RunAsync(source, incarnation: 1, stop.Token).AsTask();
        await pool.FirstUpdate.Task.WaitAsync(TimeSpan.FromSeconds(60), ct);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        EndpointDefinition<string> endpoint = Assert.Single(pool.Last);
        Assert.Equal(endpoint.Id.Value, endpoint.Endpoint);
        Assert.Equal(1, pool.Updates);
    }

    private sealed class BridgePool : IEndpointPool<string> {
        public int Updates { get; private set; }
        public EndpointDefinition<string>[] Last { get; private set; } = [];
        public TaskCompletionSource FirstUpdate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IReadOnlyList<IEndpointState<string>> Endpoints => [];
        public void UpdateEndpoints(IEnumerable<EndpointDefinition<string>> definitions) {
            this.Last = definitions.ToArray();
            this.Updates++;
            this.FirstUpdate.TrySetResult();
        }
        public bool SetEnabled(EndpointId endpointId, bool isEnabled) => false;
        public ValueTask<bool> DrainAsync(EndpointId endpointId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(false);
    }

    private static async Task<EndpointSnapshot?> WaitForAsync(ServiceMembershipView view,
            Func<EndpointSnapshot?, bool> accept, CancellationToken ct) {
        using var timer = new PeriodicTimer(PollInterval);
        while(true) {
            ct.ThrowIfCancellationRequested();
            EndpointSnapshot? current = view.Read();
            if(accept(current))
                return current;
            await timer.WaitForNextTickAsync(ct);
        }
    }

    private static async Task KubectlAsync(string fixture, CancellationToken ct, params string[] arguments) {
        ProcessStartInfo start = new("kubectl") { UseShellExecute = false };
        foreach(string arg in new[] { "--kubeconfig", Path.Combine(fixture, "rollout-kubeconfig"),
                "--context", "kind-service-discovery", "-n", "discovery-rollout" }.Concat(arguments))
            start.ArgumentList.Add(arg);
        using Process child = Process.Start(start) ?? throw new InvalidOperationException("Could not start pinned kubectl.");
        try {
            await child.WaitForExitAsync(ct);
        }
        finally {
            if(!child.HasExited)
                child.Kill(entireProcessTree: true);
        }
        Assert.Equal(0, child.ExitCode);
    }
}
