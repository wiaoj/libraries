namespace Wiaoj.Serialization.Transcoding;

/// <summary>Starts conversion by selecting a source serializer and supplying data in its format.</summary>
public interface ITranscoder {
    /// <summary>
    /// Starts the transcoding process by specifying the source data and its format.
    /// </summary>
    ITranscodingContext From<TSourceKey>(byte[] sourceData) where TSourceKey : notnull, ISerializerKey;
}