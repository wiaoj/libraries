#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.BloomFilter;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Architectural variant of a Bloom Filter instance.
/// </summary>
public enum BloomFilterType {
    /// <summary> Standard fixed-capacity filter (single or auto-sharded). </summary>
    InMemory,
    /// <summary> Explicitly partitioned filter across power-of-two shards to eliminate LOH allocations and scale concurrency. </summary>
    Sharded,
    /// <summary> Dynamically layered filter that scales as saturation increases. </summary>
    Scalable,
    /// <summary> Time-windowed sliding filter with rotating shards. </summary>
    Rotating
}
