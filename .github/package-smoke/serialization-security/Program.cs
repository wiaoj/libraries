using System.Buffers.Binary;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Primitives;
using Wiaoj.Security;
using Wiaoj.Serialization;

if (args.Length != 2 || args[0] is not ("write" or "read"))
    throw new ArgumentException("Usage: Consumer (write|read) <fixture-directory>.");

var expected = new FixtureRecord("synthetic serialization probe", 42);
Directory.CreateDirectory(args[1]);
if (args[0] == "write") {
    foreach (int version in new[] { 1, 2 }) {
        using ServiceProvider provider = Build(version);
        var serializer = provider.GetRequiredService<ISerializer<FixtureKey>>();
        byte[] encrypted = serializer.Serialize(expected);
        string text = serializer.SerializeToString(expected, typeof(FixtureRecord));
        CheckVersion(encrypted, text, version);
        File.WriteAllBytes(Path.Combine(args[1], $"wire-{version}.bin"), encrypted);
        File.WriteAllText(Path.Combine(args[1], $"wire-{version}.txt"), text);
    }
}
else {
    using ServiceProvider provider = Build(2);
    var serializer = provider.GetRequiredService<ISerializer<FixtureKey>>();
    foreach (int version in new[] { 1, 2 }) {
        byte[] encrypted = File.ReadAllBytes(Path.Combine(args[1], $"wire-{version}.bin"));
        string text = File.ReadAllText(Path.Combine(args[1], $"wire-{version}.txt"));
        CheckVersion(encrypted, text, version);
        if (serializer.Deserialize(encrypted, typeof(FixtureRecord)) is not FixtureRecord bytes || bytes != expected
            || serializer.DeserializeFromString(text, typeof(FixtureRecord)) is not FixtureRecord typed || typed != expected
            || !serializer.TryDeserialize(encrypted, out FixtureRecord? fromTry) || fromTry != expected)
            throw new InvalidOperationException($"Interoperability or retiree read failed for version {version}.");
    }
}
Console.WriteLine($"Serialization Security {args[0]} verified versions 1 and 2 (randomized ciphertext, runtime text and bytes).");

static ServiceProvider Build(int version) {
    var services = new ServiceCollection();
    services.AddSingleton<ISecretProtector<FixtureContext>>(_ => {
        // Public synthetic key material for a fixture only. AES-GCM still generates fresh nonces.
        using var master = new MasterKey(Secret.From<byte>(Enumerable.Repeat((byte)0xA3, 32).ToArray().AsSpan()));
        var ring = new KeyRingBuilder<FixtureContext>().WithCurrentKey(Key(master, version, isRetired: false));
        if (version == 2) {
            ring.WithRetiredKey(Key(master, 1, isRetired: true));
        }
        return ring.BuildProtector();
    });
    services.AddWiaojSerializer(builder => builder.UseSystemTextJson<FixtureKey>()
        .WithEncryption<FixtureKey, FixtureContext>());
    return services.BuildServiceProvider();
}

static EncryptionKey Key(MasterKey master, int version, bool isRetired) {
    byte[] material = Enumerable.Repeat((byte)(0x40 + version), 32).ToArray();
    return master.UnwrapToKey(master.Wrap(material), KeyVersion.Of(version), isRetired);
}

static void CheckVersion(byte[] bytes, string text, int version) {
    if (bytes.Length <= sizeof(int) || BinaryPrimitives.ReadInt32BigEndian(bytes) != version
        || !text.StartsWith($"v{version}.", StringComparison.Ordinal))
        throw new InvalidOperationException($"Encrypted envelope has the wrong version framing for key {version}.");
}

internal sealed class FixtureContext : ISecretContext;
internal readonly struct FixtureKey : ISerializerKey;
internal sealed record FixtureRecord(string Name, int Id);
