using System.Collections.Immutable;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Wiaoj.ServiceDiscovery.Kubernetes;

/// <summary>Observes ready EndpointSlice addresses for one configured Service. Never creates Kubernetes workload resources.</summary>
public sealed class KubernetesEndpointSliceSource : IServiceEndpointSource {
    private static readonly TimeSpan ListDeadline = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan WatchDeadline = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan SnapshotLease = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan QuietReconnectDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxTrustAge = TimeSpan.FromMinutes(2);
    private readonly KubernetesEndpointSliceOptions _options;
    private readonly TimeProvider _clock;
    private readonly string _scope;
    private readonly Func<string, CancellationToken, Task<HttpResponseMessage>>? _transportOverride;

    public KubernetesEndpointSliceSource(KubernetesEndpointSliceOptions options, TimeProvider? timeProvider = null)
        : this(options, timeProvider, null) { }

    internal KubernetesEndpointSliceSource(KubernetesEndpointSliceOptions options, TimeProvider? timeProvider,
        Func<string, CancellationToken, Task<HttpResponseMessage>>? transportOverride) {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _options = options;
        _clock = timeProvider ?? TimeProvider.System;
        _scope = SliceProtocol.ScopePath(options);
        _transportOverride = transportOverride;
    }

    public async IAsyncEnumerable<EndpointSnapshot> WatchAsync([EnumeratorCancellation] CancellationToken cancellationToken = default) {
        int consecutiveFailures = 0;
        while (!cancellationToken.IsCancellationRequested) {
            await using var session = ObserveAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
            ObservationLoss? loss;
            while ((loss = await TryMoveAsync(session, cancellationToken).ConfigureAwait(false)) is null) {
                cancellationToken.ThrowIfCancellationRequested();
                consecutiveFailures = 0;
                yield return session.Current;
            }

            cancellationToken.ThrowIfCancellationRequested();
            EndpointSliceTelemetry.Withdrawn(loss.Value);
            yield return EndpointSnapshot.Withdrawn(_clock.GetUtcNow());
            await Task.Delay(FailureBackoff(consecutiveFailures, Random.Shared.Next(251)), _clock, cancellationToken).ConfigureAwait(false);
            consecutiveFailures = Math.Min(consecutiveFailures + 1, MaxFailureExponent);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    private async IAsyncEnumerable<EndpointSnapshot> ObserveAsync([EnumeratorCancellation] CancellationToken stop) {
        EndpointSliceClient? client = null;
        try {
            long clientStarted = _clock.GetTimestamp();
            long started = clientStarted;
            using var initialDeadline = NewDeadline(ListDeadline, stop);
            if (_transportOverride is null)
                client = await EndpointSliceClient.OpenAsync(_options, initialDeadline.Token).ConfigureAwait(false);

            // A session owns its TLS handler. List into a staging map before publishing.
            var (slices, revision) = await ListAsync(SendAsync, started, ListDeadline, initialDeadline.Token).ConfigureAwait(false);
            var members = SortedMembership(slices);
            var initial = Snapshot(members, revision, started);
            RequireTimely(started, ListDeadline, initialDeadline.Token);
            long lastAuthority = started;
            EndpointSliceTelemetry.ListCompleted(initial, _clock.GetElapsedTime(started));
            yield return initial;

            while (true) {
                TimeSpan remaining = RemainingLease(lastAuthority);
                bool renewTrust = client is not null && _clock.GetElapsedTime(clientStarted) >= MaxTrustAge;
                if (!renewTrust && remaining > WatchDeadline + ListDeadline + QuietReconnectDelay) {
                    EndpointSliceTelemetry.WatchOpened();
                    long watchStarted = _clock.GetTimestamp();
                    using var watchDeadline = NewDeadline(WatchDeadline, stop);
                    var ct = watchDeadline.Token;
                    using var response = await SendAsync(SliceProtocol.WatchPath(_scope, revision), ct).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    using var frames = new JsonFrames(stream, SliceProtocol.MaxWatchEventBytes);
                    int events = 0;
                    while (await frames.ReadAsync(ct).ConfigureAwait(false) is { } frame) {
                        RequireTimely(watchStarted, WatchDeadline, ct);
                        _ = RemainingLease(lastAuthority);
                        if (++events > SliceProtocol.MaxWatchEvents)
                            throw new InvalidDataException("Kubernetes watch event limit exceeded.");
                        var update = ParseFrame(frame, slices);
                        revision = update.Revision;
                        long leaseAnchor = update.KeepsPriorLease ? lastAuthority : watchStarted;
                        if (update.MembershipChanged)
                            members = SortedMembership(slices);
                        var observation = Snapshot(members, revision, leaseAnchor);
                        RequireTimely(watchStarted, WatchDeadline, ct);
                        _ = RemainingLease(lastAuthority);
                        lastAuthority = leaseAnchor;
                        yield return observation;
                    }

                    // Clean EOF is not an observation. Briefly back off and re-evaluate the lease
                    // before resuming from the opaque cursor or performing a complete LIST.
                    RequireTimely(watchStarted, WatchDeadline, ct);
                    _ = RemainingLease(lastAuthority);
                    await Task.Delay(QuietReconnectDelay, _clock, stop).ConfigureAwait(false);
                    continue;
                }

                started = _clock.GetTimestamp();
                TimeSpan budget = remaining < ListDeadline ? remaining : ListDeadline;
                using var listDeadline = NewDeadline(budget, stop);
                if (renewTrust) {
                    var renewed = await EndpointSliceClient.OpenAsync(_options, listDeadline.Token).ConfigureAwait(false);
                    client!.Dispose();
                    client = renewed;
                    clientStarted = started;
                }
                (slices, revision) = await ListAsync(SendAsync, started, budget, listDeadline.Token).ConfigureAwait(false);
                members = SortedMembership(slices);
                var replacement = Snapshot(members, revision, started);
                RequireTimely(started, budget, listDeadline.Token);
                _ = RemainingLease(lastAuthority);
                lastAuthority = started;
                EndpointSliceTelemetry.ListCompleted(replacement, _clock.GetElapsedTime(started));
                yield return replacement;
            }
        }
        finally {
            client?.Dispose();
        }

        Task<HttpResponseMessage> SendAsync(string path, CancellationToken ct) =>
            _transportOverride is { } send ? send(path, ct) : client!.GetAsync(path, ct);
    }

    private const int MaxFailureExponent = 4;

    internal static TimeSpan FailureBackoff(int consecutiveFailures, int jitterMilliseconds) =>
        TimeSpan.FromMilliseconds((1000 << Math.Clamp(consecutiveFailures, 0, MaxFailureExponent)) +
            Math.Clamp(jitterMilliseconds, 0, 250));

    private TimeSpan RemainingLease(long lastAuthority) {
        var remaining = SnapshotLease - _clock.GetElapsedTime(lastAuthority);
        if (remaining <= TimeSpan.Zero)
            throw new TimeoutException("Kubernetes observation lease expired.");
        return remaining;
    }

    private void RequireTimely(long started, TimeSpan deadline, CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        // Buffered or cancellation-insensitive streams may return before a timeout callback runs.
        if (_clock.GetElapsedTime(started) >= deadline)
            throw new TimeoutException("Kubernetes observation exceeded its deadline.");
    }

    private async Task<(Dictionary<string, ServiceEndpoint[]> Slices, string Revision)> ListAsync(
        Func<string, CancellationToken, Task<HttpResponseMessage>> send, long started, TimeSpan budget, CancellationToken ct) {
        Dictionary<string, ServiceEndpoint[]> slices = new(StringComparer.Ordinal);
        HashSet<string> visited = new(StringComparer.Ordinal);
        string? continuation = null;
        string? revision = null;
        for (int page = 0; page <= SliceProtocol.MaxSlices; page++) {
            RequireTimely(started, budget, ct);
            using var response = await send(SliceProtocol.ListPath(_scope, continuation), ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(SliceProtocol.MaxPageBytes + 1);
            try {
                int count = await stream.ReadAtLeastAsync(buffer.AsMemory(0, SliceProtocol.MaxPageBytes + 1),
                    SliceProtocol.MaxPageBytes + 1, false, ct).ConfigureAwait(false);
                if (count > SliceProtocol.MaxPageBytes)
                    throw new InvalidDataException("Kubernetes list page exceeds its size limit.");
                (revision, continuation) = ParsePage(buffer.AsMemory(0, count), slices, revision);
                RequireTimely(started, budget, ct);
                if (string.IsNullOrEmpty(continuation))
                    return (slices, revision);
                if (!visited.Add(continuation))
                    throw new InvalidDataException("Repeated Kubernetes continuation.");
            }
            finally {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        throw new InvalidDataException("Kubernetes list pagination limit exceeded.");
    }

    private (string Revision, bool KeepsPriorLease, bool MembershipChanged) ParseFrame(ReadOnlyMemory<byte> frame, Dictionary<string, ServiceEndpoint[]> slices) {
        try {
            using var document = JsonDocument.Parse(frame);
            JsonElement message = document.RootElement;
            string kind = SliceProtocol.RequireText(message, "type", 16);
            if (kind == "ERROR") {
                ObservationLoss reason = ObservationLoss.ApiRejected;
                if (message.TryGetProperty("object", out JsonElement status) && status.ValueKind == JsonValueKind.Object &&
                    status.TryGetProperty("code", out JsonElement code) && code.ValueKind == JsonValueKind.Number &&
                    code.TryGetInt32(out int number))
                    reason = StatusLoss((HttpStatusCode)number);
                throw new WatchStatusException(reason);
            }
            JsonElement item = message.GetProperty("object");
            JsonElement metadata = item.GetProperty("metadata");
            string revision = SliceProtocol.Revision(metadata);
            bool hasEndpoints = item.TryGetProperty("endpoints", out JsonElement endpoints);
            if (kind == "DELETED" && hasEndpoints && endpoints.ValueKind is not (JsonValueKind.Null or JsonValueKind.Array))
                throw new InvalidDataException("Invalid EndpointSlice deletion field.");
            bool keepsPriorLease = (hasEndpoints && (endpoints.ValueKind == JsonValueKind.Null ||
                    (endpoints.ValueKind == JsonValueKind.Array && endpoints.GetArrayLength() == 0))) ||
                (kind == "DELETED" && !hasEndpoints);
            bool membershipChanged = false;
            switch (kind) {
                case "ADDED":
                case "MODIFIED":
                    string uid = SliceProtocol.Uid(metadata);
                    var updated = SliceProtocol.ReadSlice(item, _options);
                    membershipChanged = slices.TryGetValue(uid, out var previous)
                        ? !previous.AsSpan().SequenceEqual(updated)
                        : updated.Length != 0;
                    slices[uid] = updated;
                    CheckBounds(slices);
                    break;
                case "DELETED":
                    keepsPriorLease = keepsPriorLease || !SliceProtocol.ValidateDeletionScope(item, _options);
                    membershipChanged = slices.Remove(SliceProtocol.Uid(metadata), out var removed) && removed.Length != 0;
                    break;
                case "BOOKMARK":
                    break;
                default:
                    throw new InvalidDataException("Kubernetes API returned an unknown watch event.");
            }
            return (revision, keepsPriorLease, membershipChanged);
        }
        catch (Exception ex) when (IsShapeError(ex)) {
            throw new InvalidDataException("Malformed Kubernetes watch frame.", ex);
        }
    }

    private (string Revision, string? Continuation) ParsePage(ReadOnlyMemory<byte> page,
        Dictionary<string, ServiceEndpoint[]> slices, string? revision) {
        try {
            using var doc = JsonDocument.Parse(page);
            JsonElement metadata = doc.RootElement.GetProperty("metadata");
            string pageRevision = SliceProtocol.Revision(metadata);
            if (revision is not null && revision != pageRevision)
                throw new InvalidDataException("Kubernetes pagination did not preserve the snapshot revision.");
            foreach (JsonElement slice in doc.RootElement.GetProperty("items").EnumerateArray()) {
                if (!slices.TryAdd(SliceProtocol.Uid(slice.GetProperty("metadata")), SliceProtocol.ReadSlice(slice, _options)))
                    throw new InvalidDataException("Duplicate EndpointSlice in Kubernetes list.");
                CheckBounds(slices);
            }
            return (pageRevision, SliceProtocol.OptionalText(metadata, "continue", 8192));
        }
        catch (Exception ex) when (IsShapeError(ex)) {
            throw new InvalidDataException("Malformed Kubernetes list page.", ex);
        }
    }

    private static bool IsShapeError(Exception ex) =>
        ex is JsonException or KeyNotFoundException or InvalidOperationException;

    private static ImmutableArray<ServiceEndpoint> SortedMembership(Dictionary<string, ServiceEndpoint[]> slices) =>
        slices.Values.SelectMany(x => x).Distinct()
            .OrderBy(x => x.Host, StringComparer.Ordinal).ThenBy(x => x.Port).ToImmutableArray();

    private EndpointSnapshot Snapshot(ImmutableArray<ServiceEndpoint> members, string revision, long acquisitionStarted) {
        var now = _clock.GetUtcNow();
        // Map the remaining monotonic budget to the neutral snapshot's wall-clock API.
        // The last LIST page or another buffered frame on the same WATCH earns no extra time.
        return EndpointSnapshot.Complete(revision, now, now + RemainingLease(acquisitionStarted), members);
    }

    private static void CheckBounds(Dictionary<string, ServiceEndpoint[]> slices) {
        if (slices.Count > SliceProtocol.MaxSlices || slices.Values.Sum(x => x.Length) > SliceProtocol.MaxEndpoints)
            throw new InvalidDataException("Kubernetes membership exceeds its size limit.");
    }

    private static CancellationTokenSource NewDeadline(TimeSpan timeout, CancellationToken stop) {
        var combined = CancellationTokenSource.CreateLinkedTokenSource(stop);
        combined.CancelAfter(timeout);
        return combined;
    }

    private static async ValueTask<ObservationLoss?> TryMoveAsync(IAsyncEnumerator<EndpointSnapshot> session, CancellationToken stop) {
        try {
            return await session.MoveNextAsync().ConfigureAwait(false) ? null : ObservationLoss.StreamEnded;
        }
        catch (Exception ex) when (!stop.IsCancellationRequested &&
            ex is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException or OperationCanceledException
            or CryptographicException or TimeoutException) {
            return ex switch {
                WatchStatusException status => status.Reason,
                HttpRequestException { StatusCode: { } code } => StatusLoss(code),
                TimeoutException or OperationCanceledException => ObservationLoss.Timeout,
                UnauthorizedAccessException or CryptographicException => ObservationLoss.Identity,
                InvalidDataException => ObservationLoss.InvalidObservation,
                _ => ObservationLoss.Transport
            };
        }
    }

    private static ObservationLoss StatusLoss(HttpStatusCode status) => status switch {
        HttpStatusCode.Unauthorized => ObservationLoss.Unauthenticated,
        HttpStatusCode.Forbidden => ObservationLoss.Forbidden,
        HttpStatusCode.Gone => ObservationLoss.CursorExpired,
        HttpStatusCode.TooManyRequests => ObservationLoss.Throttled,
        HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => ObservationLoss.Timeout,
        _ => ObservationLoss.ApiRejected
    };

    private sealed class WatchStatusException(ObservationLoss reason) : IOException("Kubernetes API ended the watch with an error.") {
        internal ObservationLoss Reason { get; } = reason;
    }
}
