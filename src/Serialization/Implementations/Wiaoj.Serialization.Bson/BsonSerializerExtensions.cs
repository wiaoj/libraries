using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IO;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using Wiaoj.Serialization.Bson;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.Serialization;
#pragma warning restore IDE0130 // Namespace does not match folder structure
/// <summary>
/// Extension methods to register BSON serializers in ISerializationBuilder.
/// </summary>
public static class BsonSerializerExtensions {
    static BsonSerializerExtensions() {
        try {

            BsonSerializer.RegisterSerializer(new GuidSerializer(GuidRepresentation.Standard));
            BsonSerializer.RegisterSerializer(new ObjectSerializer());
        }
        catch(BsonSerializationException) {
        }
    }
    /// <summary>
    /// Registers BSON as the default (keyless) serializer with default settings.
    /// </summary>
    public static ISerializerConfigurator<KeylessRegistration> UseBson(this ISerializationBuilder builder) {
        Preca.ThrowIfNull(builder);
        return builder.UseBson<KeylessRegistration>(_ => { }, _ => { });
    }

    /// <summary>
    /// Registers BSON as the default (keyless) serializer with custom context configuration.
    /// </summary>
    public static ISerializerConfigurator<KeylessRegistration> UseBson(
         this ISerializationBuilder builder,
         Action<BsonSerializationContext.Builder>? serializationConfigurator = null,
         Action<BsonDeserializationContext.Builder>? deserializationConfigurator = null,
         BsonSerializationArgs serializationArgs = default) {
        return builder.UseBson<KeylessRegistration>(serializationConfigurator, deserializationConfigurator, serializationArgs);
    }

    /// <summary>
    /// Registers BSON as a named serializer for the given key type with default settings.
    /// </summary>
    public static ISerializerConfigurator<TKey> UseBson<TKey>(this ISerializationBuilder builder)
        where TKey : ISerializerKey {
        Preca.ThrowIfNull(builder);
        return builder.UseBson<TKey>(_ => { }, _ => { });
    }

    /// <summary>
    /// Registers BSON as a named serializer for the given key type with custom context configuration. 
    /// </summary>
    public static ISerializerConfigurator<TKey> UseBson<TKey>(
        this ISerializationBuilder builder,
        Action<BsonSerializationContext.Builder>? serializationConfigurator = null,
        Action<BsonDeserializationContext.Builder>? deserializationConfigurator = null,
        BsonSerializationArgs serializationArgs = default)
        where TKey : ISerializerKey {
        Preca.ThrowIfNull(builder);

        Action<BsonSerializationContext.Builder> finalSerializationConfig = serializationConfigurator ?? (_ => { });
        Action<BsonDeserializationContext.Builder> finalDeserializationConfig = deserializationConfigurator ?? (_ => { });
        builder.ConfigureServices(services => services.TryAddSingleton<RecyclableMemoryStreamManager>());
        return builder.AddSerializer(sp =>
            new BsonSerializer<TKey>(
                finalSerializationConfig,
                finalDeserializationConfig,
                serializationArgs,
                sp.GetRequiredService<RecyclableMemoryStreamManager>()
            ));
    }

    /// <summary>Registers keyed BSON serialization with explicit write arguments and default reader and writer configuration.</summary>
    public static ISerializerConfigurator<TKey> UseBson<TKey>(
       this ISerializationBuilder builder,
       BsonSerializationArgs serializationArgs)
       where TKey : ISerializerKey {
        return builder.UseBson<TKey>(null, null, serializationArgs);
    }

    /// <summary>Registers default BSON serialization with explicit write arguments and default reader and writer configuration.</summary>
    public static ISerializerConfigurator<KeylessRegistration> UseBson(
        this ISerializationBuilder builder,
        BsonSerializationArgs serializationArgs) {
        return builder.UseBson<KeylessRegistration>(null, null, serializationArgs);
    }

