using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Wiaoj.ServiceDiscovery.Kubernetes;

namespace Wiaoj.ServiceDiscovery.Kubernetes.Tests;

public sealed class EndpointSliceTests {
    private static CancellationToken Stop => TestContext.Current.CancellationToken;
    private static KubernetesEndpointSliceOptions Options => new() {
        Namespace = "discovery", ServiceName = "preview", PortName = "http", ServiceUid = "owner"
    };

    [Fact]
    public async Task PartialListIsNeverObservableAndOpaqueRevisionIsEscaped() {
        int calls = 0;
        var source = new KubernetesEndpointSliceSource(Options, null, (path, _) => Task.FromResult(++calls switch {
            1 => Reply(Page("opaque/+?", "next/+?", Slice("a", "10.96.0.2"))),
            2 => path.EndsWith("continue=next%2F%2B%3F", StringComparison.Ordinal)
                ? Reply(Page("opaque/+?", "", Slice("b", "10.96.0.2"), Slice("v6", "fd00::1", "IPv6")))
                : throw new Xunit.Sdk.XunitException("Continuation was not escaped."),
            3 => path.EndsWith("resourceVersion=opaque%2F%2B%3F", StringComparison.Ordinal)
                ? Watch(new { type = "DELETED", @object = new { metadata = new { uid = "a", resourceVersion = "another" } } })
                : throw new Xunit.Sdk.XunitException("Watch did not use the list cursor."),
            _ => throw new Xunit.Sdk.XunitException("Unexpected request.")
        }));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal(2, calls);
        Assert.Equal("opaque/+?", snapshots.Current.Revision);
        Assert.Equal(new[] { "10.96.0.2", "fd00::1" }, snapshots.Current.Endpoints.Select(x => x.Host));
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal(2, snapshots.Current.Endpoints.Length);
    }

    [Fact]
    public async Task FailedContinuationDoesNotLeakFirstPageAndCanRecoverWithEmptyList() {
        int calls = 0;
        var source = new KubernetesEndpointSliceSource(Options, null, (_, _) => Task.FromResult(++calls switch {
            1 => Reply(Page("one", "next", Slice("a", "10.96.0.2"))),
            2 => new HttpResponseMessage(HttpStatusCode.Gone),
            3 => Reply(Page("two", "")),
            _ => throw new Xunit.Sdk.XunitException("Unexpected request.")
        }));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(snapshots.Current.IsWithdrawn);
        Assert.True(await snapshots.MoveNextAsync());
        Assert.False(snapshots.Current.IsWithdrawn);
        Assert.Empty(snapshots.Current.Endpoints);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task WatchHttpFailureWithdrawsPreviouslyPublishedMembership(HttpStatusCode status) {
        int calls = 0;
        var source = new KubernetesEndpointSliceSource(Options, null, (_, _) => Task.FromResult(++calls == 1
            ? Reply(Page("one", "", Slice("a", "10.96.0.2")))
            : new HttpResponseMessage(status)));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Single(snapshots.Current.Endpoints);
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(snapshots.Current.IsWithdrawn);
    }

    [Fact]
    public async Task WatchReconnectPreservesBookmarkUntilErrorThenRelists() {
        int calls = 0;
        var source = new KubernetesEndpointSliceSource(Options, null, (path, _) => Task.FromResult(++calls switch {
            1 => Reply(Page("first", "", Slice("a", "10.96.0.2"))),
            2 => Watch(new { type = "BOOKMARK", @object = new { metadata = new { resourceVersion = "bookmark" } } }),
            3 => path.EndsWith("resourceVersion=bookmark", StringComparison.Ordinal)
                ? Watch(new { type = "ERROR", @object = new { code = 410 } })
                : throw new Xunit.Sdk.XunitException("Watch did not resume from bookmark."),
            4 => Reply(Page("new", "")),
            _ => throw new Xunit.Sdk.XunitException("Unexpected request.")
        }));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal("bookmark", snapshots.Current.Revision);
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(snapshots.Current.IsWithdrawn);
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal("new", snapshots.Current.Revision);
        Assert.Empty(snapshots.Current.Endpoints);
    }

    [Fact]
    public async Task MembershipRejectsWrongScopeOwnerFamilyAndNonReadyTerminatingOrUdpAddresses() {
        var source = new KubernetesEndpointSliceSource(Options, null, (_, _) => Task.FromResult(Reply(Page("ok", "",
            Slice("good", "10.96.0.2"),
            Slice("other-service", "10.96.0.3", service: "other"),
            Slice("other-namespace", "10.96.0.4", ns: "other"),
            Slice("other-owner", "10.96.0.5", owner: "other"),
            Slice("unready", "10.96.0.6", ready: false),
            Slice("terminating", "10.96.0.7", terminating: true),
            Slice("udp", "10.96.0.8", protocol: "UDP"),
            Slice("mismatch", "fd00::1"),
            Slice("loopback", "127.0.0.1")))));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal("10.96.0.2", Assert.Single(snapshots.Current.Endpoints).Host);
    }

    [Fact]
    public async Task MismatchedPageRevisionFailsClosed() {
        int calls = 0;
        var source = new KubernetesEndpointSliceSource(Options, null, (_, _) => Task.FromResult(++calls == 1
            ? Reply(Page("revision-a", "next", Slice("a", "10.96.0.2")))
            : Reply(Page("revision-b", ""))));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(snapshots.Current.IsWithdrawn);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task CancellationInterruptsAnOutstandingKubernetesRequest() {
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new KubernetesEndpointSliceSource(Options, null, async (_, ct) => {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("Request unexpectedly completed.");
        });
        await using var snapshots = source.WatchAsync(stop.Token).GetAsyncEnumerator();
        Task<bool> pending = snapshots.MoveNextAsync().AsTask();
        await entered.Task.WaitAsync(Stop);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await pending; });
    }

    private static HttpResponseMessage Reply(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    private static HttpResponseMessage Watch(object body) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body) + "\n") };
    private static object Page(string revision, string next, params object[] items) => new {
        metadata = new { resourceVersion = revision, @continue = next }, items
    };
    private static object Slice(string uid, string address, string family = "IPv4", string ns = "discovery",
        string service = "preview", string owner = "owner", bool ready = true, bool terminating = false, string protocol = "TCP") => new {
        metadata = new {
            uid, @namespace = ns, labels = new Dictionary<string, string> { ["kubernetes.io/service-name"] = service },
            ownerReferences = new[] { new { apiVersion = "v1", kind = "Service", name = service, uid = owner } }
        },
        addressType = family, ports = new[] { new { name = "http", port = 8080, protocol } },
        endpoints = new[] { new { addresses = new[] { address }, conditions = new { ready, terminating } } }
    };
}
