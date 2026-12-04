using Microsoft.IO;
using System.Buffers;
using System.Text;

namespace Wiaoj.Serialization.Compression;
/// <summary>
/// Decorator that wraps another serializer to apply compression and decompression.
/// This is an internal implementation detail.
/// </summary>
internal sealed class CompressionSerializerDecorator<TKey> : ISerializer<TKey> where TKey : ISerializerKey {
    private const int CopyBufferSize = 8192;
    private readonly int? _maxDecompressedBytes;
    private readonly ISerializer<TKey> _innerSerializer;
    private readonly ICompressor _compressor;
    private readonly RecyclableMemoryStreamManager _streamManager;

    public CompressionSerializerDecorator(ISerializer<TKey> innerSerializer, ICompressor compressor, RecyclableMemoryStreamManager streamManager, int? maxDecompressedBytes) {
        this._maxDecompressedBytes = maxDecompressedBytes;
        this._innerSerializer = innerSerializer;
        this._compressor = compressor;
        this._streamManager = streamManager;
    }

    // --- Serialization Methods ---

    public byte[] Serialize<TValue>(TValue value) {
        // Inner serializer can throw UnsupportedTypeException, let it propagate.
        byte[] plainBytes = this._innerSerializer.Serialize(value);
        return this._compressor.Compress(plainBytes);
    }

    public string SerializeToString<TValue>(TValue value) {
        // Relies on Serialize<TValue> which is already handled.
        byte[] compressedBytes = Serialize(value);
        return Convert.ToBase64String(compressedBytes);
    }

    public string SerializeToString<TValue>(TValue value, Type type) {
        string plainText = this._innerSerializer.SerializeToString(value, type);
        byte[] plainBytes = Encoding.UTF8.GetBytes(plainText);
        byte[] compressedBytes = this._compressor.Compress(plainBytes);
        return Convert.ToBase64String(compressedBytes);
    }

    public void Serialize<TValue>(IBufferWriter<byte> writer, TValue value) {
        byte[] compressedBytes = Serialize(value);
        writer.Write(compressedBytes);
    }

    // --- Deserialization Methods ---

    public TValue? Deserialize<TValue>(byte[] data) =>
        this._innerSerializer.Deserialize<TValue>(this.Decode(data));

    public object? Deserialize(byte[] data, Type type) =>
        this._innerSerializer.Deserialize(this.Decode(data), type);

    public TValue? DeserializeFromString<TValue>(string data) => Deserialize<TValue>(DecodeBase64(data));

    public object? DeserializeFromString(string data, Type type) => Deserialize(DecodeBase64(data), type);

    private static byte[] DecodeBase64(string data) {
        try {
            return Convert.FromBase64String(data);
        }
        catch(FormatException error) {
            throw new DeserializationFormatException("The input is not a valid Base64 encoded compressed value.", error);
        }
    }

    private byte[] Decode(byte[] data) {
        Preca.ThrowIfNull(data);
        using MemoryStream source = this._streamManager.GetStream(data.AsSpan());
        using Stream decoded = new DecompressionReadStream(source, this._compressor);
        using MemoryStream payload = this._streamManager.GetStream();
        if(this._maxDecompressedBytes is { } limit) {
            Span<byte> buffer = stackalloc byte[CopyBufferSize];
            int remaining = limit;
            while(true) {
                int read = decoded.Read(buffer[..ProbeLength(remaining, buffer.Length)]);
                if(read == 0) {
                    break;
                }
                if(read > remaining) {
                    throw new DecompressedByteLimitExceededException(limit);
                }
                payload.Write(buffer[..read]);
                remaining -= read;
            }
        }
        else {
            decoded.CopyTo(payload);
        }
        return payload.ToArray();
    }

    // At the limit, read one byte to distinguish an exact fit from an oversized payload.
    private static int ProbeLength(int remaining, int capacity) => remaining < capacity ? remaining + 1 : capacity;

    public TValue? Deserialize<TValue>(in ReadOnlySequence<byte> sequence) {
        // Decompressor needs a contiguous array/stream.
        return Deserialize<TValue>(sequence.ToArray());
    }

    public object? Deserialize(in ReadOnlySequence<byte> sequence, Type type) {
        return Deserialize(sequence.ToArray(), type);
    }

