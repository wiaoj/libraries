using System.Buffers;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Primitives;
using Wiaoj.Security;
using Wiaoj.Serialization.Security;
using Wiaoj.Serialization.SystemTextJson;

namespace Wiaoj.Serialization.Tests.Unit;

public sealed class EncryptionBoundaryTests {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Try_only_treats_decryption_and_format_failures_as_bad_data() {
        var probe = new ProbeSerializer();
        await using ServiceProvider provider = Build(probe);
        ISerializer<ContractKey> serializer = Get(provider);
        byte[] bytes = serializer.Serialize("synthetic");
        string text = serializer.SerializeToString("synthetic");
        var unsupported = new UnsupportedTypeException("The custom serializer does not have this model.",
            new NotSupportedException("Synthetic model registration failure."));
        probe.ReadFault = unsupported;

        Assert.Same(unsupported, Assert.Throws<UnsupportedTypeException>(() => serializer.TryDeserialize(bytes, out string? _)));
        Assert.Same(unsupported, Assert.Throws<UnsupportedTypeException>(() =>
            serializer.TryDeserialize(new ReadOnlySequence<byte>(bytes), out string? _)));
        Assert.Same(unsupported, Assert.Throws<UnsupportedTypeException>(() => serializer.TryDeserializeFromString(text, out string? _)));
        await using var input = new MemoryStream(bytes);
        Assert.Same(unsupported, await Assert.ThrowsAsync<UnsupportedTypeException>(async () =>
            await serializer.TryDeserializeAsync<string>(input, Ct)));
        Assert.True(input.CanRead);

        probe.ReadFault = new DeserializationFormatException("Not a model.",
            new FormatException("Synthetic invalid model representation."));
        Assert.False(serializer.TryDeserialize(bytes, out string? _));
        Assert.False(serializer.TryDeserializeFromString(text, out string? _));
        byte[] tampered = (byte[])bytes.Clone();
        tampered[^1] ^= 1;
        probe.ReadFault = null;
        int priorReads = probe.Reads;
        Assert.False(serializer.TryDeserialize(tampered, out string? _));
        Assert.Equal(priorReads, probe.Reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_custom_protector_fault_is_not_a_parse_failure(bool formatFault) {
        await using ServiceProvider writer = Build(new ProbeSerializer());
        byte[] wire = Get(writer).Serialize("synthetic");
        string text = Get(writer).SerializeToString("synthetic");
        Exception failure = formatFault
            ? new FormatException("The protector configuration is not in the expected format.")
            : new ArgumentException("The protector options are invalid.");
        var protector = new FaultProtector(failure);
        await using ServiceProvider reader = Build(new ProbeSerializer(), protector);
        ISerializer<ContractKey> serializer = Get(reader);

        Assert.False(serializer.TryDeserialize([0, 0, 0, 1, 0], out string? _));
        Assert.False(serializer.TryDeserializeFromString("v1.too_short", out string? _));
        Assert.Equal(0, protector.Calls);

        Assert.Same(failure, Record.Exception(() => serializer.TryDeserialize(wire, out string? _)));
        Assert.Same(failure, Record.Exception(() => serializer.TryDeserializeFromString(text, out string? _)));
        await using var input = new MemoryStream(wire);
        Assert.Same(failure, await Record.ExceptionAsync(async () => await serializer.TryDeserializeAsync<string>(input, Ct)));
        Assert.Equal(3, protector.Calls);
        Assert.True(input.CanRead);
    }

    [Fact]
    public async Task Pre_cancellation_and_post_copy_cancellation_do_not_invoke_the_inner() {
        var probe = new ProbeSerializer();
        await using ServiceProvider provider = Build(probe);
        ISerializer<ContractKey> serializer = Get(provider);
        byte[] bytes = serializer.Serialize("synthetic");
        int originalWrites = probe.Writes;
        using var already = new CancellationTokenSource();
        already.Cancel();
        await using var output = new MemoryStream();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => serializer.SerializeAsync(output, "synthetic", already.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => serializer.SerializeAsync(output, "synthetic", typeof(string), already.Token));
        Assert.Equal(originalWrites, probe.Writes);
        Assert.True(output.CanWrite);

        using var canceledAfterCopy = new CancellationTokenSource();
        await using var input = new CancelAfterCopyStream(bytes, canceledAfterCopy);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await serializer.TryDeserializeAsync<string>(input, canceledAfterCopy.Token));
        Assert.Equal(0, probe.Reads);
        Assert.True(input.CanRead);

        using var canceledBeforeRuntimeRead = new CancellationTokenSource();
        await using var runtimeInput = new CancelAfterCopyStream(bytes, canceledBeforeRuntimeRead);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await serializer.DeserializeAsync(runtimeInput, typeof(string), canceledBeforeRuntimeRead.Token));
        Assert.Equal(0, probe.Reads);
        Assert.True(runtimeInput.CanRead);
    }

