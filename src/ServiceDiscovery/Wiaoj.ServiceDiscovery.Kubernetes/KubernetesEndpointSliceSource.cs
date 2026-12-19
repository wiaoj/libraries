using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);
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
        while (!cancellationToken.IsCancellationRequested) {
            await using var session = ObserveAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
            while (await TryMoveAsync(session, cancellationToken).ConfigureAwait(false) is Observation.Value)
                yield return session.Current;

            cancellationToken.ThrowIfCancellationRequested();
            yield return EndpointSnapshot.Withdrawn(_clock.GetUtcNow());
            await Task.Delay(RetryDelay, _clock, cancellationToken).ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    private async IAsyncEnumerable<EndpointSnapshot> ObserveAsync([EnumeratorCancellation] CancellationToken stop) {
        using var initialDeadline = NewDeadline(ListDeadline, stop);
        using EndpointSliceClient? client = _transportOverride is null
            ? await EndpointSliceClient.OpenAsync(_options, initialDeadline.Token).ConfigureAwait(false)
            : null;
        Func<string, CancellationToken, Task<HttpResponseMessage>> send =
            _transportOverride ?? client!.GetAsync;

        // List into a private staging map; only the last page can make it observable.
        var (slices, revision) = await ListAsync(send, initialDeadline.Token).ConfigureAwait(false);
        initialDeadline.Token.ThrowIfCancellationRequested();
        long lastObservation = _clock.GetTimestamp();
        yield return Snapshot(slices, revision);

        while (true) {
            using var watchDeadline = NewDeadline(WatchDeadline, stop);
            var ct = watchDeadline.Token;
            using var response = await send(SliceProtocol.WatchPath(_scope, revision), ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var frames = new JsonFrames(stream, SliceProtocol.MaxWatchEventBytes);
            int events = 0;
            while (await frames.ReadAsync(ct).ConfigureAwait(false) is { } frame) {
                if (++events > SliceProtocol.MaxWatchEvents)
                    throw new InvalidDataException("Kubernetes watch event limit exceeded.");
                revision = ParseFrame(frame, slices);
                ct.ThrowIfCancellationRequested();
                lastObservation = _clock.GetTimestamp();
                yield return Snapshot(slices, revision);
            }

            // Clean EOF doesn't renew the lease. Short reconnects retain the last opaque cursor.
            await Task.Delay(RetryDelay, _clock, stop).ConfigureAwait(false);

            if (_clock.GetElapsedTime(lastObservation) + WatchDeadline + ListDeadline + RetryDelay < SnapshotLease)
                continue;

            // Periodic complete list assures quiet servers without bookmark support can renew the lease.
            using var listDeadline = NewDeadline(ListDeadline, stop);
            (slices, revision) = await ListAsync(send, listDeadline.Token).ConfigureAwait(false);
            listDeadline.Token.ThrowIfCancellationRequested();
            lastObservation = _clock.GetTimestamp();
            yield return Snapshot(slices, revision);
        }
    }

    private async Task<(Dictionary<string, ServiceEndpoint[]> Slices, string Revision)> ListAsync(
        Func<string, CancellationToken, Task<HttpResponseMessage>> send, CancellationToken ct) {
        Dictionary<string, ServiceEndpoint[]> slices = new(StringComparer.Ordinal);
        HashSet<string> visited = new(StringComparer.Ordinal);
        string? continuation = null;
        string? revision = null;
        for (int page = 0; page <= SliceProtocol.MaxSlices; page++) {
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

    private string ParseFrame(ReadOnlyMemory<byte> frame, Dictionary<string, ServiceEndpoint[]> slices) {
        try {
            using var document = JsonDocument.Parse(frame);
            JsonElement message = document.RootElement;
            string kind = SliceProtocol.RequireText(message, "type", 16);
            if (kind == "ERROR")
                throw new InvalidDataException("Kubernetes API ended the watch with an error.");
            JsonElement item = message.GetProperty("object");
            JsonElement metadata = item.GetProperty("metadata");
            string revision = SliceProtocol.Revision(metadata);
            switch (kind) {
                case "ADDED":
                case "MODIFIED":
                    slices[SliceProtocol.Uid(metadata)] = SliceProtocol.ReadSlice(item, _options);
                    break;
                case "DELETED":
                    slices.Remove(SliceProtocol.Uid(metadata));
                    break;
                case "BOOKMARK":
                    break;
                default:
                    throw new InvalidDataException("Kubernetes API returned an unknown watch event.");
            }
            return revision;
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

    private EndpointSnapshot Snapshot(Dictionary<string, ServiceEndpoint[]> slices, string revision) {
        CheckBounds(slices);
        var now = _clock.GetUtcNow();
        return EndpointSnapshot.Complete(revision, now, now + SnapshotLease, slices.Values.SelectMany(x => x)
            .Distinct().OrderBy(x => x.Host, StringComparer.Ordinal).ThenBy(x => x.Port));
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

    private enum Observation { Value, Lost }

    private static async ValueTask<Observation> TryMoveAsync(IAsyncEnumerator<EndpointSnapshot> session, CancellationToken stop) {
        try {
            return await session.MoveNextAsync().ConfigureAwait(false) ? Observation.Value : Observation.Lost;
        }
        catch (Exception ex) when (!stop.IsCancellationRequested &&
            ex is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException or OperationCanceledException
            or CryptographicException) {
            return Observation.Lost;
        }
    }
}
