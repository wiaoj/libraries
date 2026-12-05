using System.Buffers;
using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Serialization.Compression;
using Wiaoj.Serialization.DependencyInjection;
using Wiaoj.Serialization.SystemTextJson;

namespace Wiaoj.Serialization.Tests.Unit;

public sealed class CompressionPolicyTests {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Existing_wire_matches_platform_codec_and_nullable_json_null_is_not_a_failure(bool brotli) {
        await using ServiceProvider provider = Build(brotli);
        ISerializer<ContractKey> serializer = Get(provider);
        const string value = "old and new readers agree";
        byte[] raw = new SystemTextJsonSerializer<ContractKey>().Serialize(value);
        byte[] previousWire = Compress(raw, brotli);
        Assert.Equal(previousWire, serializer.Serialize(value));
        Assert.Equal(value, serializer.Deserialize<string>(previousWire));
        Assert.Equal(value, serializer.Deserialize(previousWire, typeof(string)));

        await using var output = new NonSeekableStream();
        await serializer.SerializeAsync(output, value, Ct);
        Assert.False(output.Disposed);
        using var written = new MemoryStream(output.Bytes());
        using Stream oldReader = CodecReader(written, brotli);
        using var decoded = new MemoryStream();
        oldReader.CopyTo(decoded);
        Assert.Equal(raw, decoded.ToArray());

        byte[] savedNull = Compress("null"u8.ToArray(), brotli);
        Assert.True(serializer.TryDeserialize(savedNull, out string? fromBytes));
        Assert.True(serializer.TryDeserialize(new ReadOnlySequence<byte>(savedNull), out string? fromSequence));
        Assert.True(serializer.TryDeserializeFromString(Convert.ToBase64String(savedNull), out string? fromText));
        Assert.Null(fromBytes);
        Assert.Null(fromSequence);
        Assert.Null(fromText);
        Assert.Null(serializer.Deserialize(savedNull, typeof(string)));

        await using var input = new NonSeekableStream(savedNull);
        var (success, streamed) = await serializer.TryDeserializeAsync<string>(input, Ct);
        Assert.True(success);
        Assert.Null(streamed);
        Assert.False(input.Disposed);

