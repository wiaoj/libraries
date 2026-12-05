namespace Wiaoj.Serialization.Compression;
/// <summary>
/// Defines the contract for a compression and decompression algorithm.
/// </summary>
public interface ICompressor {
    /// <summary>
    /// Compresses the provided raw data.
    /// </summary>
    byte[] Compress(ReadOnlySpan<byte> plainBytes);

    /// <summary>
    /// Decompresses the provided compressed data.
    /// </summary>
    byte[] Decompress(ReadOnlySpan<byte> compressedData);

    /// <summary>Creates a stream that compresses data written into the destination stream.</summary>
    Stream CreateCompressionStream(Stream targetStream);
    /// <summary>Creates a stream that reads decompressed data from the source stream.</summary>
    Stream CreateDecompressionStream(Stream sourceStream);
}