    /// <summary>
    /// Tries to register BSON as the default (keyless) serializer.
    /// </summary>
    public static ISerializerConfigurator<KeylessRegistration> TryUseBson(this ISerializationBuilder builder) {
        Preca.ThrowIfNull(builder);
        return builder.TryUseBson<KeylessRegistration>(_ => { }, _ => { });
    }

    /// <summary>
    /// Tries to register BSON as the default (keyless) serializer with custom configuration.
    /// </summary>
    public static ISerializerConfigurator<KeylessRegistration> TryUseBson(
         this ISerializationBuilder builder,
         Action<BsonSerializationContext.Builder>? serializationConfigurator = null,
         Action<BsonDeserializationContext.Builder>? deserializationConfigurator = null,
         BsonSerializationArgs serializationArgs = default) {
        return builder.TryUseBson<KeylessRegistration>(serializationConfigurator, deserializationConfigurator, serializationArgs);
    }

    /// <summary>
    /// Tries to register BSON as a named serializer.
    /// </summary>
    public static ISerializerConfigurator<TKey> TryUseBson<TKey>(this ISerializationBuilder builder)
        where TKey : ISerializerKey {
        Preca.ThrowIfNull(builder);
        return builder.TryUseBson<TKey>(_ => { }, _ => { });
    }

    /// <summary>
    /// Tries to register BSON as a named serializer with custom configuration.
    /// </summary>
    public static ISerializerConfigurator<TKey> TryUseBson<TKey>(
        this ISerializationBuilder builder,
        Action<BsonSerializationContext.Builder>? serializationConfigurator = null,
        Action<BsonDeserializationContext.Builder>? deserializationConfigurator = null,
        BsonSerializationArgs serializationArgs = default)
        where TKey : ISerializerKey {
        Preca.ThrowIfNull(builder);

        Action<BsonSerializationContext.Builder> finalSerializationConfig = serializationConfigurator ?? (_ => { });
        Action<BsonDeserializationContext.Builder> finalDeserializationConfig = deserializationConfigurator ?? (_ => { });
        builder.ConfigureServices(services => services.TryAddSingleton<RecyclableMemoryStreamManager>());

        // Use TryAddSerializer here
        return builder.TryAddSerializer(sp =>
            new BsonSerializer<TKey>(
                finalSerializationConfig,
                finalDeserializationConfig,
                serializationArgs,
                sp.GetRequiredService<RecyclableMemoryStreamManager>()
            ));
    }

    /// <summary>Registers BSON with explicit write arguments only if the key has no serializer.</summary>
    public static ISerializerConfigurator<TKey> TryUseBson<TKey>(
       this ISerializationBuilder builder,
       BsonSerializationArgs serializationArgs)
       where TKey : ISerializerKey {
        return builder.TryUseBson<TKey>(null, null, serializationArgs);
    }

    /// <summary>Registers BSON with explicit write arguments only if no default serializer exists.</summary>
    public static ISerializerConfigurator<KeylessRegistration> TryUseBson(
        this ISerializationBuilder builder,
        BsonSerializationArgs serializationArgs) {
        return builder.TryUseBson<KeylessRegistration>(null, null, serializationArgs);
    }

    /// <summary>Replaces the selected registration with a BSON serializer using the supplied context callbacks and write arguments.</summary>
    public static ISerializerConfigurator<TKey> UseBson<TKey>(
    this ISerializerConfigurator<TKey> configurator,
    Action<BsonSerializationContext.Builder>? serializationConfigurator = null,
    Action<BsonDeserializationContext.Builder>? deserializationConfigurator = null,
    BsonSerializationArgs serializationArgs = default) where TKey : ISerializerKey {
        configurator.Builder.ConfigureServices(services => services.TryAddSingleton<RecyclableMemoryStreamManager>());

        return configurator.Builder.ReplaceSerializer<TKey>(sp =>
            new BsonSerializer<TKey>(
                serializationConfigurator ?? (_ => { }),
                deserializationConfigurator ?? (_ => { }),
                serializationArgs,
                sp.GetRequiredService<RecyclableMemoryStreamManager>()
            ));
    }
}