    [Fact]
    public async Task Runtime_stream_write_staging_is_cleared_after_success_and_inner_failure() {
        var probe = new ProbeSerializer();
        await using ServiceProvider provider = Build(probe);
        ISerializer<ContractKey> serializer = Get(provider);
        await using var output = new MemoryStream();
        await serializer.SerializeAsync(output, "synthetic", typeof(string), Ct);
        Assert.NotEmpty(probe.StagingBuffer!);
        Assert.All(probe.StagingBuffer!, value => Assert.Equal(0, value));

        output.Position = 0;
        Assert.Equal("synthetic", await serializer.DeserializeAsync(output, typeof(string), Ct));
        Assert.True(probe.RuntimeReadBackingArrayWasHidden);
        Assert.True(output.CanRead);

        var io = new IOException("Controlled serializer failure after writing.");
        probe.WriteFault = io;
        await using var failedOutput = new MemoryStream();
        Assert.Same(io, await Assert.ThrowsAsync<IOException>(() => serializer.SerializeAsync(failedOutput, "synthetic", typeof(string), Ct)));
        Assert.All(probe.StagingBuffer!, value => Assert.Equal(0, value));
        Assert.True(failedOutput.CanWrite);
        Assert.Equal(0, failedOutput.Length);
    }

    [Fact]
    public async Task Generic_path_does_not_zero_arrays_owned_by_or_returned_from_a_custom_serializer() {
        var probe = new ProbeSerializer();
        await using ServiceProvider provider = Build(probe);
        ISerializer<ContractKey> serializer = Get(provider);
        byte[] input = [5, 3, 8];
        byte[] encrypted = serializer.Serialize(input);
        Assert.Equal(new byte[] { 5, 3, 8 }, input);
        byte[]? result = serializer.Deserialize<byte[]>(encrypted);
        Assert.Equal(new byte[] { 5, 3, 8 }, result);
        Assert.Same(probe.LastReadArray, result);

        await using var stream = new MemoryStream();
        await serializer.SerializeAsync(stream, input, Ct);
        Assert.Equal(new byte[] { 5, 3, 8 }, input);
        stream.Position = 0;
        Assert.Equal(input, await serializer.DeserializeAsync<byte[]>(stream, Ct));
    }

    private static ServiceProvider Build(ProbeSerializer probe, ISecretProtector<OrdersContext>? protector = null) {
        var services = new ServiceCollection();
        if(protector is null) {
            services.AddTestProtector<OrdersContext>();
        }
        else {
            services.AddSingleton(protector);
        }
        services.AddWiaojSerializer(builder => builder.AddSerializer<ContractKey>(_ => probe)
            .WithEncryption<ContractKey, OrdersContext>());
        return services.BuildServiceProvider();
    }

    private static ISerializer<ContractKey> Get(ServiceProvider provider) => provider.GetRequiredService<ISerializer<ContractKey>>();

    private sealed class FaultProtector(Exception failure) : ISecretProtector<OrdersContext> {
        public int Calls { get; private set; }
        public KeyVersion CurrentKeyVersion => KeyVersion.Of(1);

        public Secret<byte> Unprotect(in EncryptedSecret<OrdersContext> encrypted) {
            this.Calls++;
            throw failure;
        }

