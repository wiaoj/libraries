using System.Diagnostics.CodeAnalysis;

namespace Wiaoj.Serialization;
/// <summary>
/// Provides access to serializers registered in the DI container.
/// </summary>
public interface ISerializerProvider {
    /// <summary>
    /// Gets the serializer instance for the specified <typeparamref name="TKey"/>.
    /// </summary>
    /// <typeparam name="TKey">
    /// The serializer key type. Must implement <see cref="ISerializerKey"/>.
    /// </typeparam>
    /// <returns>
    /// The serializer for the given <typeparamref name="TKey"/>.
    /// </returns>
    ISerializer<TKey> GetSerializer<TKey>() where TKey : notnull, ISerializerKey;

    /// <summary>
    /// Gets the default <see cref="ISerializer"/> instance.
    /// </summary>
    /// <returns>
    /// The non-generic serializer instance.
    /// </returns>
    ISerializer GetSerializer();

    /// <summary>
    /// Gets the serializer for the given <paramref name="keyType"/>.
    /// </summary>
    /// <param name="keyType">
    /// The type used as a serializer key. Must implement <see cref="ISerializerKey"/>.
    /// </param>
    /// <returns>
    /// The serializer instance if found; an implementation may return <see langword="null"/> if none is registered.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="keyType"/> does not implement <see cref="ISerializerKey"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">Thrown by the default DI provider when no serializer is registered for the key.</exception>
    ISerializer? GetSerializer([NotNull] Type keyType);

    /// <summary>Gets the serializer for a key type known at run time; a missing registration is an error.</summary>
    ISerializer GetRequiredSerializer([NotNull] Type keyType);

    /// <summary>Gets the serializer for a key, or null if the key has no registration.</summary>
    ISerializer<TKey>? TryGetSerializer<TKey>() where TKey : notnull, ISerializerKey; 
}