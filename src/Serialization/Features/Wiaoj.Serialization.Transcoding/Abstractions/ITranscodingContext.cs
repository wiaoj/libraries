namespace Wiaoj.Serialization.Transcoding;

/// <summary>Represents a conversion with a selected source and lets the caller choose the destination format.</summary>
public interface ITranscodingContext {
    /// <summary>
    /// Completes the transcoding process by serializing the intermediate object to the destination format.
    /// This is the most performant method.
    /// </summary>
    byte[] To<TDestinationKey, TModel>() where TDestinationKey : notnull, ISerializerKey;
}