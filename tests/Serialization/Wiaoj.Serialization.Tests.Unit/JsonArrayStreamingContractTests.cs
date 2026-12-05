using System.Text;
using System.Text.Json;
using Wiaoj.Serialization.SystemTextJson;

#pragma warning disable WS0001 // Verify the existing experimental async enumerable contract.
namespace Wiaoj.Serialization.Tests.Unit;

public sealed class JsonArrayStreamingContractTests {
    private static readonly TimeSpan WatchdogTimeout = TimeSpan.FromSeconds(10);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EmitsOneJsonArrayAndRoundTripsANullableItem() {
        IAsyncEnumerableSerializer streaming = CreateSerializer();
        using var output = new MemoryStream();

        await streaming.SerializeAsync<int?>(output, Items(), Ct);

        Assert.Equal("[1,null,3]", Encoding.UTF8.GetString(output.ToArray()));
        Assert.True(output.CanWrite);
        output.Position = 0;

        var decoded = new List<int?>();
        await foreach(int? value in streaming.DeserializeAsyncEnumerable<int?>(output, Ct)) {
            decoded.Add(value);
        }

        Assert.Equal(new int?[] { 1, null, 3 }, decoded.ToArray());
        Assert.True(output.CanRead);
    }

    [Fact]
    public async Task BreakingAfterOneItemDoesNotReadTheUnavailableTailOrCloseTheSource() {
        IAsyncEnumerableSerializer streaming = CreateSerializer();
        using var source = new GatedArraySource(rejectTail: true);
        int? first = null;

        await foreach(int value in streaming.DeserializeAsyncEnumerable<int>(source, Ct)) {
            first = value;
            break;
        }

        Assert.Equal(1, first);
        Assert.False(source.TailReadStarted.IsCompleted);
        Assert.True(source.CanRead);
    }

    [Fact]
    public async Task EnumeratorCancellationInterruptsAPendingReadAndLeavesTheSourceOpen() {
        IAsyncEnumerableSerializer streaming = CreateSerializer();
        using var source = new GatedArraySource(rejectTail: false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using (IAsyncEnumerator<int> enumerator = streaming.DeserializeAsyncEnumerable<int>(source)
            .GetAsyncEnumerator(cancellation.Token)) {
            Task<bool> move = enumerator.MoveNextAsync().AsTask();
            try {
                Assert.True(await move.WaitAsync(WatchdogTimeout, Ct));
                Assert.Equal(1, enumerator.Current);
                move = enumerator.MoveNextAsync().AsTask();
                await source.TailReadStarted.WaitAsync(WatchdogTimeout, Ct);
                Assert.False(move.IsCompleted);

                await cancellation.CancelAsync();
                // Only the caller token can satisfy the expected cancellation. A watchdog
                // expiration is a TimeoutException (even if the enumerator lost its token).
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    move.WaitAsync(WatchdogTimeout, CancellationToken.None));
            }
            finally {
                // Release the fixture independently of the token forwarded by the codec.
                // Settle even a broken MoveNext before disposing its async enumerator.
                source.ReleaseTail();
                try {
                    await move;
                }
                catch {
                    // Cleanup only: the assertion or watchdog owns the test outcome.
                }
            }
        }
        Assert.True(source.CanRead);
    }

    [Fact]
    public async Task MalformedArrayReportsFormatFailureAndLeavesTheSourceOpen() {
        IAsyncEnumerableSerializer streaming = CreateSerializer();
        using var source = new MemoryStream("[1,null"u8.ToArray());

        var error = await Assert.ThrowsAsync<DeserializationFormatException>(async () => {
            await foreach(int? _ in streaming.DeserializeAsyncEnumerable<int?>(source, Ct)) { }
        });

        Assert.IsAssignableFrom<JsonException>(error.InnerException);
        Assert.True(source.CanRead);
    }

    private static IAsyncEnumerableSerializer CreateSerializer() =>
        new SystemTextJsonSerializer<ArrayKey>(new JsonSerializerOptions());

    private static async IAsyncEnumerable<int?> Items() {
        yield return 1;
        await Task.Yield();
        yield return null;
        yield return 3;
    }

    private readonly struct ArrayKey : ISerializerKey;

    private sealed class GatedArraySource(bool rejectTail) : Stream {
        private readonly byte[] _prefix = "[1,"u8.ToArray();
        private readonly TaskCompletionSource _tailReadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseTail = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _offset;
        private bool _disposed;

        public Task TailReadStarted => this._tailReadStarted.Task;
        public void ReleaseTail() => this._releaseTail.TrySetResult();
        public override bool CanRead => !this._disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            if(buffer.IsEmpty) {
                return 0;
            }

            int copied = Math.Min(buffer.Length, this._prefix.Length - this._offset);
            if(copied != 0) {
                this._prefix.AsSpan(this._offset, copied).CopyTo(buffer.Span);
                this._offset += copied;
                return copied;
            }

            this._tailReadStarted.TrySetResult();
            if(rejectTail) {
                throw new InvalidOperationException("The unseen tail must not be read after breaking.");
            }

            await this._releaseTail.Task.WaitAsync(cancellationToken);
            throw new TimeoutException("The gated tail was released for cleanup, not canceled by the caller.");
        }

        protected override void Dispose(bool disposing) {
            this._disposed = true;
            base.Dispose(disposing);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
#pragma warning restore WS0001
