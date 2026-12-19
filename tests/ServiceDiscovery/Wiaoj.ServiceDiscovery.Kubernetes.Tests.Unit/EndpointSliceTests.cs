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
    public async Task QuietWatchRelistsBeforeItsLastObservationExpires() {
        int calls = 0;
        ManualClock clock = new();
        var source = new KubernetesEndpointSliceSource(Options, clock, (path, _) => {
            switch (++calls) {
                case 1: return Task.FromResult(Reply(Page("one", "", Slice("a", "10.96.0.2"))));
                case 2:
                    Assert.Contains("watch=true", path);
                    clock.Advance(TimeSpan.FromSeconds(20));
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") });
                case 3:
                    Assert.DoesNotContain("watch=true", path);
                    clock.Advance(TimeSpan.FromSeconds(14));
                    return Task.FromResult(Reply(Page("two", "", Slice("a", "10.96.0.2"))));
                default: throw new Xunit.Sdk.XunitException("Unexpected request.");
            }
        });
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        EndpointSnapshot first = snapshots.Current;
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(first.IsFreshAt(snapshots.Current.ObservedAt));
        Assert.Equal("two", snapshots.Current.Revision);
        Assert.Single(snapshots.Current.Endpoints);
    }

    [Fact]
    public async Task AllowedPodCidrsFurtherNarrowEligibleUnicast() {
        KubernetesEndpointSliceOptions options = new() {
            Namespace = "discovery", ServiceName = "preview", PortName = "http",
            AllowedPodNetworks = [IPNetwork.Parse("10.96.0.0/24"), IPNetwork.Parse("fe80::/10"), IPNetwork.Parse("64:ff9b::/96")]
        };
        var source = new KubernetesEndpointSliceSource(options, null, (_, _) => Task.FromResult(Reply(Page("ok", "",
            Slice("permitted", "10.96.0.2"),
            Slice("out-of-range", "10.96.1.2"),
            Slice("scoped", "fe80::1", "IPv6"),
            Slice("translated", "64:ff9b::a9fe:a9fe", "IPv6")))));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal("10.96.0.2", Assert.Single(snapshots.Current.Endpoints).Host);
    }

    private sealed class ManualClock : TimeProvider {
        private TimeSpan _elapsed;
        private TimeSpan _wallShift;
        internal void ShiftWallClock(TimeSpan duration) => _wallShift += duration;
        internal void Advance(TimeSpan duration) => _elapsed += duration;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _elapsed.Ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch + _elapsed + _wallShift;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepeatedContinuationOrDuplicateSliceUidCannotCommitAList(bool duplicateUid) {
        int calls = 0;
        var source = new KubernetesEndpointSliceSource(Options, null, (_, _) => Task.FromResult(++calls switch {
            1 => Reply(Page("same", "cursor", Slice("first", "10.96.0.2"))),
            2 when duplicateUid => Reply(Page("same", "", Slice("first", "10.96.0.3"))),
            2 => Reply(Page("same", "cursor", Slice("second", "10.96.0.3"))),
            _ => throw new Xunit.Sdk.XunitException("Repeated cursor should not be requested again.")
        }));
        await AssertWithdrawnBeforePublishing(source);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task OversizedListPageWithdrawsBeforeParsingOrPublishing() {
        var source = new KubernetesEndpointSliceSource(Options, null, (_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new ByteArrayContent(new byte[SliceProtocol.MaxPageBytes + 1])
            }));
        await AssertWithdrawnBeforePublishing(source);
    }

    [Fact]
    public async Task SliceCountAboveMembershipLimitWithdraws() {
        object[] items = Enumerable.Range(0, SliceProtocol.MaxSlices + 1)
            .Select(n => Slice($"uid-{n}", "10.96.0.2", zeroBackends: true)).ToArray();
        var source = new KubernetesEndpointSliceSource(Options, null, (_, _) =>
            Task.FromResult(Reply(Page("list", "", items))));
        await AssertWithdrawnBeforePublishing(source);
    }

    [Fact]
    public async Task EndpointCountAboveMembershipLimitWithdraws() {
        // Spread the minimum over-cap fixture across valid-sized objects.
        const int perSlice = 1000;
        object[] items = Enumerable.Range(0, (SliceProtocol.MaxEndpoints / perSlice) + 1)
            .Select(n => (object)new {
                metadata = new {
                    uid = $"uid-{n}", @namespace = "discovery",
                    labels = new Dictionary<string, string> { ["kubernetes.io/service-name"] = "preview" }
                },
                addressType = "IPv4",
                ports = new[] { new { name = "http", protocol = "TCP", port = 8080 } },
                endpoints = Enumerable.Range(n * perSlice, Math.Min(perSlice, SliceProtocol.MaxEndpoints + 1 - n * perSlice))
                    .Select(a => new {
                        addresses = new[] { $"10.96.{a / 256}.{a % 256}" },
                        conditions = new { ready = true }
                    }).ToArray()
            }).ToArray();
        var options = new KubernetesEndpointSliceOptions { Namespace = "discovery", ServiceName = "preview", PortName = "http" };
        var source = new KubernetesEndpointSliceSource(options, null, (_, _) => Task.FromResult(Reply(Page("list", "", items))));
        await AssertWithdrawnBeforePublishing(source);
    }

    [Fact]
    public async Task WatchEventCountLimitWithdrawsWithoutPublishingOverLimitFrame() {
        int calls = 0;
        string frame = "{\"type\":\"BOOKMARK\",\"object\":{\"metadata\":{\"resourceVersion\":\"progress\"}}}\n";
        string payload = string.Concat(Enumerable.Repeat(frame, SliceProtocol.MaxWatchEvents + 1));
        var source = new KubernetesEndpointSliceSource(Options, new ManualClock(), (_, _) =>
            Task.FromResult(++calls == 1 ? Reply(Page("list", "", Slice("ready", "10.96.0.2"))) :
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) }));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        for (int n = 0; n < SliceProtocol.MaxWatchEvents; n++) {
            Assert.True(await snapshots.MoveNextAsync());
            Assert.Equal("progress", snapshots.Current.Revision);
        }
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(snapshots.Current.IsWithdrawn);
    }

    [Fact]
    public void ExcessPodCidrCountIsRejectedBeforeOpeningTransport() {
        var cidr = IPNetwork.Parse("10.96.0.0/24");
        var options = new KubernetesEndpointSliceOptions {
            Namespace = "discovery", ServiceName = "preview", PortName = "http",
            AllowedPodNetworks = System.Collections.Immutable.ImmutableArray.CreateRange(Enumerable.Repeat(cidr, 65))
        };
        Assert.Throws<ArgumentException>(() => new KubernetesEndpointSliceSource(options));
    }

    private static async Task AssertWithdrawnBeforePublishing(KubernetesEndpointSliceSource source) {
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(snapshots.Current.IsWithdrawn);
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
    public async Task SuccessfulPaginationPublishesOnlyRemainingLeaseFromFirstRequest() {
        ManualClock clock = new();
        int calls = 0;
        var source = new KubernetesEndpointSliceSource(Options, clock, (_, _) => {
            clock.Advance(TimeSpan.FromSeconds(7));
            return Task.FromResult(++calls == 1
                ? Reply(Page("snapshot", "next", Slice("a", "10.96.0.2")))
                : Reply(Page("snapshot", "", Slice("b", "10.96.0.3"))));
        });
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.False(snapshots.Current.IsWithdrawn);
        Assert.Equal(2, snapshots.Current.Endpoints.Length);
        Assert.Equal(TimeSpan.FromSeconds(31), snapshots.Current.ValidUntil - snapshots.Current.ObservedAt);
    }

    [Fact]
    public async Task AlreadyBufferedWatchFramesDoNotExtendTheStreamLease() {
        ManualClock clock = new();
        int calls = 0;
        string Frame(string revision) => JsonSerializer.Serialize(new {
            type = "BOOKMARK", @object = new { metadata = new { resourceVersion = revision } }
        }) + "\n";
        var source = new KubernetesEndpointSliceSource(Options, clock, (_, _) => {
            if (++calls == 1)
                return Task.FromResult(Reply(Page("list", "")));
            clock.Advance(TimeSpan.FromSeconds(5));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(Frame("first") + Frame("second"))
            });
        });
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal("first", snapshots.Current.Revision);
        DateTimeOffset expiry = snapshots.Current.ValidUntil;
        Assert.Equal(TimeSpan.FromSeconds(40), expiry - snapshots.Current.ObservedAt);
        clock.Advance(TimeSpan.FromSeconds(6));
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal("second", snapshots.Current.Revision);
        Assert.Equal(expiry, snapshots.Current.ValidUntil);
        Assert.Equal(TimeSpan.FromSeconds(34), expiry - snapshots.Current.ObservedAt);
    }

    [Fact]
    public async Task BookmarksKeepCachedOrderAndARealMutationReplacesTheMembership() {
        ManualClock clock = new();
        int calls = 0;
        string Bookmark(string rev) => JsonSerializer.Serialize(new {
            type = "BOOKMARK", @object = new { metadata = new { resourceVersion = rev } }
        }) + "\n";
        string update = JsonSerializer.Serialize(new {
            type = "MODIFIED", @object = Slice("b", "10.96.0.3", revision: "changed")
        }) + "\n";
        var source = new KubernetesEndpointSliceSource(Options, clock, (_, _) => Task.FromResult(++calls == 1
            ? Reply(Page("list", "", Slice("b", "10.96.0.9"), Slice("a", "10.96.0.2")))
            : new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(Bookmark("first") + update + Bookmark("last"))
            }));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        var initial = snapshots.Current;
        Assert.Equal(new[] { "10.96.0.2", "10.96.0.9" }, initial.Endpoints.Select(e => e.Host));
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal("first", snapshots.Current.Revision);
        Assert.Equal(initial.ValidUntil.AddSeconds(2), snapshots.Current.ValidUntil);
        Assert.Equal(initial.Endpoints.AsEnumerable(), snapshots.Current.Endpoints.AsEnumerable());
        var watchExpiry = snapshots.Current.ValidUntil;
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal("changed", snapshots.Current.Revision);
        Assert.Equal(new[] { "10.96.0.2", "10.96.0.3" }, snapshots.Current.Endpoints.Select(e => e.Host));
        var changed = snapshots.Current;
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal("last", snapshots.Current.Revision);
        Assert.Equal(changed.Endpoints.AsEnumerable(), snapshots.Current.Endpoints.AsEnumerable());
        Assert.Equal(watchExpiry, snapshots.Current.ValidUntil);
    }

    [Fact]
    public async Task DelayedPaginatedListCannotPublishAfterDeadline() {
        ManualClock clock = new();
        int calls = 0;
        var source = new KubernetesEndpointSliceSource(Options, clock, (_, _) => {
            clock.Advance(TimeSpan.FromSeconds(8));
            return Task.FromResult(++calls == 1
                ? Reply(Page("late", "next", Slice("a", "10.96.0.2")))
                : Reply(Page("late", "", Slice("b", "10.96.0.3"))));
        });
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(snapshots.Current.IsWithdrawn);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(-60)]
    [InlineData(60)]
    public async Task LateBufferedWatchFrameCannotRenewAfterDeadlineDespiteWallClockJump(int wallShiftMinutes) {
        ManualClock clock = new();
        int calls = 0;
        var source = new KubernetesEndpointSliceSource(Options, clock, (_, _) =>
            Task.FromResult(++calls == 1 ? Reply(Page("list", "", Slice("a", "10.96.0.2"))) :
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    "\r\n{\"type\":\"BOOKMARK\",\"object\":{\"metadata\":{\"resourceVersion\":\"one\"}}}\r\n" +
                    "{\"type\":\"BOOKMARK\",\"object\":{\"metadata\":{\"resourceVersion\":\"late\"}}}\r\n") }));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal("one", snapshots.Current.Revision);
        clock.Advance(TimeSpan.FromSeconds(26));
        clock.ShiftWallClock(TimeSpan.FromMinutes(wallShiftMinutes));
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(snapshots.Current.IsWithdrawn);
    }

    [Fact]
    public async Task QuietRelistCannotRenewAfterThePriorMonotonicLeaseExpires() {
        ManualClock clock = new();
        int calls = 0;
        var source = new KubernetesEndpointSliceSource(Options, clock, (path, _) => {
            return ++calls switch {
                1 => Task.FromResult(Reply(Page("one", "", Slice("a", "10.96.0.2")))),
                2 => Quiet(),
                3 => LateRelist(),
                _ => throw new Xunit.Sdk.XunitException("Unexpected request.")
            };

            Task<HttpResponseMessage> Quiet() {
                Assert.Contains("watch=true", path);
                clock.Advance(TimeSpan.FromSeconds(24));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") });
            }

            Task<HttpResponseMessage> LateRelist() {
                Assert.DoesNotContain("watch=true", path);
                clock.Advance(TimeSpan.FromSeconds(22));
                return Task.FromResult(Reply(Page("too-late", "", Slice("b", "10.96.0.3"))));
            }
        });
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(snapshots.Current.IsWithdrawn);
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData("an-endpoint-with-a-long-but-valid-first-dns-label.another-cluster-discovery-label.example")]
    [InlineData("an-endpoint-with-a-long-but-valid-first-dns-label.another-cluster-discovery-label.example.")]
    public async Task ValidLongFqdnSliceDoesNotHideReadyIpSlice(string fqdn) {
        var source = new KubernetesEndpointSliceSource(Options, null, (_, _) => Task.FromResult(
            Reply(Page("list", "", Slice("ip", "10.96.0.2"), Slice("dns", fqdn, family: "FQDN")))));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.False(snapshots.Current.IsWithdrawn);
        Assert.Equal("10.96.0.2", Assert.Single(snapshots.Current.Endpoints).Host);
    }

    [Theory]
    [InlineData("uppercase.Example")]
    [InlineData("single-label")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.example")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task MalformedFqdnStillWithdraws(string fqdn) {
        var source = new KubernetesEndpointSliceSource(Options, null, (_, _) => Task.FromResult(
            Reply(Page("list", "", Slice("dns", fqdn, family: "FQDN")))));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(snapshots.Current.IsWithdrawn);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SparseDeleteDoesNotRenewAndMalformedDeleteWithdraws(bool malformed) {
        ManualClock clock = new();
        int calls = 0;
        using var deleted = JsonDocument.Parse(malformed
            ? "{\"metadata\":{\"uid\":\"deleted\",\"resourceVersion\":\"watch\"},\"endpoints\":{}}"
            : "{\"metadata\":{\"uid\":\"deleted\",\"resourceVersion\":\"watch\"}}");
        var source = new KubernetesEndpointSliceSource(Options, clock, (_, _) => Task.FromResult(++calls == 1
            ? Reply(Page("list", "", Slice("ready", "10.96.0.2"), Slice("deleted", "10.96.0.3")))
            : Watch(new { type = "DELETED", @object = deleted.RootElement })));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        var expiry = snapshots.Current.ValidUntil;
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal(malformed, snapshots.Current.IsWithdrawn);
        if (!malformed) {
            Assert.Equal("10.96.0.2", Assert.Single(snapshots.Current.Endpoints).Host);
            Assert.Equal(expiry, snapshots.Current.ValidUntil);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("[{}]")]
    [InlineData("[null]")]
    public async Task FullScopedDeleteRenewsOnlyAfterStructuralValidation(string? malformedEndpoints) {
        ManualClock clock = new();
        int calls = 0;
        // False readiness is a valid structure, even though it cannot select anything.
        var deleted = System.Text.Json.JsonSerializer.SerializeToNode(
            Slice("deleted", "10.96.0.3", ready: false, revision: "watch"))!.AsObject();
        if (malformedEndpoints is not null)
            deleted["endpoints"] = System.Text.Json.Nodes.JsonNode.Parse(malformedEndpoints);
        var source = new KubernetesEndpointSliceSource(Options, clock, (_, _) => Task.FromResult(++calls == 1
            ? Reply(Page("list", "", Slice("ready", "10.96.0.2"), Slice("deleted", "10.96.0.3")))
            : Watch(new { type = "DELETED", @object = deleted })));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        var first = snapshots.Current;
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal(malformedEndpoints is not null, snapshots.Current.IsWithdrawn);
        if (malformedEndpoints is null) {
            Assert.Equal("10.96.0.2", Assert.Single(snapshots.Current.Endpoints).Host);
            Assert.Equal(first.ValidUntil.AddSeconds(2), snapshots.Current.ValidUntil);
        }
    }

    [Fact]
    public async Task NullEndpointSliceCoexistsWithReadySliceInAuthoritativeList() {
        var source = new KubernetesEndpointSliceSource(Options, null, (_, _) => Task.FromResult(
            Reply(Page("list", "", Slice("ready", "10.96.0.2"), Slice("empty", "10.96.0.3", zeroBackends: true)))));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.False(snapshots.Current.IsWithdrawn);
        Assert.Equal("10.96.0.2", Assert.Single(snapshots.Current.Endpoints).Host);
    }

    [Theory]
    [InlineData("MODIFIED")]
    [InlineData("DELETED")]
    public async Task NullEndpointChangeRemovesOnlyItsSliceWithoutExtendingLease(string eventType) {
        ManualClock clock = new();
        int calls = 0;
        object cleared = Slice("cleared", "10.96.0.3", zeroBackends: true, revision: "watch");
        Assert.Equal(JsonValueKind.Null, JsonSerializer.SerializeToElement(cleared).GetProperty("endpoints").ValueKind);
        var source = new KubernetesEndpointSliceSource(Options, clock, (_, _) => {
            if (++calls == 1)
                return Task.FromResult(Reply(Page("list", "", Slice("ready", "10.96.0.2"), Slice("cleared", "10.96.0.3"))));
            // Advance after the request-start anchor was captured, before the frame is read.
            clock.Advance(TimeSpan.FromSeconds(1));
            return Task.FromResult(Watch(new { type = eventType, @object = cleared }));
        });
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal(2, snapshots.Current.Endpoints.Length);
        var original = snapshots.Current;
        // Distinguish prior LIST authority from the new timely WATCH's own anchor.
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await snapshots.MoveNextAsync());
        Assert.False(snapshots.Current.IsWithdrawn);
        Assert.Equal("10.96.0.2", Assert.Single(snapshots.Current.Endpoints).Host);
        Assert.Equal(TimeSpan.FromSeconds(2), snapshots.Current.ObservedAt - original.ObservedAt);
        Assert.Equal(original.ValidUntil, snapshots.Current.ValidUntil);
    }

    [Theory]
    [InlineData("{\"metadata\":{\"uid\":\"broken\",\"namespace\":\"discovery\",\"labels\":{\"kubernetes.io/service-name\":\"preview\"}},\"addressType\":\"IPv4\"}")]
    [InlineData("{\"metadata\":{\"uid\":\"broken\",\"namespace\":\"discovery\",\"labels\":{\"kubernetes.io/service-name\":\"preview\"}},\"addressType\":\"IPv4\",\"endpoints\":{}}")]
    public async Task MissingOrMalformedEndpointsStillWithdraw(string json) {
        using var malformed = JsonDocument.Parse(json);
        var options = new KubernetesEndpointSliceOptions { Namespace = "discovery", ServiceName = "preview", PortName = "http" };
        var source = new KubernetesEndpointSliceSource(options, null,
            (_, _) => Task.FromResult(Reply(Page("bad", "", malformed.RootElement))));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(snapshots.Current.IsWithdrawn);
    }

    [Fact]
    public async Task MalformedMatchedSliceIsNotAuthoritativeEmpty() {
        var malformed = new {
            metadata = new { uid = "a", @namespace = "discovery", labels = new Dictionary<string, string> { ["kubernetes.io/service-name"] = "preview" },
                ownerReferences = new[] { new { apiVersion = "v1", kind = "Service", name = "preview", uid = "owner" } } },
            addressType = "IPv4", ports = new[] { new { name = "http", protocol = "TCP", port = 8080 } },
            endpoints = new[] { new { addresses = new[] { "10.96.0.2" }, conditions = new { ready = true, terminating = "not-a-boolean" } } }
        };
        var source = new KubernetesEndpointSliceSource(Options, null,
            (_, _) => Task.FromResult(Reply(Page("bad", "", malformed))));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(snapshots.Current.IsWithdrawn);
    }

    [Theory]
    [InlineData(0, 0, 1000)]
    [InlineData(1, 250, 2250)]
    [InlineData(2, 1, 4001)]
    [InlineData(int.MaxValue, 250, 16250)]
    public void RecoveryDelayIsBoundedAndNotSynchronized(int failures, int jitter, int milliseconds) =>
        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), KubernetesEndpointSliceSource.FailureBackoff(failures, jitter));

    [Theory]
    [InlineData("http--endpoint-discovery-listener")]
    [InlineData("123")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task ServicePortDnsLabelMatchesEndpointSlicePort(string portName) {
        var options = new KubernetesEndpointSliceOptions {
            Namespace = "discovery", ServiceName = "preview", PortName = portName
        };
        var source = new KubernetesEndpointSliceSource(options, null, (_, _) => Task.FromResult(Reply(
            Page("ok", "", Slice("a", "10.96.0.2", portName: portName)))));
        await using var snapshots = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal(8080, Assert.Single(snapshots.Current.Endpoints).Port);
    }

    [Theory]
    [InlineData("")]
    [InlineData("UPPER")]
    [InlineData("-http")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void RejectsInvalidOrUnnamedConfiguredPort(string portName) {
        var options = new KubernetesEndpointSliceOptions {
            Namespace = "discovery", ServiceName = "preview", PortName = portName
        };
        Assert.Throws<ArgumentException>(() => new KubernetesEndpointSliceSource(options));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("service uid")]
    [InlineData("service\u00a0uid")]
    [InlineData("service\r\nuid")]
    [InlineData("service\u0001uid")]
    [InlineData("service\u007fuid")]
    public void RejectsWhitespaceOrControlsInServiceUid(string uid) {
        var options = new KubernetesEndpointSliceOptions {
            Namespace = "discovery", ServiceName = "preview", PortName = "http", ServiceUid = uid
        };
        Assert.Throws<ArgumentException>(() => new KubernetesEndpointSliceSource(options));
    }

    [Theory]
    [InlineData("http://example.test/")]
    [InlineData("https://example.test/prefix/..")]
    [InlineData("https://example.test/#fragment")]
    [InlineData("https://example.test:/")]
    [InlineData("https://[::1]:/")]
    [InlineData("https://user@example.test/")]
    [InlineData("https://example.test/?query=1")]
    public void ApiOriginIsRootOnlyHttps(string origin) {
        var options = new KubernetesEndpointSliceOptions {
            Namespace = "discovery", ServiceName = "preview", PortName = "http", ApiServer = new Uri(origin)
        };
        Assert.Throws<ArgumentException>(() => new KubernetesEndpointSliceSource(options));
    }

    [Fact]
    public async Task CancellationDoesNotPublishAnotherAlreadyBufferedWatchFrame() {
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        int calls = 0;
        var source = new KubernetesEndpointSliceSource(Options, null, (_, _) =>
            Task.FromResult(++calls == 1 ? Reply(Page("list", "")) :
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    "{\"type\":\"BOOKMARK\",\"object\":{\"metadata\":{\"resourceVersion\":\"one\"}}}\n{\"type\":\"BOOKMARK\",\"object\":{\"metadata\":{\"resourceVersion\":\"two\"}}}\n") }));
        await using var snapshots = source.WatchAsync(stop.Token).GetAsyncEnumerator();
        Assert.True(await snapshots.MoveNextAsync());
        Assert.True(await snapshots.MoveNextAsync());
        Assert.Equal("one", snapshots.Current.Revision);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await snapshots.MoveNextAsync(); });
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
        string service = "preview", string owner = "owner", bool ready = true, bool terminating = false, string protocol = "TCP", string portName = "http", bool zeroBackends = false, string? revision = null) => new {
        metadata = new {
            uid, @namespace = ns, resourceVersion = revision, labels = new Dictionary<string, string> { ["kubernetes.io/service-name"] = service },
            ownerReferences = new[] { new { apiVersion = "v1", kind = "Service", name = service, uid = owner } }
        },
        addressType = family, ports = new[] { new { name = portName, port = 8080, protocol } },
        endpoints = zeroBackends ? null : new[] { new { addresses = new[] { address }, conditions = new { ready, terminating } } }
    };
}