    // --- Async Methods ---

    public async Task SerializeAsync<TValue>(Stream stream, TValue value, CancellationToken cancellationToken) {
        // This still buffers, but it's a reasonable approach for compression.
        await using MemoryStream memoryStream = this._streamManager.GetStream();
        await this._innerSerializer.SerializeAsync(memoryStream, value, cancellationToken);
        memoryStream.Position = 0; // Rewind before reading for compression.

        await using Stream compressionStream = this._compressor.CreateCompressionStream(stream);
        await memoryStream.CopyToAsync(compressionStream, cancellationToken);
    }

    public async Task SerializeAsync(Stream stream, object value, Type type, CancellationToken cancellationToken) {
        await using MemoryStream memoryStream = this._streamManager.GetStream();
        await this._innerSerializer.SerializeAsync(memoryStream, value, type, cancellationToken);
        memoryStream.Position = 0;

        await using Stream compressionStream = this._compressor.CreateCompressionStream(stream);
        await memoryStream.CopyToAsync(compressionStream, cancellationToken);
    }

    public async ValueTask<TValue?> DeserializeAsync<TValue>(Stream stream, CancellationToken cancellationToken) {
        Preca.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();
        await using Stream decoded = new DecompressionReadStream(stream, this._compressor);
        if(this._maxDecompressedBytes is not { } limit) {
            return await this._innerSerializer.DeserializeAsync<TValue>(decoded, cancellationToken).ConfigureAwait(false);
        }

        await using MemoryStream payload = this._streamManager.GetStream();
        await CopyBoundedAsync(decoded, payload, limit, cancellationToken).ConfigureAwait(false);
        return await this._innerSerializer.DeserializeAsync<TValue>(payload, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<object?> DeserializeAsync(Stream stream, Type type, CancellationToken cancellationToken) {
        Preca.ThrowIfNull(stream);
        Preca.ThrowIfNull(type);
        cancellationToken.ThrowIfCancellationRequested();
        await using Stream decoded = new DecompressionReadStream(stream, this._compressor);
        if(this._maxDecompressedBytes is not { } limit) {
            return await this._innerSerializer.DeserializeAsync(decoded, type, cancellationToken).ConfigureAwait(false);
        }

        await using MemoryStream payload = this._streamManager.GetStream();
        await CopyBoundedAsync(decoded, payload, limit, cancellationToken).ConfigureAwait(false);
        return await this._innerSerializer.DeserializeAsync(payload, type, cancellationToken).ConfigureAwait(false);
    }

    private static async Task CopyBoundedAsync(Stream decoded, MemoryStream payload, int limit, CancellationToken cancellationToken) {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try {
            int remaining = limit;
            while(true) {
                int read = await decoded.ReadAsync(buffer.AsMemory(0, ProbeLength(remaining, CopyBufferSize)), cancellationToken).ConfigureAwait(false);
                if(read == 0) {
                    break;
                }
                if(read > remaining) {
                    throw new DecompressedByteLimitExceededException(limit);
                }
                payload.Write(buffer.AsSpan(0, read));
                remaining -= read;
            }
            payload.Position = 0;
        }
        finally {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    // --- Try... Methods ---

    public bool TryDeserialize<TValue>(byte[] data, out TValue? result) {
        try {
            result = Deserialize<TValue>(data);
            return true;
        }
        catch(DeserializationFormatException) {
            result = default;
            return false;
        }
    }

    public bool TryDeserializeFromString<TValue>(string data, out TValue? result) {
        try {
            result = DeserializeFromString<TValue>(data);
            return true;
        }
        catch(DeserializationFormatException) {
            result = default;
            return false;
        }
    }

    public bool TryDeserialize<TValue>(in ReadOnlySequence<byte> sequence, out TValue? result) {
        try {
            result = Deserialize<TValue>(in sequence);
            return true;
        }
        catch(DeserializationFormatException) {
            result = default;
            return false;
        }
    }

    public async ValueTask<(bool Success, TValue? Value)> TryDeserializeAsync<TValue>(Stream stream, CancellationToken cancellationToken = default) {
        try {
            TValue? result = await DeserializeAsync<TValue>(stream, cancellationToken);
            return (true, result);
        }
        catch(DeserializationFormatException) {
            return (false, default);
        }
    }
}
