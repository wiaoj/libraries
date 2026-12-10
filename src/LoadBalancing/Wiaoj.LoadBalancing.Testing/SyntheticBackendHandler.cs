using System.Net;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing.Testing;

/// <summary>An in-process backend fixture; it never resolves hosts or sends network traffic.</summary>
public sealed class SyntheticBackendHandler : HttpMessageHandler {
    private readonly object _sync = new();
    private readonly Dictionary<string, Backend> _byLabel = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Backend> _byHost = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<BackendObservation> _observations = new();
    private readonly int _observationLimit;
    private readonly TimeProvider _timeProvider;
    private bool _disposed;

    /// <param name="hostsByLabel">Maps an expected backend label to its distinct synthetic host.</param>
    /// <param name="observationLimit">How many completed attempts to retain.</param>
    /// <param name="timeProvider">Optional time provider for the bounded holds.</param>
    public SyntheticBackendHandler(
        IEnumerable<KeyValuePair<string, string>> hostsByLabel, int observationLimit = 128, TimeProvider? timeProvider = null) {
        Preca.ThrowIfNull(hostsByLabel, static () => new ArgumentNullException(nameof(hostsByLabel)));
        Preca.ThrowIfNegativeOrZero(observationLimit, observationLimit, static value => new ArgumentOutOfRangeException(
            nameof(observationLimit), value, $"observationLimit ('{value}') must be a non-negative and non-zero value."));
        _observationLimit = observationLimit;
        _timeProvider = timeProvider ?? TimeProvider.System;
        foreach ((string label, string host) in hostsByLabel) {
            Preca.ThrowIfNull(label, static () => new ArgumentNullException(nameof(label)));
            Preca.ThrowIfNullOrWhiteSpace(label, static () => new ArgumentException(
                "The value cannot be an empty string or composed entirely of whitespace.", nameof(label)));
            Preca.ThrowIfNull(host, static () => new ArgumentNullException(nameof(host)));
            Preca.ThrowIfNullOrWhiteSpace(host, static () => new ArgumentException(
                "The value cannot be an empty string or composed entirely of whitespace.", nameof(host)));
            var backend = new Backend(label);
            _byLabel.Add(label, backend);
            _byHost.Add(host, backend);
        }
        Preca.ThrowIf(_byLabel.Count == 0,
            static () => new ArgumentException("At least one backend is required.", nameof(hostsByLabel)));
    }

    /// <summary>Sets the HTTP status emitted by future attempts admitted at the specified backend.</summary>
    public void SetStatus(string label, HttpStatusCode status) {
        Preca.ThrowIfLessThan((int)status, 200, (int)status, static value => new ArgumentOutOfRangeException(
            "(int)status", value, $"(int)status ('{value}') must be greater than or equal to '200'."));
        Preca.ThrowIfGreaterThan((int)status, 599, (int)status, static value => new ArgumentOutOfRangeException(
            "(int)status", value, $"(int)status ('{value}') must be less than or equal to '599'."));
        lock (_sync) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _byLabel[label].Status = status;
        }
    }

    /// <summary>Holds newly admitted attempts at the specified backend until released, canceled or timed out.</summary>
    public BackendHold Hold(string label, TimeSpan timeout) {
        Preca.ThrowIf(timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1,
            static () => new ArgumentOutOfRangeException(nameof(timeout)));

        lock (_sync) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Backend backend = _byLabel[label];
            if (backend.Hold is not null)
                throw new InvalidOperationException("This backend already has an active hold.");

            var hold = new BackendHold(timeout, _timeProvider, gate => {
                lock (_sync) {
                    if (ReferenceEquals(backend.Hold, gate))
                        backend.Hold = null;
                    gate.Arrival.TrySetCanceled();
                    gate.Released.TrySetResult();
                }
            });
            backend.Hold = hold;
            return hold;
        }
    }

    /// <summary>Returns a snapshot ordered by attempt completion, oldest retained entry first.</summary>
    public IReadOnlyList<BackendObservation> GetObservations() {
        lock (_sync)
            return _observations.ToArray();
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        string host = request.RequestUri is { IsAbsoluteUri: true } uri
            ? uri.IdnHost
            : throw new InvalidOperationException("The fixture requires an absolute synthetic URI.");
        Backend backend;
        HttpStatusCode status;
        Task? pending = null;
        lock (_sync) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_byHost.TryGetValue(host, out var selected))
                throw new InvalidOperationException("The request was not routed to a configured synthetic backend.");
            backend = selected;
            status = backend.Status;
            if (backend.Hold is { } hold) {
                pending = hold.Released.Task.WaitAsync(hold.Timeout, _timeProvider, cancellationToken);
                hold.Arrival.TrySetResult();
            }
        }

        try {
            if (pending is not null)
                await pending.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            Record(new(backend.Label, BackendOutcome.Response, status));
            return new HttpResponseMessage(status) { Content = new StringContent(backend.Label) };
        } catch (OperationCanceledException) {
            Record(new(backend.Label, BackendOutcome.Canceled, null));
            throw;
        } catch (TimeoutException) {
            Record(new(backend.Label, BackendOutcome.TimedOut, null));
            throw;
        }
    }

    protected override void Dispose(bool disposing) {
        if (disposing) {
            lock (_sync) {
                if (!_disposed) {
                    _disposed = true;
                    foreach (Backend backend in _byLabel.Values) {
                        backend.Hold?.Cancel();
                        backend.Hold = null;
                    }
                }
            }
        }
        base.Dispose(disposing);
    }

    private void Record(BackendObservation observation) {
        lock (_sync) {
            if (_observations.Count == _observationLimit)
                _observations.Dequeue();
            _observations.Enqueue(observation);
        }
    }

    private sealed class Backend(string label) {
        public string Label { get; } = label;
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public BackendHold? Hold { get; set; }
    }
}

/// <summary>Signals the first held arrival and releases future and pending calls on disposal.</summary>
public sealed class BackendHold : IDisposable {
    private readonly Action<BackendHold> _release;
    private readonly TimeProvider _timeProvider;
    internal TaskCompletionSource Arrival { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TimeSpan Timeout { get; }

    internal BackendHold(TimeSpan timeout, TimeProvider timeProvider, Action<BackendHold> release) {
        Timeout = timeout;
        _timeProvider = timeProvider;
        _release = release;
    }

    /// <summary>Waits for an admitted attempt, up to the same bound applied to the hold.</summary>
    public Task WaitForArrivalAsync(CancellationToken cancellationToken = default) =>
        Arrival.Task.WaitAsync(Timeout, _timeProvider, cancellationToken);

    /// <summary>Stops holding new attempts and releases any already waiting.</summary>
    public void Dispose() => _release(this);

    internal void Cancel() {
        Arrival.TrySetCanceled();
        Released.TrySetCanceled();
    }
}

/// <summary>A completed attempt and its terminal outcome at a synthetic backend.</summary>
public readonly record struct BackendObservation(string Label, BackendOutcome Outcome, HttpStatusCode? Status);

public enum BackendOutcome {
    Response,
    Canceled,
    TimedOut
}