        public EncryptedSecret<OrdersContext> Protect(ReadOnlySpan<byte> plainSecret) => throw new NotSupportedException();
        public EncryptedSecret<OrdersContext> Protect(string plainText) => throw new NotSupportedException();
        public bool NeedsRotation(in EncryptedSecret<OrdersContext> encrypted) => throw new NotSupportedException();
        public EncryptedSecret<OrdersContext> Rotate(in EncryptedSecret<OrdersContext> encrypted) => throw new NotSupportedException();
    }

    private sealed class CancelAfterCopyStream(byte[] data, CancellationTokenSource source) : MemoryStream(data) {
        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) {
            await base.CopyToAsync(destination, bufferSize, cancellationToken);
            source.Cancel();
        }
    }

    private sealed class ProbeSerializer : ISerializer<ContractKey> {
        private readonly SystemTextJsonSerializer<ContractKey> _json = new();

        public Exception? ReadFault { get; set; }
        public Exception? WriteFault { get; set; }
        public int Reads { get; private set; }
        public int Writes { get; private set; }
        public byte[]? StagingBuffer { get; private set; }
        public byte[]? LastReadArray { get; private set; }
        public bool RuntimeReadBackingArrayWasHidden { get; private set; }

        public byte[] Serialize<TValue>(TValue value) {
            this.Writes++;
            return value is byte[] bytes ? bytes : this._json.Serialize(value);
        }

        public string SerializeToString<TValue>(TValue value) => this._json.SerializeToString(value);
        public string SerializeToString<TValue>(TValue value, Type type) => this._json.SerializeToString(value, type);
        public void Serialize<TValue>(IBufferWriter<byte> writer, TValue value) => this._json.Serialize(writer, value);

        public TValue? Deserialize<TValue>(byte[] data) {
            this.Reads++;
            if(this.ReadFault is { } failure) {
                throw failure;
            }
            this.LastReadArray = data;
            return typeof(TValue) == typeof(byte[]) ? (TValue)(object)data : this._json.Deserialize<TValue>(data);
        }

        public object? Deserialize(byte[] data, Type type) => this._json.Deserialize(data, type);
        public TValue? Deserialize<TValue>(in ReadOnlySequence<byte> sequence) => this.Deserialize<TValue>(sequence.ToArray());
        public object? Deserialize(in ReadOnlySequence<byte> sequence, Type type) => this._json.Deserialize(in sequence, type);

        public TValue? DeserializeFromString<TValue>(string data) {
            if(this.ReadFault is { } failure) {
                throw failure;
            }
            return this._json.DeserializeFromString<TValue>(data);
        }

        public object? DeserializeFromString(string data, Type type) => this._json.DeserializeFromString(data, type);
        public bool TryDeserialize<TValue>(byte[] data, out TValue? result) => this._json.TryDeserialize(data, out result);
        public bool TryDeserialize<TValue>(in ReadOnlySequence<byte> data, out TValue? result) => this._json.TryDeserialize(in data, out result);
        public bool TryDeserializeFromString<TValue>(string data, out TValue? result) => this._json.TryDeserializeFromString(data, out result);

        public Task SerializeAsync<TValue>(Stream stream, TValue value, CancellationToken cancellationToken) =>
            this._json.SerializeAsync(stream, value, cancellationToken);

        public async Task SerializeAsync(Stream stream, object value, Type type, CancellationToken cancellationToken) {
            this.Writes++;
            await this._json.SerializeAsync(stream, value, type, cancellationToken);
            this.StagingBuffer = ((MemoryStream)stream).GetBuffer();
            if(this.WriteFault is { } failure) {
                throw failure;
            }
        }

        public ValueTask<TValue?> DeserializeAsync<TValue>(Stream stream, CancellationToken cancellationToken) =>
            this._json.DeserializeAsync<TValue>(stream, cancellationToken);

        public ValueTask<object?> DeserializeAsync(Stream stream, Type type, CancellationToken cancellationToken) {
            this.Reads++;
            this.RuntimeReadBackingArrayWasHidden = !((MemoryStream)stream).TryGetBuffer(out _);
            return this._json.DeserializeAsync(stream, type, cancellationToken);
        }

        public ValueTask<(bool Success, TValue? Value)> TryDeserializeAsync<TValue>(Stream stream, CancellationToken cancellationToken = default) =>
            this._json.TryDeserializeAsync<TValue>(stream, cancellationToken);
    }
}
