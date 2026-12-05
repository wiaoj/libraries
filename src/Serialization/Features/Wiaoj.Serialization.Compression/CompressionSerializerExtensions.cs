using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IO;
using System.IO.Compression;
using Wiaoj.Extensions.DependencyInjection;
using Wiaoj.Serialization.Compression;
using Wiaoj.Serialization.Compression.Compressors;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.Serialization;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Provides extension methods to add compression capabilities to a serializer configuration.
/// </summary> 
public static class CompressionSerializerExtensions {
    private static ISerializerConfigurator<TKey> AddCompression<TKey>(
        this ISerializerConfigurator<TKey> configurator,
        Func<IServiceProvider, ICompressor> compressorFactory, int? maxDecompressedBytes) where TKey : ISerializerKey {
        Preca.ThrowIfNull(configurator);

        configurator.Builder.ConfigureServices(services => {
            services.TryAddSingleton<RecyclableMemoryStreamManager>();
            services.Decorate<ISerializer<TKey>>((innerSerializer, provider) => {
                return new CompressionSerializerDecorator<TKey>(
                    innerSerializer: innerSerializer,
                    compressor: compressorFactory(provider),
                    streamManager: provider.GetRequiredService<RecyclableMemoryStreamManager>(),
                    maxDecompressedBytes: maxDecompressedBytes
                );
            });
        });

        return configurator;
    }

    /// <summary>
    /// Wraps the serializer with Brotli compression.
    /// </summary>
    public static ISerializerConfigurator<TKey> WithBrotliCompression<TKey>(
       this ISerializerConfigurator<TKey> configurator,
       CompressionLevel compressionLevel = CompressionLevel.Optimal) where TKey : ISerializerKey {
        return AddBrotli(configurator, compressionLevel, maxDecompressedBytes: null);
    }

    /// <summary>Wraps the serializer with Brotli and an opt-in decompressed-byte ceiling on reads.</summary>
    /// <param name="configurator">The serializer registration to decorate.</param>
    /// <param name="compressionLevel">The level used when writing; existing wire format is unchanged.</param>
    /// <param name="maxDecompressedBytes">Maximum decoded bytes before deserialization (strictly positive).</param>
    /// <returns>The same configurator.</returns>
    /// <remarks>Reads validate the whole decoded payload before calling the inner serializer.</remarks>
    public static ISerializerConfigurator<TKey> WithBrotliCompression<TKey>(
        this ISerializerConfigurator<TKey> configurator, CompressionLevel compressionLevel,
        int maxDecompressedBytes) where TKey : ISerializerKey {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDecompressedBytes);
        return AddBrotli(configurator, compressionLevel, maxDecompressedBytes);
    }

    private static ISerializerConfigurator<TKey> AddBrotli<TKey>(ISerializerConfigurator<TKey> configurator,
        CompressionLevel compressionLevel, int? maxDecompressedBytes) where TKey : ISerializerKey {
        return configurator.AddCompression(provider => {
            return new BrotliCompressor(
                compressionLevel,
                streamManager: provider.GetRequiredService<RecyclableMemoryStreamManager>());
        }, maxDecompressedBytes);
    }

    /// <summary>
    /// Wraps the serializer with Gzip compression.
    /// </summary>
    public static ISerializerConfigurator<TKey> WithGzipCompression<TKey>(
       this ISerializerConfigurator<TKey> configurator,
       CompressionLevel compressionLevel = CompressionLevel.Optimal) where TKey : ISerializerKey {
        return AddGzip(configurator, compressionLevel, maxDecompressedBytes: null);
    }

    /// <summary>Wraps the serializer with Gzip and an opt-in decompressed-byte ceiling on reads.</summary>
    /// <param name="configurator">The serializer registration to decorate.</param>
    /// <param name="compressionLevel">The level used when writing; existing wire format is unchanged.</param>
    /// <param name="maxDecompressedBytes">Maximum decoded bytes before deserialization (strictly positive).</param>
    /// <returns>The same configurator.</returns>
    /// <remarks>Reads validate the whole decoded payload before calling the inner serializer.</remarks>
    public static ISerializerConfigurator<TKey> WithGzipCompression<TKey>(
        this ISerializerConfigurator<TKey> configurator, CompressionLevel compressionLevel,
        int maxDecompressedBytes) where TKey : ISerializerKey {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDecompressedBytes);
        return AddGzip(configurator, compressionLevel, maxDecompressedBytes);
    }

    private static ISerializerConfigurator<TKey> AddGzip<TKey>(ISerializerConfigurator<TKey> configurator,
        CompressionLevel compressionLevel, int? maxDecompressedBytes) where TKey : ISerializerKey {
        return configurator.AddCompression(provider => {
            return new GzipCompressor(
                compressionLevel,
                streamManager: provider.GetRequiredService<RecyclableMemoryStreamManager>());
        }, maxDecompressedBytes);
    }
}
