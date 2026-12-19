#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.BloomFilter;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Root configuration options for Bloom Filter services.
/// </summary>
public class BloomFilterOptions {
    /// <summary>
    /// The default configuration section name in application settings.
    /// </summary>
    public const string SectionName = "BloomFilter";

    /// <summary>
    /// Default global hash seed used when individual filters do not specify one.
    /// If null, the factory's internal default seed is used.
    /// </summary>
    public long? DefaultHashSeed { get; set; }

    /// <summary>
    /// Lifecycle and background worker options.
    /// </summary>
    public LifecycleOptions Lifecycle { get; set; } = new();

    /// <summary>
    /// Dictionary of configured filter definitions keyed by filter name.
    /// </summary>
    public Dictionary<string, FilterDefinition> Filters { get; set; } = [];

    /// <summary>
    /// Validates the global Bloom Filter options and all configured filter definitions.
    /// </summary>
    public void Validate() {
        if(this.Lifecycle.AutoSaveInterval <= TimeSpan.Zero) {
            throw new ArgumentOutOfRangeException(nameof(this.Lifecycle.AutoSaveInterval), "AutoSaveInterval must be greater than zero.");
        }

        if(this.Lifecycle.ShardingThresholdBytes <= 0) {
            throw new ArgumentOutOfRangeException(nameof(this.Lifecycle.ShardingThresholdBytes), "ShardingThresholdBytes must be greater than zero.");
        }

        foreach((string? name, FilterDefinition? filter) in this.Filters) {
            filter.Validate(name);
        }
    }
}