        await using var runtimeInput = new NonSeekableStream(savedNull);
        Assert.Null(await serializer.DeserializeAsync(runtimeInput, typeof(string), Ct));
        Assert.False(runtimeInput.Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Seekable_source_position_matches_direct_platform_codec(bool brotli) {
        byte[] wire = [.. Compress("\"message\""u8.ToArray(), brotli), .. "trailing bytes"u8.ToArray()];
        await using var expectedInput = new MemoryStream(wire);
        await using Stream platform = CodecReader(expectedInput, brotli);
        var plain = new SystemTextJsonSerializer<ContractKey>();
        Assert.Equal("message", await plain.DeserializeAsync<string>(platform, Ct));

        await using ServiceProvider provider = Build(brotli);
        await using var actualInput = new MemoryStream(wire);
        Assert.Equal("message", await Get(provider).DeserializeAsync<string>(actualInput, Ct));
        Assert.Equal(expectedInput.Position, actualInput.Position);
        Assert.True(actualInput.CanRead);
    }

    [Fact]
    public async Task Gzip_trailer_handling_remains_the_platform_policy_with_or_without_a_limit() {
        // Removing the checksum/size trailer may still leave complete JSON in the decoded stream.
        // Whether the platform accepts that stream is not part of the byte-budget policy.
        byte[] wire = Compress("\"complete\""u8.ToArray(), brotli: false)[..^8];
        await using var expectedInput = new MemoryStream(wire);
        await using Stream platform = CodecReader(expectedInput, brotli: false);
        var plain = new SystemTextJsonSerializer<ContractKey>();
        string? expected = null;
        Exception? platformFailure = await Record.ExceptionAsync(async () => {
            expected = await plain.DeserializeAsync<string>(platform, Ct);
        });

        foreach(int? limit in new int?[] { null, 64 }) {
            await using ServiceProvider provider = Build(brotli: false, limit);
            await using var actualInput = new MemoryStream(wire);
            var (success, value) = await Get(provider).TryDeserializeAsync<string>(actualInput, Ct);
            if(platformFailure is null) {
                Assert.True(success);
                Assert.Equal(expected, value);
            }
            else {
                Assert.True(platformFailure is InvalidDataException or DeserializationFormatException);
                Assert.False(success);
                Assert.Null(value);
            }
            Assert.True(actualInput.CanRead);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invalid_codec_json_and_base64_are_format_failures(bool brotli) {
        await using ServiceProvider provider = Build(brotli);
        ISerializer<ContractKey> serializer = Get(provider);
        foreach(byte[] bytes in new byte[][] { [255, 255, 255, 255], Compress("{"u8.ToArray(), brotli) }) {
            Assert.Throws<DeserializationFormatException>(() => serializer.Deserialize<string>(bytes));
            Assert.Throws<DeserializationFormatException>(() => serializer.Deserialize(bytes, typeof(string)));
            Assert.False(serializer.TryDeserialize(bytes, out string? value));
            Assert.Null(value);
            await using var input = new NonSeekableStream(bytes);
            Assert.False((await serializer.TryDeserializeAsync<string>(input, Ct)).Success);
            Assert.False(input.Disposed);
        }
        Assert.False(serializer.TryDeserializeFromString("not base64", out string? _));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Cancellation_io_and_configuration_errors_are_not_format_failures(bool brotli, bool bounded) {
        await using ServiceProvider provider = Build(brotli, bounded ? 64 : null);
        ISerializer<ContractKey> serializer = Get(provider);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        byte[] bytes = Compress("\"ok\""u8.ToArray(), brotli);
        await using var canceledInput = new NonSeekableStream(bytes);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await serializer.TryDeserializeAsync<string>(canceledInput, cancel.Token));
        Assert.False(canceledInput.Disposed);

        foreach(Exception failure in new Exception[] { new IOException("read failed"), new InvalidDataException("source read"),
            new InvalidOperationException("source state"), new OperationCanceledException("source canceled") }) {
            await using var input = new NonSeekableStream(bytes) { Failure = failure };
            Exception? observed = await Record.ExceptionAsync(async () => await serializer.DeserializeAsync(input, typeof(string), Ct));
            Assert.Same(failure, observed);
            Assert.False(input.Disposed);
            observed = await Record.ExceptionAsync(async () => await serializer.TryDeserializeAsync<string>(input, Ct));
            Assert.Same(failure, observed);
            Assert.False(input.Disposed);
        }

        await using var canceledOutput = new NonSeekableStream();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => serializer.SerializeAsync(canceledOutput, "ok", typeof(string), cancel.Token));
        Assert.False(canceledOutput.Disposed);

        var writeFailure = new IOException("destination write failed");
        await using var failedOutput = new NonSeekableStream { WriteFailure = writeFailure };
        Assert.Same(writeFailure, await Assert.ThrowsAsync<IOException>(() => serializer.SerializeAsync(failedOutput, "ok", Ct)));
        Assert.False(failedOutput.Disposed);

        await using ServiceProvider missing = Build(brotli, bounded ? 64 : null, builder => builder
            .UseSystemTextJson<ContractKey>(new System.Text.Json.JsonSerializerOptions { TypeInfoResolver = new EmptyResolver() }));
        ISerializer<ContractKey> unsupported = Get(missing);
        Assert.Throws<NotSupportedException>(() => unsupported.TryDeserialize(bytes, out string? _));
        Assert.Throws<NotSupportedException>(() => unsupported.Deserialize(bytes, typeof(string)));
        await using var missingInput = new NonSeekableStream(bytes);
        await Assert.ThrowsAsync<NotSupportedException>(async () => await unsupported.TryDeserializeAsync<string>(missingInput, Ct));
        Assert.False(missingInput.Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Opt_in_limits_all_decoded_bytes_at_exact_threshold_even_if_inner_exits_early(bool brotli) {
        byte[] raw = Encoding.UTF8.GetBytes("\"123456\""); // eight decoded bytes
        byte[] bytes = Compress(raw, brotli);
        await using ServiceProvider exact = Build(brotli, raw.Length);
        Assert.Equal("123456", Get(exact).Deserialize<string>(bytes));
        await using var input = new NonSeekableStream(bytes);
        Assert.Equal("123456", await Get(exact).DeserializeAsync(input, typeof(string), Ct));
        Assert.False(input.Disposed);

        var early = new EarlySerializer();
        await using ServiceProvider capped = Build(brotli, raw.Length - 1, builder => builder.AddSerializer<ContractKey>(_ => early));
        ISerializer<ContractKey> serializer = Get(capped);
        byte[] largerThanOneRead = Compress(new byte[24_000], brotli);
        Assert.Equal(raw.Length - 1,
            Assert.Throws<DecompressedByteLimitExceededException>(() => serializer.TryDeserialize(bytes, out string? _)).MaxDecompressedBytes);
        Assert.Throws<DecompressedByteLimitExceededException>(() => serializer.Deserialize(bytes, typeof(string)));
        await using var over = new NonSeekableStream(largerThanOneRead);
        await Assert.ThrowsAsync<DecompressedByteLimitExceededException>(async () =>
            await serializer.TryDeserializeAsync<string>(over, Ct));
        Assert.Equal(0, early.Calls);
        Assert.False(over.Disposed);

        await using ServiceProvider unlimited = Build(brotli, inner: builder => builder.AddSerializer<ContractKey>(_ => early));
        await using var full = new NonSeekableStream(largerThanOneRead);
        Assert.True((await Get(unlimited).TryDeserializeAsync<string>(full, Ct)).Success);
        Assert.Equal(1, early.Calls);
        Assert.False(full.Disposed);
    }

    private static ServiceProvider Build(bool brotli, int? limit = null,
        Func<ISerializationBuilder, ISerializerConfigurator<ContractKey>>? inner = null) {
        var services = new ServiceCollection();
        services.AddWiaojSerializer(builder => {
            ISerializerConfigurator<ContractKey> registration = inner?.Invoke(builder) ?? builder.UseSystemTextJson<ContractKey>();
            if(brotli) {
                if(limit is { } cap) {
                    registration.WithBrotliCompression(CompressionLevel.Optimal, cap);
                }
                else {
                    registration.WithBrotliCompression();
                }
            }
            else if(limit is { } cap) {
                registration.WithGzipCompression(CompressionLevel.Optimal, cap);
            }
            else {
                registration.WithGzipCompression();
            }
        });
        return services.BuildServiceProvider();
    }

    private static ISerializer<ContractKey> Get(ServiceProvider provider) => provider.GetRequiredService<ISerializer<ContractKey>>();

    private static byte[] Compress(byte[] bytes, bool brotli) {
        using var destination = new MemoryStream();
        using(Stream compressor = brotli
            ? new BrotliStream(destination, CompressionLevel.Optimal, leaveOpen: true)
            : new GZipStream(destination, CompressionLevel.Optimal, leaveOpen: true)) {
            compressor.Write(bytes);
        }
        return destination.ToArray();
    }

    private static Stream CodecReader(Stream source, bool brotli) => brotli
        ? new BrotliStream(source, CompressionMode.Decompress)
        : new GZipStream(source, CompressionMode.Decompress);

    private sealed class EmptyResolver : System.Text.Json.Serialization.Metadata.IJsonTypeInfoResolver {
        public System.Text.Json.Serialization.Metadata.JsonTypeInfo? GetTypeInfo(Type type, System.Text.Json.JsonSerializerOptions options) => null;
    }

    private sealed class NonSeekableStream(byte[]? input = null) : Stream {
        private readonly MemoryStream _inner = input is null ? new() : new(input);
        public bool Disposed { get; private set; }
        public Exception? Failure { get; init; }
        public IOException? WriteFailure { get; init; }
        public byte[] Bytes() => this._inner.ToArray();
        public override bool CanRead => !this.Disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => !this.Disposed;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => this.Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer) =>
            this.Failure is { } failure ? throw failure : this._inner.Read(buffer);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            this.Failure is { } failure ? ValueTask.FromException<int>(failure) : this._inner.ReadAsync(buffer, cancellationToken);
        public override void Write(byte[] buffer, int offset, int count) => this.Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer) {
            if(this.WriteFailure is { } failure) {
                throw failure;
            }
            this._inner.Write(buffer);
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            this.WriteFailure is { } failure ? ValueTask.FromException(failure) : this._inner.WriteAsync(buffer, cancellationToken);
        public override void Flush() => this._inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) {
            this.Disposed = true;
            if(disposing) {
                this._inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private sealed class EarlySerializer : ISerializer<ContractKey> {
        public int Calls { get; private set; }
        public ValueTask<TValue?> DeserializeAsync<TValue>(Stream stream, CancellationToken cancellationToken) {
            this.Calls++;
            return ValueTask.FromResult<TValue?>(default);
        }
        public ValueTask<object?> DeserializeAsync(Stream stream, Type type, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SerializeAsync<TValue>(Stream stream, TValue value, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SerializeAsync(Stream stream, object value, Type type, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<(bool Success, TValue? Value)> TryDeserializeAsync<TValue>(Stream stream, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public byte[] Serialize<TValue>(TValue value) => throw new NotSupportedException();
        public string SerializeToString<TValue>(TValue value) => throw new NotSupportedException();
        public string SerializeToString<TValue>(TValue value, Type type) => throw new NotSupportedException();
        public void Serialize<TValue>(IBufferWriter<byte> writer, TValue value) => throw new NotSupportedException();
        public TValue? Deserialize<TValue>(byte[] data) => throw new NotSupportedException();
        public object? Deserialize(byte[] data, Type type) => throw new NotSupportedException();
        public TValue? DeserializeFromString<TValue>(string data) => throw new NotSupportedException();
        public object? DeserializeFromString(string data, Type type) => throw new NotSupportedException();
        public TValue? Deserialize<TValue>(in ReadOnlySequence<byte> sequence) => throw new NotSupportedException();
        public object? Deserialize(in ReadOnlySequence<byte> sequence, Type type) => throw new NotSupportedException();
        public bool TryDeserialize<TValue>(byte[] data, out TValue? result) => throw new NotSupportedException();
        public bool TryDeserializeFromString<TValue>(string data, out TValue? result) => throw new NotSupportedException();
        public bool TryDeserialize<TValue>(in ReadOnlySequence<byte> sequence, out TValue? result) => throw new NotSupportedException();
    }
}
