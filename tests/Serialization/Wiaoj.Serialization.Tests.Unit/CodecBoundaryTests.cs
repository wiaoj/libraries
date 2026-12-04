using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Serialization.SystemTextJson;

namespace Wiaoj.Serialization.Tests.Unit;

public sealed class CodecBoundaryTests {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BsonCallerStreamFailuresAreNotCodecFailures() {
        using ServiceProvider provider = BuildBson();
        ISerializer<ContractKey> serializer = provider.GetRequiredService<ISerializer<ContractKey>>();
        var readError = new IOException("Synthetic source read failure.");
        using var input = new FaultingInput(readError);
        Assert.Same(readError, await Assert.ThrowsAsync<IOException>(async () =>
            await serializer.DeserializeAsync<Order>(input, Ct)));
        Assert.Same(readError, await Assert.ThrowsAsync<IOException>(async () =>
            await serializer.DeserializeAsync(input, typeof(Order), Ct)));
        Assert.Same(readError, await Assert.ThrowsAsync<IOException>(async () =>
            await serializer.TryDeserializeAsync<Order>(input, Ct)));
        Assert.True(input.CanRead);

        var writeError = new InvalidOperationException("Synthetic destination write failure.");
        using var output = new FaultingOutput(writeError);
        Assert.Same(writeError, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            serializer.SerializeAsync(output, Order.Sample(), Ct)));
        Assert.Same(writeError, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            serializer.SerializeAsync(output, Order.Sample(), typeof(Order), Ct)));
        Assert.True(output.CanWrite);
    }

    [Fact]
    public async Task MemberReadFaultPreservesCallerEndOfStreamAndCancellation() {
        using ServiceProvider provider = BuildBson();
        ISerializer<ContractKey> serializer = provider.GetRequiredService<ISerializer<ContractKey>>();
        byte[] bytes = serializer.Serialize(new LateMember { Text = "unique-synthetic-member" });
        int member = bytes.AsSpan().IndexOf("unique-synthetic-member"u8);
        Assert.True(member > 4);

        var ended = new EndOfStreamException("Synthetic caller stream ended with an I/O error.");
        var canceled = new OperationCanceledException("Synthetic read canceled.");
        using var input = new LateFaultInput(bytes, member, ended);
        Assert.Same(ended, await Assert.ThrowsAsync<EndOfStreamException>(async () =>
            await serializer.TryDeserializeAsync<LateMember>(input, Ct)));
        Assert.True(input.CanRead);

        using var other = new LateFaultInput(bytes, member, canceled);
        Assert.Same(canceled, await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await serializer.DeserializeAsync(other, typeof(LateMember), Ct)));
        Assert.True(other.CanRead);
    }

    [Fact]
    public async Task TruncatedBsonRemainsBadDataAndDoesNotCloseTheSource() {
        using ServiceProvider provider = BuildBson();
        ISerializer<ContractKey> serializer = provider.GetRequiredService<ISerializer<ContractKey>>();
        byte[] bytes = serializer.Serialize(Order.Sample());
        using var input = new MemoryStream(bytes, 0, bytes.Length - 1);
        (bool success, Order? value) = await serializer.TryDeserializeAsync<Order>(input, Ct);
        Assert.False(success);
        Assert.Null(value);
        Assert.True(input.CanRead);
    }

    [Fact]
    public void JsonReadsARealUtf8CodePointSplitAcrossSegments() {
        var serializer = new SystemTextJsonSerializer<ContractKey>(new JsonSerializerOptions {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        const string model = "İstanbul";
        byte[] bytes = serializer.Serialize(model);
        Assert.True(bytes.AsSpan().StartsWith("\"İ"u8));

        var first = new Segment(bytes.AsMemory(0, 2)); // Quote + first byte of U+0130.
        Segment last = first.Append(bytes.AsMemory(2));
        var split = new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
        Assert.True(serializer.TryDeserialize(split, out string? back));
        Assert.Equal(model, back);
        Assert.Equal(model, serializer.Deserialize(split, typeof(string)));
    }

    private static ServiceProvider BuildBson() {
        var services = new ServiceCollection();
        services.AddWiaojSerializer(static builder => builder.UseBson<ContractKey>());
        return services.BuildServiceProvider();
    }

    public sealed class LateMember {
        public string Text { get; set; } = string.Empty;
    }

    private sealed class LateFaultInput(byte[] bytes, int failAt, Exception error) : MemoryStream(bytes) {
        private int UntilFault() => this.Position < failAt ? (int)(failAt - this.Position) : throw error;

        public override int Read(byte[] buffer, int offset, int count) =>
            base.Read(buffer, offset, Math.Min(count, this.UntilFault()));

        public override int Read(Span<byte> buffer) =>
            base.Read(buffer[..Math.Min(buffer.Length, this.UntilFault())]);

        public override int ReadByte() {
            _ = this.UntilFault();
            return base.ReadByte();
        }
    }

    private sealed class FaultingInput(IOException error) : MemoryStream(new byte[8]) {
        public override int Read(byte[] buffer, int offset, int count) => throw error;
        public override int Read(Span<byte> buffer) => throw error;
        public override int ReadByte() => throw error;
    }

    private sealed class FaultingOutput(InvalidOperationException error) : MemoryStream {
        public override void Write(byte[] buffer, int offset, int count) => throw error;
        public override void Write(ReadOnlySpan<byte> buffer) => throw error;
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromException(error);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken) =>
            ValueTask.FromException(error);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte> {
        public Segment(ReadOnlyMemory<byte> memory) => this.Memory = memory;

        public Segment Append(ReadOnlyMemory<byte> memory) {
            Segment segment = new(memory) { RunningIndex = this.RunningIndex + this.Memory.Length };
            this.Next = segment;
            return segment;
        }
    }
}
