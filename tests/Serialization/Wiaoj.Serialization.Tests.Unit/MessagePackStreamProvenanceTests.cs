using System.Buffers;
using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Serialization.Tests.Unit;

public sealed class MessagePackStreamProvenanceTests {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("io")]
    [InlineData("eof")]
    [InlineData("canceled")]
    public async Task CallerReadFaultSurvivesEveryStreamEntryPoint(string kind) {
        using ServiceProvider provider = Build();
        ISerializer<ContractKey> serializer = provider.GetRequiredService<ISerializer<ContractKey>>();
        byte[] payload = serializer.Serialize("sample");
        Exception fault = CreateFault(kind);

        using var generic = new FaultingSource(payload, fault);
        await AssertIdentity(fault, async () => await serializer.DeserializeAsync<string>(generic, Ct));
        Assert.True(generic.CanRead);

        using var runtime = new FaultingSource(payload, fault);
        await AssertIdentity(fault, async () => await serializer.DeserializeAsync(runtime, typeof(string), Ct));
        Assert.True(runtime.CanRead);

        using var attempt = new FaultingSource(payload, fault);
        await AssertIdentity(fault, async () => await serializer.TryDeserializeAsync<string>(attempt, Ct));
        Assert.True(attempt.CanRead);
    }

    [Theory]
    [InlineData("io")]
    [InlineData("eof")]
    [InlineData("canceled")]
    public async Task CallerWriteFaultSurvivesGenericAndRuntimeStreamEntryPoints(string kind) {
        using ServiceProvider provider = Build();
        ISerializer<ContractKey> serializer = provider.GetRequiredService<ISerializer<ContractKey>>();
        Exception fault = CreateFault(kind);

        using var generic = new FaultingOutput(fault);
        await AssertIdentity(fault, () => serializer.SerializeAsync(generic, "sample", Ct));
        Assert.True(generic.CanWrite);

        using var runtime = new FaultingOutput(fault);
        await AssertIdentity(fault, () => serializer.SerializeAsync(runtime, "sample", typeof(string), Ct));
        Assert.True(runtime.CanWrite);
    }

    [Theory]
    [InlineData("CanSeek", "io")]
    [InlineData("CanSeek", "canceled")]
    [InlineData("Length", "io")]
    [InlineData("Length", "canceled")]
    [InlineData("Position", "io")]
    [InlineData("Position", "canceled")]
    public async Task CallerSeekMetadataFaultSurvivesGenericAndRuntimeReading(string member, string kind) {
        using ServiceProvider provider = Build();
        ISerializer<ContractKey> serializer = provider.GetRequiredService<ISerializer<ContractKey>>();
        byte[] payload = serializer.Serialize("sample");
        Exception fault = CreateFault(kind);

        using var generic = new FaultingSeekMetadata(payload, member, fault);
        await AssertIdentity(fault, async () => await serializer.TryDeserializeAsync<string>(generic, Ct));
        Assert.True(generic.CanRead);

        using var runtime = new FaultingSeekMetadata(payload, member, fault);
        await AssertIdentity(fault, async () => await serializer.DeserializeAsync(runtime, typeof(string), Ct));
        Assert.True(runtime.CanRead);
    }

    [Fact]
    public async Task CodecTruncationStillReturnsFalseWithoutClosingTheCallerStream() {
        using ServiceProvider provider = Build();
        ISerializer<ContractKey> serializer = provider.GetRequiredService<ISerializer<ContractKey>>();
        byte[] bytes = serializer.Serialize("sample");
        using var source = new FaultingSource(bytes[..^1], null);
        var result = await serializer.TryDeserializeAsync<string>(source, Ct);

        Assert.False(result.Success);
        Assert.Null(result.Value);
        Assert.True(source.CanRead);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SeekableStreamsLeavePositionAtNextValueAndKeepWireBytes(bool builtInMemoryStream) {
        using ServiceProvider provider = Build();
        ISerializer<ContractKey> serializer = provider.GetRequiredService<ISerializer<ContractKey>>();
        byte[] first = serializer.Serialize("first");
        byte[] all = [.. first, .. serializer.Serialize("second")];
        using MemoryStream source = builtInMemoryStream
            ? new MemoryStream(all, 0, all.Length, writable: false, publiclyVisible: true)
            : new SeekableSource(all);

        Assert.Equal("first", await serializer.DeserializeAsync<string>(source, Ct));
        Assert.Equal(first.Length, source.Position);
        Assert.Equal("second", await serializer.DeserializeAsync(source, typeof(string), Ct));
        Assert.Equal(all.Length, source.Position);

        using var output = new MemoryStream();
        await serializer.SerializeAsync(output, "first", Ct);
        await serializer.SerializeAsync(output, "second", typeof(string), Ct);
        Assert.Equal(all, output.ToArray());
        Assert.True(output.CanWrite);
    }

    [Fact]
    public async Task NativeNullIsSuccessfulAcrossBytesSequenceAndStream() {
        using ServiceProvider provider = Build();
        ISerializer<ContractKey> serializer = provider.GetRequiredService<ISerializer<ContractKey>>();
        byte[] bytes = global::MessagePack.MessagePackSerializer.Serialize<string?>(null);
        Assert.True(serializer.TryDeserialize(bytes, out string? byArray));
        Assert.Null(byArray);
        Assert.True(serializer.TryDeserialize(new ReadOnlySequence<byte>(bytes), out string? bySequence));
        Assert.Null(bySequence);
        Assert.Null(serializer.Deserialize(bytes, typeof(string)));

        using var source = new FaultingSource(bytes, null);
        var result = await serializer.TryDeserializeAsync<string>(source, Ct);
        Assert.True(result.Success);
        Assert.Null(result.Value);
        Assert.True(source.CanRead);
    }

    [Fact]
    public async Task FormatterIoIsNotMistakenForCallerStreamIo() {
        var formatterError = new IOException("Synthetic MessagePack formatter fault.");
        var resolver = global::MessagePack.Resolvers.CompositeResolver.Create(
            [new FaultingFormatter(formatterError)],
            [global::MessagePack.Resolvers.StandardResolver.Instance]);
        var serializer = new Wiaoj.Serialization.MessagePack.MessagePackSerializer<ContractKey>(
            global::MessagePack.MessagePackSerializerOptions.Standard.WithResolver(resolver));
        byte[] payload = global::MessagePack.MessagePackSerializer.Serialize("sample");
        using var source = new FaultingSource(payload, null);

        var result = await serializer.TryDeserializeAsync<string>(source, Ct);
        Assert.False(result.Success);
        Assert.Null(result.Value);
        Assert.True(source.CanRead);
    }

    private static ServiceProvider Build() {
        var services = new ServiceCollection();
        services.AddWiaojSerializer(static builder => builder.UseMessagePack<ContractKey>());
        return services.BuildServiceProvider();
    }

    private static Exception CreateFault(string kind) => kind switch {
        "io" => new IOException("Synthetic caller I/O fault."),
        "eof" => new EndOfStreamException("Synthetic caller EOF fault."),
        "canceled" => new OperationCanceledException("Synthetic caller cancellation."),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static async Task AssertIdentity(Exception expected, Func<Task> invoke) {
        Exception? actual = await Record.ExceptionAsync(invoke);
        Assert.Same(expected, actual);
    }

    private sealed class FaultingSource(byte[] payload, Exception? fault) : Stream {
        private int _offset;
        private bool _disposed;
        public override bool CanRead => !this._disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer) {
            if(fault is not null && this._offset >= 1) {
                throw fault;
            }

            if(buffer.IsEmpty || this._offset == payload.Length) {
                return 0;
            }

            buffer[0] = payload[this._offset++];
            return 1;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Read(buffer.Span));

        protected override void Dispose(bool disposing) {
            this._disposed = true;
            base.Dispose(disposing);
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FaultingOutput(Exception fault) : MemoryStream {
        public override void Write(byte[] buffer, int offset, int count) => throw fault;
        public override void Write(ReadOnlySpan<byte> buffer) => throw fault;
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromException(fault);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken) =>
            ValueTask.FromException(fault);
    }

    internal sealed class FaultingFormatter(IOException failure)
        : global::MessagePack.Formatters.IMessagePackFormatter<string> {
        public void Serialize(ref global::MessagePack.MessagePackWriter writer, string value,
            global::MessagePack.MessagePackSerializerOptions options) => throw failure;

        public string Deserialize(ref global::MessagePack.MessagePackReader reader,
            global::MessagePack.MessagePackSerializerOptions options) => throw failure;
    }

    private sealed class FaultingSeekMetadata(byte[] payload, string member, Exception fault)
        : MemoryStream(payload, writable: false) {
        public override bool CanSeek => member == nameof(CanSeek) ? throw fault : base.CanSeek;
        public override long Length => member == nameof(Length) ? throw fault : base.Length;
        public override long Position {
            get => member == nameof(Position) ? throw fault : base.Position;
            set => base.Position = value;
        }
    }

    private sealed class SeekableSource(byte[] bytes) : MemoryStream(bytes, writable: false);
}
