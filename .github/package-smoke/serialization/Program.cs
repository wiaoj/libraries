using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Serialization;
using Wiaoj.Serialization.Compression;

if (JsonSerializer.IsReflectionEnabledByDefault)
    throw new InvalidOperationException("This consumer must not fall back to reflection.");

var services = new ServiceCollection();
services.AddWiaojSerializer(builder => {
    builder.UseSystemTextJson<PackageJsonKey>(SmokeJsonContext.Default);
    builder.UseSystemTextJson<GzipKey>(SmokeJsonContext.Default).WithGzipCompression();
    builder.UseSystemTextJson<BrotliKey>(SmokeJsonContext.Default).WithBrotliCompression();
    builder.UseSystemTextJson<BoundedGzipKey>(SmokeJsonContext.Default)
        .WithGzipCompression(CompressionLevel.Optimal, maxDecompressedBytes: 64);
    builder.UseSystemTextJson<BoundedBrotliKey>(SmokeJsonContext.Default)
        .WithBrotliCompression(CompressionLevel.Optimal, maxDecompressedBytes: 64);
});
using ServiceProvider provider = services.BuildServiceProvider();
var serializer = provider.GetRequiredService<ISerializer<PackageJsonKey>>();

var written = new RegisteredModel("native", 42);
byte[] bytes = serializer.Serialize(written);
if (serializer.Deserialize<RegisteredModel>(bytes) != written
    || serializer.Deserialize(bytes, typeof(RegisteredModel)) is not RegisteredModel runtime || runtime != written
    || !serializer.TryDeserialize(bytes, out RegisteredModel? restored) || restored != written)
    throw new InvalidOperationException("Registered types must round-trip using packaged metadata.");

using var stream = new MemoryStream(bytes);
if (await serializer.DeserializeAsync<RegisteredModel>(stream, CancellationToken.None) != written || !stream.CanRead)
    throw new InvalidOperationException("Registered streaming metadata or leave-open behavior failed.");

if (!serializer.TryDeserialize("null"u8.ToArray(), out RegisteredModel? nullValue) || nullValue is not null)
    throw new InvalidOperationException("A valid nullable JSON null must succeed.");
if (serializer.TryDeserialize("{"u8.ToArray(), out RegisteredModel? _))
    throw new InvalidOperationException("Malformed JSON must fail TryDeserialize.");

RequireFailure<UnsupportedTypeException>(() => serializer.Serialize(new MissingMetadata("missing")));
RequireFailure<NotSupportedException>(() => serializer.TryDeserialize(bytes, out MissingMetadata? _));
RequireFailure<NotSupportedException>(() => serializer.Deserialize(bytes, typeof(MissingMetadata)));
Console.WriteLine("Packaged STJ Native AOT: source-generated generic/runtime/stream round-trip, null, malformed data and explicit missing metadata verified.");

await VerifyCompression<GzipKey, BoundedGzipKey>(provider, written, "Gzip");
await VerifyCompression<BrotliKey, BoundedBrotliKey>(provider, written, "Brotli");

static async Task VerifyCompression<TKey, TBounded>(ServiceProvider provider, RegisteredModel value, string codec)
    where TKey : ISerializerKey where TBounded : ISerializerKey {
    var serializer = provider.GetRequiredService<ISerializer<TKey>>();
    var bounded = provider.GetRequiredService<ISerializer<TBounded>>();
    byte[] packed = serializer.Serialize(value);
    if (serializer.Deserialize<RegisteredModel>(packed) != value || bounded.Deserialize<RegisteredModel>(packed) != value)
        throw new InvalidOperationException($"{codec} direct and bounded byte paths must round-trip.");
    using (var input = new MemoryStream(packed)) {
        if (await bounded.DeserializeAsync<RegisteredModel>(input, CancellationToken.None) != value || !input.CanRead)
            throw new InvalidOperationException($"{codec} bounded async read did not round-trip with an open stream.");
    }
    byte[] oversized = serializer.Serialize(new RegisteredModel(new string('x', 256), 1));
    RequireFailure<DecompressedByteLimitExceededException>(() => bounded.TryDeserialize(oversized, out RegisteredModel? _));
    using var largeInput = new MemoryStream(oversized);
    try {
        _ = await bounded.TryDeserializeAsync<RegisteredModel>(largeInput, CancellationToken.None);
        throw new InvalidOperationException($"{codec} bounded TryAsync accepted an oversized payload.");
    }
    catch (DecompressedByteLimitExceededException error) when (error.MaxDecompressedBytes == 64 && largeInput.CanRead) {
        Console.WriteLine($"Packaged {codec} Native AOT: round-trip and distinct decoded-byte limit verified.");
    }
}

static void RequireFailure<TException>(Action operation) where TException : Exception {
    try {
        operation();
    }
    catch(TException) {
        return;
    }
    throw new InvalidOperationException($"The operation must throw {typeof(TException).Name}.");
}

internal readonly struct PackageJsonKey : ISerializerKey;
internal readonly struct GzipKey : ISerializerKey;
internal readonly struct BrotliKey : ISerializerKey;
internal readonly struct BoundedGzipKey : ISerializerKey;
internal readonly struct BoundedBrotliKey : ISerializerKey;
internal sealed record RegisteredModel(string Name, int Count);
internal sealed record MissingMetadata(string Name);
[JsonSerializable(typeof(RegisteredModel))]
internal sealed partial class SmokeJsonContext : JsonSerializerContext;
