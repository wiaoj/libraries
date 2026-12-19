using System.Diagnostics;
using System.Net;
using Wiaoj.ServiceDiscovery.Kubernetes;

namespace Wiaoj.ServiceDiscovery.Kubernetes.Tests;

public sealed class LiveEndpointSliceTests {
    [Fact]
    public async Task ScopedTlsClientListsWatchesAndWithdrawsAfterRbacRevocation() {
        DirectoryInfo fixture = new(Require("WIAOJ_KIND_FIXTURE"));
        string kubeconfig = Path.Combine(fixture.FullName, "kubeconfig");
        Uri origin = new(await File.ReadAllTextAsync(Path.Combine(fixture.FullName, "origin"), TestContext.Current.CancellationToken));
        Assert.True(origin.Scheme == "https" && IPAddress.TryParse(origin.Host, out IPAddress? ip) && IPAddress.IsLoopback(ip));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(100));
        CancellationToken ct = timeout.Token;

        var source = new KubernetesEndpointSliceSource(new KubernetesEndpointSliceOptions {
            ApiServer = origin, Namespace = "discovery", ServiceName = "preview", PortName = "http--endpoint-discovery-listener",
            CertificateAuthorityFile = Path.Combine(fixture.FullName, "ca.pem"),
            TokenFile = Path.Combine(fixture.FullName, "token")
        });
        await using var snapshots = source.WatchAsync(ct).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.False(snapshots.Current.IsWithdrawn);
        Assert.Empty(snapshots.Current.Endpoints);

        await Kubectl(kubeconfig, ct, "apply", "-f", Path.Combine(fixture.FullName, "slice.yaml"));
        await Until(snapshots, s => !s.IsWithdrawn && s.Endpoints.Length == 1, forbidWithdrawal: true);
        Assert.Equal("10.96.0.23", Assert.Single(snapshots.Current.Endpoints).Host);
        Assert.Equal(8080, Assert.Single(snapshots.Current.Endpoints).Port);

        await Kubectl(kubeconfig, ct, "patch", "endpointslice", "preview-discovery", "--type=json", "-p",
            "[{\"op\":\"replace\",\"path\":\"/endpoints/0/conditions/ready\",\"value\":false}]");
        await Until(snapshots, s => !s.IsWithdrawn && s.Endpoints.IsEmpty, forbidWithdrawal: true);

        await Kubectl(kubeconfig, ct, "delete", "rolebinding", "endpoint-slice-reader");
        await Until(snapshots, s => s.IsWithdrawn, forbidWithdrawal: false);
    }

    private static async Task Until(IAsyncEnumerator<EndpointSnapshot> snapshots, Func<EndpointSnapshot, bool> predicate, bool forbidWithdrawal) {
        while (await snapshots.MoveNextAsync()) {
            if (forbidWithdrawal)
                Assert.False(snapshots.Current.IsWithdrawn);
            if (predicate(snapshots.Current))
                return;
        }
        Assert.Fail("The Kubernetes adapter ended without the expected membership change.");
    }

    private static async Task Kubectl(string kubeconfig, CancellationToken ct, params string[] arguments) {
        ProcessStartInfo start = new("kubectl") { UseShellExecute = false };
        foreach (string arg in new[] { "--kubeconfig", kubeconfig, "--context", "kind-service-discovery", "-n", "discovery" }.Concat(arguments))
            start.ArgumentList.Add(arg);
        using Process child = Process.Start(start) ?? throw new InvalidOperationException("Could not start kubectl.");
        try {
            await child.WaitForExitAsync(ct);
        }
        finally {
            if (!child.HasExited)
                child.Kill(entireProcessTree: true);
        }
        Assert.Equal(0, child.ExitCode);
    }

    private static string Require(string variable) =>
        Environment.GetEnvironmentVariable(variable) ?? throw new InvalidOperationException(
            "Real Kubernetes test requires the isolated kind fixture from service-discovery-kubernetes.yml.");
}
