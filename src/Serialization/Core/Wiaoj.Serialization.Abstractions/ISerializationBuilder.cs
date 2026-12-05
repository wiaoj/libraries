namespace Wiaoj.Serialization;
/// <summary>
/// Builder for configuring and registering serializers with the dependency injection container.
/// </summary>
public interface ISerializationBuilder {
    /// <summary>
    /// Registers a serializer for the specified key type.
    /// </summary>
    /// <typeparam name="TKey">The serializer key type. Must implement <see cref="ISerializerKey"/>.</typeparam>
    /// <param name="factory">Factory function to create the serializer instance.</param>
    /// <returns>A configurator for the registered serializer.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown if a serializer with the same key type has already been registered.
    /// </exception>
    ISerializerConfigurator<TKey> AddSerializer<TKey>(Func<IServiceProvider, ISerializer<TKey>> factory) where TKey : ISerializerKey;

    /// <summary>
    /// Registers a default (keyless) serializer.
    /// </summary>
    /// <param name="factory">Factory function to create the serializer instance.</param>
    /// <returns>A configurator for the registered keyless serializer.</returns>
    ISerializerConfigurator<KeylessRegistration> AddSerializer(Func<IServiceProvider, ISerializer<KeylessRegistration>> factory);

    /// <summary>
    /// Tries to register a serializer for the specified key type.
    /// If a serializer with the same key is already registered, this operation does nothing but still returns a configurator.
    /// </summary>
    /// <typeparam name="TKey">The serializer key type.</typeparam>
    /// <param name="factory">Factory function to create the serializer instance.</param>
    /// <returns>A configurator to continue chaining.</returns>
    ISerializerConfigurator<TKey> TryAddSerializer<TKey>(Func<IServiceProvider, ISerializer<TKey>> factory) where TKey : ISerializerKey;

    /// <summary>
    /// Tries to register a default (keyless) serializer.
    /// If a default serializer is already registered, this operation does nothing.
    /// </summary>
    ISerializerConfigurator<KeylessRegistration> TryAddSerializer(Func<IServiceProvider, ISerializer<KeylessRegistration>> factory);

    /// <summary>
    /// Replaces an existing serializer registration for the specified key type.
    /// If the serializer does not exist, it simply adds it.
    /// </summary>
    ISerializerConfigurator<TKey> ReplaceSerializer<TKey>(Func<IServiceProvider, ISerializer<TKey>> factory) where TKey : ISerializerKey;

    /// <summary>Replaces the default serializer, or adds it if no default has been registered.</summary>
    ISerializerConfigurator<KeylessRegistration> ReplaceSerializer(Func<IServiceProvider, ISerializer<KeylessRegistration>> factory);
}