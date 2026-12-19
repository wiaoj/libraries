using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Xunit;

namespace Wiaoj.ServiceDiscovery.Tests.Unit;

public sealed class ServiceMembershipViewTests {
    private static readonly DateTimeOffset Epoch = DateTimeOffset.UnixEpoch;

    [Fact]
    public async Task DelayedDeliveryDoesNotExtendTheRemainingLeaseWhenUtcRollsBack() {
        var clock = new ControlledClock();
        clock.Utc = Epoch.AddSeconds(20);
        var view = new ServiceMembershipView(clock);
        var source = new ControlledSource();
        using var stop = new CancellationTokenSource();
        Task watch = view.ObserveAsync(source, stop.Token);

        var snapshot = Complete();
        await source.DeliverAsync(snapshot);
        clock.Utc = Epoch.AddSeconds(12);
        clock.Elapsed = TimeSpan.FromSeconds(10).Ticks - 1;
        Assert.Same(snapshot, view.Read());
        clock.Elapsed++;
        Assert.Null(view.Read());
        clock.Utc = Epoch.AddSeconds(23);
        Assert.Null(view.Read());
        await source.CompleteAsync(watch);
    }

    [Fact]
    public async Task ObservedForwardJumpPermanentlyInvalidatesDeliveryButNotANewObservation() {
        var clock = new ControlledClock();
        var view = new ServiceMembershipView(clock);
        var source = new ControlledSource();
        Task watch = view.ObserveAsync(source);

        var original = Complete();
        await source.DeliverAsync(original);
        Assert.Same(original, view.Read());
        clock.Utc = Epoch.AddSeconds(30);
        Assert.Null(view.Read());
        clock.Utc = Epoch;
        Assert.Null(view.Read());

        var fresh = Complete();
        await source.DeliverAsync(fresh);
        Assert.Same(fresh, view.Read());
        await source.CompleteAsync(watch);
        Assert.Null(view.Read());
    }

    [Fact]
    public async Task CompleteEmptyAndWithdrawalRemainDistinct() {
        var clock = new ControlledClock();
        var view = new ServiceMembershipView(clock);
        var source = new ControlledSource();
        Task watch = view.ObserveAsync(source);

        var empty = EndpointSnapshot.Complete("empty", Epoch, Epoch.AddSeconds(30), []);
        await source.DeliverAsync(empty);
        Assert.Same(empty, view.Read());
        await source.DeliverAsync(EndpointSnapshot.Withdrawn(Epoch));
        Assert.Null(view.Read());
        await source.CompleteAsync(watch);
    }

    [Fact]
    public async Task ReplacedStreamCannotPublishOrClearReplacement() {
        var view = new ServiceMembershipView(new ControlledClock());
        var previous = new ControlledSource();
        var replacement = new ControlledSource();
        Task oldWatch = view.ObserveAsync(previous);
        await previous.DeliverAsync(Complete());
        Assert.NotNull(view.Read());

        Task watch = view.ObserveAsync(replacement);
        Assert.Null(view.Read());
        var current = Complete();
        await replacement.DeliverAsync(current);
        await previous.DeliverAsync(EndpointSnapshot.Withdrawn(Epoch));
        await previous.CompleteAsync(oldWatch);
        Assert.Same(current, view.Read());
        await replacement.CompleteAsync(watch);
        Assert.Null(view.Read());
    }

    [Fact]
    public async Task CancellationAndFailureRemoveCurrentMembership() {
        var view = new ServiceMembershipView(new ControlledClock());
        var source = new ControlledSource();
        using var stop = new CancellationTokenSource();
        Task watch = view.ObserveAsync(source, stop.Token);
        await source.DeliverAsync(Complete());
        stop.Cancel();
        Assert.Null(view.Read());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watch.WaitAsync(TimeSpan.FromSeconds(5)));

        var failing = new ControlledSource();
        Task next = view.ObserveAsync(failing);
        await failing.DeliverAsync(Complete());
        Assert.NotNull(view.Read());
        failing.Fail(new InvalidOperationException("source failed"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => next.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(view.Read());
    }

    [Fact]
    public async Task StaleAndFutureDeliveriesAreNotAdmittedAfterClockChanges() {
        var clock = new ControlledClock { Utc = Epoch.AddSeconds(30) };
        var view = new ServiceMembershipView(clock);
        var source = new ControlledSource();
        Task watch = view.ObserveAsync(source);
        await source.DeliverAsync(Complete());
        clock.Utc = Epoch;
        Assert.Null(view.Read());

        var future = EndpointSnapshot.Complete("future", Epoch.AddSeconds(2), Epoch.AddSeconds(30), []);
        await source.DeliverAsync(future);
        clock.Utc = Epoch.AddSeconds(3);
        Assert.Null(view.Read());
        await source.CompleteAsync(watch);
    }

    private static EndpointSnapshot Complete() =>
        EndpointSnapshot.Complete("opaque", Epoch, Epoch.AddSeconds(30), [new ServiceEndpoint("worker", 443)]);

    private sealed class ControlledClock : TimeProvider {
        internal DateTimeOffset Utc = Epoch;
        internal long Elapsed;
        public override DateTimeOffset GetUtcNow() => Utc;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Elapsed;
    }

    private sealed class ControlledSource : IServiceEndpointSource {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
        private readonly Channel<(EndpointSnapshot Snapshot, TaskCompletionSource Published)> _snapshots =
            Channel.CreateUnbounded<(EndpointSnapshot, TaskCompletionSource)>();

        public async IAsyncEnumerable<EndpointSnapshot> WatchAsync(
                [EnumeratorCancellation] CancellationToken cancellationToken = default) {
            await foreach(var delivery in _snapshots.Reader.ReadAllAsync(cancellationToken)) {
                yield return delivery.Snapshot;
                delivery.Published.SetResult();
            }
        }

        internal async Task DeliverAsync(EndpointSnapshot snapshot) {
            TaskCompletionSource published = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await _snapshots.Writer.WriteAsync((snapshot, published));
            await published.Task.WaitAsync(Timeout);
        }

        internal async Task CompleteAsync(Task watch) {
            _snapshots.Writer.Complete();
            await watch.WaitAsync(Timeout);
        }

        internal void Fail(Exception error) => _snapshots.Writer.Complete(error);
    }
}
