using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using MemoryPack;
using MessagePack;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Serialization;
using Wiaoj.Serialization.Transcoding;

if (args.Length != 2 || args[0] is not ("write" or "read"))
    throw new ArgumentException("Usage: Consumer (write|read) <fixture-directory>.");

var services = new ServiceCollection();
services.AddWiaojSerializer(builder => {
    builder.UseSystemTextJson();
    builder.UseSystemTextJson<CamelJsonKey>(new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    builder.UseMessagePack<MessagePackKey>();
    builder.UseMemoryPack<MemoryPackKey>();
    builder.UseBson<BsonKey>();
    builder.UseYamlDotNet<YamlKey>();
    builder.UseSystemTextJson<GzipKey>().WithGzipCompression();
    builder.UseSystemTextJson<BrotliKey>().WithBrotliCompression();
    builder.AddTranscoding();
});
using ServiceProvider provider = services.BuildServiceProvider();
ISerializer json = provider.GetRequiredService<ISerializer>();
ISerializer<CamelJsonKey> camel = provider.GetRequiredService<ISerializer<CamelJsonKey>>();
ISerializer<MessagePackKey> messagePack = provider.GetRequiredService<ISerializer<MessagePackKey>>();
ISerializer<MemoryPackKey> memoryPack = provider.GetRequiredService<ISerializer<MemoryPackKey>>();
ISerializer<BsonKey> bson = provider.GetRequiredService<ISerializer<BsonKey>>();
ISerializer<YamlKey> yaml = provider.GetRequiredService<ISerializer<YamlKey>>();
ISerializer<GzipKey> gzip = provider.GetRequiredService<ISerializer<GzipKey>>();
ISerializer<BrotliKey> brotli = provider.GetRequiredService<ISerializer<BrotliKey>>();
Check(ReferenceEquals(json, provider.GetRequiredService<ISerializer>()), "Default registration should be a singleton.");
Check(ReferenceEquals(camel, provider.GetRequiredService<ISerializer<CamelJsonKey>>()), "Named registration should be a singleton.");
Check(!ReferenceEquals(camel, json), "Named and default options should remain independent.");
var lookup = provider.GetRequiredService<ISerializerProvider>();
Check(ReferenceEquals(camel, lookup.GetSerializer(typeof(CamelJsonKey))), "Runtime key should resolve the same registration.");
Check(lookup.TryGetSerializer<MissingKey>() is null, "Optional lookup for an absent key must be null.");
ExpectFailure<InvalidOperationException>(() => lookup.GetSerializer<MissingKey>());
Table fixture = new() { RowId = 42, DisplayName = "İstanbul café 👋" };
Check(camel.SerializeToString(fixture).Contains("\"displayName\"", StringComparison.Ordinal), "The named option should apply.");
Check(json.SerializeToString(fixture).Contains("\"DisplayName\"", StringComparison.Ordinal), "Named options must not change the default.");

var codecs = new (string Name, ISerializer Codec, bool TextIsBase64)[] {
    ("json", json, false),
    ("json-camel", camel, false),
    ("messagepack", messagePack, true),
    ("memorypack", memoryPack, true),
    ("bson", bson, true),
    ("yaml", yaml, false),
    ("gzip-json", gzip, true),
    ("brotli-json", brotli, true),
};

Directory.CreateDirectory(args[1]);
foreach (var (name, codec, textIsBase64) in codecs) {
    byte[] bytes = codec.Serialize(fixture);
    string text = codec.SerializeToString(fixture);
    string binaryPath = Path.Combine(args[1], name + ".bin");
    string textPath = Path.Combine(args[1], name + ".txt");

    if (args[0] == "write") {
        File.WriteAllBytes(binaryPath, bytes);
        File.WriteAllText(textPath, text);
    }
    else {
        byte[] incoming = File.ReadAllBytes(binaryPath);
        string incomingText = File.ReadAllText(textPath);
        Check(incoming.AsSpan().SequenceEqual(bytes), $"{name}: deterministic byte output changed.");
        Check(incomingText == text, $"{name}: deterministic text output changed.");
        Check(Same(codec.Deserialize<Table>(incoming), fixture), $"{name}: generic reader differs.");
        Check(Same(codec.Deserialize(incoming, typeof(Table)) as Table, fixture), $"{name}: runtime type reader differs.");
        Check(Same(codec.Deserialize<Table>(ByteSegments(incoming)), fixture), $"{name}: segmented reader differs.");
        Check(Same(codec.DeserializeFromString(incomingText, typeof(Table)) as Table, fixture), $"{name}: runtime text differs.");
        Check(codec.TryDeserialize(incoming, out Table? result) && Same(result, fixture), $"{name}: Try reader differs.");
        using var stream = new MemoryStream(incoming);
        Check(Same(await codec.DeserializeAsync(stream, typeof(Table), CancellationToken.None) as Table, fixture), $"{name}: stream differs.");
        Check(stream.CanRead, $"{name}: stream did not remain open.");
    }
    if (textIsBase64) {
        Check(Convert.FromBase64String(text).AsSpan().SequenceEqual(bytes), $"{name}: Base64 no longer encodes its wire bytes.");
    }

    Console.WriteLine($"{args[0]} {name}: bytes={bytes.Length} sha256={Convert.ToHexString(SHA256.HashData(bytes))}");
}

// JSON null is a successful read for a nullable reference, unlike a missing key or wrong model.
byte[] nullJson = "null"u8.ToArray();
Check(json.TryDeserialize(nullJson, out Table? nullValue) && nullValue is null, "A valid JSON null was rejected.");
using (var stream = new MemoryStream(nullJson)) {
    var (success, value) = await json.TryDeserializeAsync<Table>(stream, CancellationToken.None);
    Check(success && value is null && stream.CanRead, "A valid streamed JSON null was rejected or closed.");
}

ITranscoder transcoder = provider.GetRequiredService<ITranscoder>();
byte[] wire = camel.Serialize(fixture);
byte[] transcoded = transcoder.From<CamelJsonKey>(wire).To<MessagePackKey, Table>();
Check(transcoded.AsSpan().SequenceEqual(messagePack.Serialize(fixture)), "Typed JSON→MessagePack transcoding changed.");
ExpectFailure<InvalidOperationException>(() => transcoder.From<MissingKey>(wire).To<MessagePackKey, Table>());
ExpectFailure<InvalidOperationException>(() => transcoder.From<CamelJsonKey>(wire).To<MissingKey, Table>());
ExpectFailure<DeserializationFormatException>(() => transcoder.From<CamelJsonKey>("42"u8.ToArray()).To<MessagePackKey, Table>());

// From borrows the array until To. The output, in contrast, is owned by the caller.
var pending = transcoder.From<CamelJsonKey>(wire);
Table edited = new() { RowId = 43, DisplayName = fixture.DisplayName };
byte[] replacement = camel.Serialize(edited);
Check(replacement.Length == wire.Length, "Borrow fixture lengths differ.");
replacement.CopyTo(wire, 0);
byte[] borrowed = pending.To<MessagePackKey, Table>();
Array.Clear(wire);
Check(Same(messagePack.Deserialize<Table>(borrowed), edited), "Borrowed input timing or output ownership changed.");
Console.WriteLine("Serialization package wire fixture and typed transcoding checks passed.");

static void ExpectFailure<TException>(Action action) where TException : Exception {
    try {
        action();
    }
    catch (TException) {
        return;
    }
    throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
}

static bool Same(Table? actual, Table expected) =>
    actual is not null && actual.RowId == expected.RowId && actual.DisplayName == expected.DisplayName;

static void Check(bool condition, string error) {
    if (!condition) {
        throw new InvalidOperationException(error);
    }
}

static ReadOnlySequence<byte> ByteSegments(byte[] bytes) {
    Check(bytes.Length > 0, "A wire fixture should not be empty.");
    var first = new ByteSegment(bytes.AsMemory(0, 1));
    var last = first;
    for (int i = 1; i < bytes.Length; i++) {
        last = last.Append(bytes.AsMemory(i, 1));
    }
    return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
}

internal sealed class ByteSegment : ReadOnlySequenceSegment<byte> {
    public ByteSegment(ReadOnlyMemory<byte> value) => this.Memory = value;
    public ByteSegment Append(ReadOnlyMemory<byte> value) {
        var next = new ByteSegment(value) { RunningIndex = this.RunningIndex + this.Memory.Length };
        this.Next = next;
        return next;
    }
}

internal readonly struct MissingKey : ISerializerKey;
internal readonly struct CamelJsonKey : ISerializerKey;
internal readonly struct MessagePackKey : ISerializerKey;
internal readonly struct MemoryPackKey : ISerializerKey;
internal readonly struct BsonKey : ISerializerKey;
internal readonly struct YamlKey : ISerializerKey;
internal readonly struct GzipKey : ISerializerKey;
internal readonly struct BrotliKey : ISerializerKey;

[MemoryPackable]
[MessagePackObject(keyAsPropertyName: true)]
public sealed partial class Table {
    public int RowId { get; set; }
    public string DisplayName { get; set; } = "";
}
