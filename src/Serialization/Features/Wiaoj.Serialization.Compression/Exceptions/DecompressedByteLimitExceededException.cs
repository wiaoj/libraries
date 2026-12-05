namespace Wiaoj.Serialization.Compression;

/// <summary>A decoded payload exceeded the explicitly configured decompressed byte limit.</summary>
public sealed class DecompressedByteLimitExceededException : WiaojCompressionException {
    /// <summary>Initializes the exception with the configured limit.</summary>
    /// <param name="maxDecompressedBytes">The maximum permitted number of decoded bytes.</param>
    public DecompressedByteLimitExceededException(int maxDecompressedBytes)
        : base($"The payload exceeds the decompressed byte limit of {maxDecompressedBytes} bytes.") {
        this.MaxDecompressedBytes = maxDecompressedBytes;
    }

    /// <summary>Gets the configured maximum permitted number of decoded bytes.</summary>
    public int MaxDecompressedBytes { get; }
}
