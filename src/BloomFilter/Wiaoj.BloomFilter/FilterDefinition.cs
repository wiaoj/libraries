using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.BloomFilter;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Definition parameters for a specific named Bloom Filter.
/// </summary>
public class FilterDefinition {
    /// <summary> Expected item capacity (n). </summary>
    public long ExpectedItems { get; set; }

    /// <summary> Target false positive probability (p), strictly between 0 and 1. </summary>
    public double ErrorRate { get; set; }

    /// <summary> The architectural filter type. </summary>
    public BloomFilterType Type { get; set; } = BloomFilterType.InMemory;

    /// <summary> Capacity multiplier for newly spawned layers in Scalable filters. </summary>
    public double GrowthRate { get; set; } = 2.0;

    /// <summary> Saturation threshold (0.0 to 1.0) that triggers a new layer in Scalable filters. </summary>
    public double SaturationThreshold { get; set; } = 0.50;

    /// <summary> Total time window duration for Rotating filters. </summary>
    public TimeSpan WindowSize { get; set; }

    /// <summary> Total number of active sliding shards for Rotating filters, or explicit partition shards for Sharded filters. </summary>
    public int ShardCount { get; set; }

    /// <summary>
    /// Validates the filter definition options and throws an exception if any parameters are invalid.
    /// </summary>
    /// <param name="filterName">The name of the filter being validated.</param>
    public void Validate(string filterName) {
        Preca.ThrowIfNullOrWhiteSpace(filterName);

        if(this.ExpectedItems <= 0) {
            throw new ArgumentOutOfRangeException(nameof(this.ExpectedItems), $"Filter '{filterName}' ExpectedItems must be greater than zero.");
        }

        if(this.ErrorRate is <= 0.0 or >= 1.0) {
            throw new ArgumentOutOfRangeException(nameof(this.ErrorRate), $"Filter '{filterName}' ErrorRate must be strictly between 0 and 1.");
        }

        switch(this.Type) {
            case BloomFilterType.Sharded:
                if(this.ShardCount != 0 && (this.ShardCount < 2 || (this.ShardCount & (this.ShardCount - 1)) != 0)) {
                    throw new ArgumentException($"Filter '{filterName}' ShardCount must be at least 2 and a power of 2 (or 0 for automatic calculation), but received {this.ShardCount}.", nameof(this.ShardCount));
                }
                break;

            case BloomFilterType.Scalable:
                if(this.GrowthRate <= 1.0) {
                    throw new ArgumentOutOfRangeException(nameof(this.GrowthRate), $"Filter '{filterName}' GrowthRate must be greater than 1.0, but received {this.GrowthRate}.");
                }
                if(this.SaturationThreshold is <= 0.0 or >= 1.0) {
                    throw new ArgumentOutOfRangeException(nameof(this.SaturationThreshold), $"Filter '{filterName}' SaturationThreshold must be strictly between 0 and 1, but received {this.SaturationThreshold}.");
                }
                break;

            case BloomFilterType.Rotating:
                if(this.WindowSize <= TimeSpan.Zero) {
                    throw new ArgumentOutOfRangeException(nameof(this.WindowSize), $"Filter '{filterName}' WindowSize must be greater than zero for Rotating filters.");
                }
                if(this.ShardCount < 1) {
                    throw new ArgumentOutOfRangeException(nameof(this.ShardCount), $"Filter '{filterName}' ShardCount must be at least 1 for Rotating filters.");
                }
                break;
        }
    }
}