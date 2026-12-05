using System.Buffers;
using Wiaoj.Serialization.MemoryPack;
using Wiaoj.Serialization.YamlDotNet;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Wiaoj.Serialization.Tests.Unit;

public sealed class NonSeekableCodecContractTests {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MemoryPackNativeNullIsSuccessfulAcrossInputModes() {
        var serializer = CreateMemoryPack();
        byte[] nativeNull = global::MemoryPack.MemoryPackSerializer.Serialize<string?>(null);
        Assert.Equal("FFFFFFFF", Convert.ToHexString(nativeNull));

        Assert.True(serializer.TryDeserialize(nativeNull, out string? binary));
        Assert.Null(binary);
        Assert.True(serializer.TryDeserialize(new ReadOnlySequence<byte>(nativeNull), out string? sequence));
        Assert.Null(sequence);
        Assert.True(serializer.TryDeserializeFromString(Convert.ToBase64String(nativeNull), out string? text));
        Assert.Null(text);
        Assert.Null(serializer.Deserialize(nativeNull, typeof(string)));

        using var source = new OneByteSource(nativeNull);
        var streamed = await serializer.TryDeserializeAsync<string>(source, Ct);
        Assert.True(streamed.Success);
        Assert.Null(streamed.Value);
        Assert.Equal(nativeNull.Length, source.BytesRead);
        Assert.True(source.CanRead);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task YamlReadsOneByteChunksAcrossUtf8AndOptionalBom(bool withBom) {
        var serializer = CreateYaml();
        byte[] yaml = "\"İstanbul\"\n"u8.ToArray();
        byte[] payload = withBom ? [0xEF, 0xBB, 0xBF, .. yaml] : yaml;

        using var source = new OneByteSource(payload);
        var decoded = await serializer.TryDeserializeAsync<string>(source, Ct);
        Assert.True(decoded.Success);
        Assert.Equal("İstanbul", decoded.Value);
        Assert.Equal(payload.Length, source.BytesRead);
        Assert.True(source.CanRead);
    }

    [Fact]
    public async Task MalformedYamlFailsWithoutTakingOwnershipOfNonSeekableSource() {
        var serializer = CreateYaml();
        using var source = new OneByteSource("[unterminated"u8.ToArray());

        var decoded = await serializer.TryDeserializeAsync<string[]>(source, Ct);
        Assert.False(decoded.Success);
        Assert.Null(decoded.Value);
        Assert.True(source.CanRead);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task TryStreamReadsPreserveCallerIoAndCancellation(bool memoryPack, bool canceled) {
        ISerializer<ContractKey> serializer = memoryPack ? CreateMemoryPack() : CreateYaml();
        Exception expected = canceled
            ? new OperationCanceledException("Synthetic caller cancellation.")
            : new IOException("Synthetic caller read failure.");
        using var source = new OneByteSource(serializer.Serialize("sample"), expected);

        Exception? actual = await Record.ExceptionAsync(async () =>
            await serializer.TryDeserializeAsync<string>(source, Ct));

        Assert.Same(expected, actual);
        Assert.Equal(1, source.BytesRead);
        Assert.True(source.CanRead);
    }

    private static MemoryPackSerializer<ContractKey> CreateMemoryPack() =>
        new(global::MemoryPack.MemoryPackSerializerOptions.Default);

    private static YamlDotNetSerializer<ContractKey> CreateYaml() =>
        new(new SerializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build(),
            new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build());

    private sealed class OneByteSource(byte[] payload, Exception? fault = null) : Stream {
        private bool _disposed;
        public int BytesRead { get; private set; }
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
            if(buffer.IsEmpty) {
                return 0;
            }

            if(fault is not null && this.BytesRead != 0) {
                throw fault;
            }

            if(this.BytesRead == payload.Length) {
                return 0;
            }

            buffer[0] = payload[this.BytesRead++];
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
}
