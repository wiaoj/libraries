using Microsoft.Extensions.DependencyInjection.Extensions;
using Wiaoj.Serialization.Transcoding;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.Serialization;
#pragma warning restore IDE0130 // Namespace does not match folder structure
/// <summary>Registers conversion between formats supported by the configured serializers.</summary>
public static class TranscodingSerializerExtensions {
    /// <summary>
    /// Adds the ITranscoder service to the service collection, enabling fluent transcoding between formats.
    /// This should be called after AddWiaojSerializer.
    /// </summary>
    public static ISerializationBuilder AddTranscoding(this ISerializationBuilder builder) {
        return builder.ConfigureServices(services => services.TryAddSingleton<ITranscoder, Transcoder>());
    }
}