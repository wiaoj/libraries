using System.Reflection;
using System.Runtime.InteropServices;

namespace Wiaoj.Primitives.Tests.Unit;

public sealed class SecretLifetimeTests {
    [Fact]
    public async Task Dispose_ClosesCopiesAndDefersReleaseUntilActiveBorrowEnds() {
        // The assertion observes handle lifetime, never reads a buffer after disposal.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        for(int iteration = 0; iteration < 64; iteration++) {
            using Secret<byte> secret = Secret.From("test data");
            Secret<byte> copy = secret;
            SafeHandle buffer = GetBuffer(secret);
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using ManualResetEventSlim leave = new();
            Task reader = Task.Run(() => secret.Expose(_ => {
                entered.SetResult();
                if(!leave.Wait(TimeSpan.FromSeconds(10), cancellationToken)) throw new TimeoutException();
            }), cancellationToken);

            try {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
                copy.Dispose();

                Assert.False(buffer.IsClosed);
                Assert.Throws<ObjectDisposedException>(() => secret.Expose(static _ => { }));
                Assert.Throws<ObjectDisposedException>(() => secret.Equals(copy));
                Assert.Throws<ObjectDisposedException>(() => Secret.Select(secret, copy, 1));
            }
            finally {
                leave.Set();
                await reader.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }

            Assert.True(buffer.IsClosed);
        }
    }

    [Fact]
    public void CloseDuringCallback_ReleasesHandleEvenWhenCallbackThrows() {
        using Secret<byte> secret = Secret.From("test data");
        Secret<byte> copy = secret;
        SafeHandle buffer = GetBuffer(secret);
        InvalidOperationException expected = new("Callback failure");

        InvalidOperationException actual = Assert.Throws<InvalidOperationException>(() => secret.Expose(_ => {
            copy.Dispose();
            Assert.False(buffer.IsClosed);
            throw expected;
        }));

        Assert.Same(expected, actual);
        Assert.True(buffer.IsClosed);
    }

    [Fact]
    public void ExposeWith_HoldsBothBuffersUntilCallbackReturns() {
        using Secret<byte> left = Secret.From("left");
        using Secret<char> right = Secret<char>.Parse("right");
        SafeHandle leftBuffer = GetBuffer(left);
        SafeHandle rightBuffer = GetBuffer(right);

        int length = left.ExposeWith(right, 2, (first, second, scale) => {
            int length = (first.Length + second.Length) * scale;
            left.Dispose();
            right.Dispose();
            Assert.False(leftBuffer.IsClosed);
            Assert.False(rightBuffer.IsClosed);
            return length;
        });

        Assert.Equal(18, length);
        Assert.True(leftBuffer.IsClosed);
        Assert.True(rightBuffer.IsClosed);
    }

    [Theory]
    [InlineData("base64")]
    [InlineData("hex")]
    [InlineData("base32")]
    public void EncodedFactories_CreateAnOwnedSecret(string format) {
        ReadOnlySpan<byte> payload = "test data"u8;
        using Secret<byte> secret = format switch {
            "base64" => Secret<byte>.From(Base64String.FromBytes(payload)),
            "hex" => Secret<byte>.From(HexString.FromBytes(payload)),
            "base32" => Secret<byte>.From(Base32String.FromBytes(payload)),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

        Assert.True(secret.Equals(payload));
        SafeHandle buffer = GetBuffer(secret);
        secret.Dispose();
        Assert.True(buffer.IsClosed);
    }

    [Fact]
    public void FailedInitialization_ClosesOwnedBufferAndPreservesException() {
        using SecretBuffer buffer = new(16);
        InvalidOperationException failure = new("Synthetic initializer failure");

        InvalidOperationException actual = Assert.Throws<InvalidOperationException>(() =>
            buffer.Initialize(failure, static (error, destination) => {
                destination.Fill(0xA5);
                throw error;
            }));

        Assert.Same(failure, actual);
        Assert.True(buffer.IsClosed);
    }

    private static SafeHandle GetBuffer<T>(Secret<T> secret) where T : unmanaged {
        FieldInfo? field = typeof(Secret<T>).GetField("_buffer", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsAssignableFrom<SafeHandle>(field.GetValue(secret));
    }
}
