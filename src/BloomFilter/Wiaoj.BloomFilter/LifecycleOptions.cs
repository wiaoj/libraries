#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.BloomFilter;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Lifecycle and maintenance options for registered filters.
/// </summary>
public class LifecycleOptions {
    /// <summary>
    /// Interval between automatic background persistence cycles. Default: 5 minutes.
    /// </summary>
    public TimeSpan AutoSaveInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Indicates whether checksum verification is performed during filter reloads.
    /// </summary>
    public bool EnableIntegrityCheck { get; set; } = true;

    /// <summary>
    /// Indicates whether all registered filters are preloaded into memory on startup.
    /// </summary>
    public bool EnableWarmUp { get; set; } = true;

    /// <summary>
    /// Indicates whether auto-seeders are triggered when data is corrupted or missing.
    /// </summary>
    public bool AutoReseed { get; set; } = true;

    /// <summary>
    /// Threshold in bytes to automatically split large filters into multiple shards. Default: 100 MB.
    /// </summary>
    public long ShardingThresholdBytes { get; set; } = 100 * 1024 * 1024;

    /// <summary>
    /// Indicates whether to reinitialize an empty filter if configuration fingerprint mismatch occurs.
    /// </summary>
    public bool AutoResetOnMismatch { get; set; } = true;
}
