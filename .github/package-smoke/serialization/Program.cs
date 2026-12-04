using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Serialization;

if (JsonSerializer.IsReflectionEnabledByDefault)
    throw new InvalidOperationException("This consumer must not fall back to reflection.");

var services = new ServiceCollection();
services.AddWiaojSerializer(builder => builder.UseSystemTextJson<PackageJsonKey>(SmokeJsonContext.Default));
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

static void RequireFailure<TException>(Action operation) where TException : Exception {
    try {
        operation();
    }
    catch(TException) {
        return;
    }
    throw new InvalidOperationException($"The missing metadata case must throw {typeof(TException).Name}.");
}

internal readonly struct PackageJsonKey : ISerializerKey;
internal sealed record RegisteredModel(string Name, int Count);
internal sealed record MissingMetadata(string Name);
[JsonSerializable(typeof(RegisteredModel))]
internal sealed partial class SmokeJsonContext : JsonSerializerContext;
