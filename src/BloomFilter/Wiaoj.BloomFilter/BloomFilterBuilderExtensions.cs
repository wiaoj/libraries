using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.BloomFilter.DependencyInjection;
using Wiaoj.BloomFilter.Engine;
using Wiaoj.BloomFilter.Storage;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.BloomFilter;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Extension methods for configuring and registering Bloom Filters via explicit method overloads.
/// </summary>
public static class BloomFilterBuilderExtensions {

    #region Standard In-Memory Filter Overloads

    /// <summary>
    /// Registers a standard In-Memory Bloom Filter linked to a marker type tag.
    /// </summary>
    public static IBloomFilterBuilder AddInMemoryFilter<TTag>(
        this IBloomFilterBuilder builder,
        string name,
        long expectedItems,
        double errorRate) where TTag : notnull {

        Preca.ThrowIfNullOrWhiteSpace(name);
        Preca.ThrowIfNegativeOrZero(expectedItems);
        Preca.ThrowIfNotBetweenExclusive(errorRate, BloomFilterConfiguration.MinimumErrorRate, BloomFilterConfiguration.MaximumErrorRate);

        FilterDefinition definition = new() {
            ExpectedItems = expectedItems,
            ErrorRate = errorRate,
            Type = BloomFilterType.InMemory
        };

        return builder.RegisterFilterDefinition<TTag>(name, definition);
    }

    /// <summary>
    /// Registers a standard In-Memory Bloom Filter.
    /// </summary>
    public static IBloomFilterBuilder AddInMemoryFilter(
        this IBloomFilterBuilder builder,
        string name,
        long expectedItems,
        double errorRate) {

        Preca.ThrowIfNullOrWhiteSpace(name);
        Preca.ThrowIfNegativeOrZero(expectedItems);
        Preca.ThrowIfNotBetweenExclusive(errorRate, BloomFilterConfiguration.MinimumErrorRate, BloomFilterConfiguration.MaximumErrorRate);

        FilterDefinition definition = new() {
            ExpectedItems = expectedItems,
            ErrorRate = errorRate,
            Type = BloomFilterType.InMemory
        };

        return builder.RegisterFilterDefinition(name, definition);
    }

    /// <summary>
    /// Alias for <see cref="AddInMemoryFilter{TTag}"/>.
    /// </summary>
    public static IBloomFilterBuilder AddFilter<TTag>(
        this IBloomFilterBuilder builder,
        string name,
        long expectedItems,
        double errorRate) where TTag : notnull {
        return builder.AddInMemoryFilter<TTag>(name, expectedItems, errorRate);
    }

    /// <summary>
    /// Alias for <see cref="AddInMemoryFilter"/>.
    /// </summary>
    public static IBloomFilterBuilder AddFilter(
        this IBloomFilterBuilder builder,
        string name,
        long expectedItems,
        double errorRate) {
        return builder.AddInMemoryFilter(name, expectedItems, errorRate);
    }

    #endregion

    #region Sharded Filter Overloads

    /// <summary>
    /// Registers an explicitly partitioned Sharded Bloom Filter linked to a marker type tag with an optimal shard count.
    /// </summary>
    public static IBloomFilterBuilder AddShardedFilter<TTag>(
        this IBloomFilterBuilder builder,
        string name,
        long expectedItems,
        double errorRate) where TTag : notnull {
        return builder.AddShardedFilter<TTag>(name, expectedItems, errorRate, shardCount: 0);
    }

    /// <summary>
    /// Registers an explicitly partitioned Sharded Bloom Filter linked to a marker type tag with the specified power-of-two shard count.
    /// </summary>
    public static IBloomFilterBuilder AddShardedFilter<TTag>(
        this IBloomFilterBuilder builder,
        string name,
        long expectedItems,
        double errorRate,
        int shardCount) where TTag : notnull {

        Preca.ThrowIfNullOrWhiteSpace(name);
        Preca.ThrowIfNegativeOrZero(expectedItems);
        Preca.ThrowIfNotBetweenExclusive(errorRate, BloomFilterConfiguration.MinimumErrorRate, BloomFilterConfiguration.MaximumErrorRate);
        if(shardCount != 0) {
            Preca.ThrowIfLessThan(shardCount, 2, () => new ArgumentOutOfRangeException(nameof(shardCount), "Shard count must be at least 2."));
            Preca.ThrowIfNotPowerOfTwo(shardCount, () => new ArgumentException("Shard count must be a power of 2.", nameof(shardCount)));
        }

        FilterDefinition definition = new() {
            ExpectedItems = expectedItems,
            ErrorRate = errorRate,
            Type = BloomFilterType.Sharded,
            ShardCount = shardCount
        };

        return builder.RegisterFilterDefinition<TTag>(name, definition);
    }

    /// <summary>
    /// Registers an explicitly partitioned Sharded Bloom Filter with an optimal shard count.
    /// </summary>
    public static IBloomFilterBuilder AddShardedFilter(
        this IBloomFilterBuilder builder,
        string name,
        long expectedItems,
        double errorRate) {
        return builder.AddShardedFilter(name, expectedItems, errorRate, shardCount: 0);
    }

    /// <summary>
    /// Registers an explicitly partitioned Sharded Bloom Filter with the specified power-of-two shard count.
    /// </summary>
    public static IBloomFilterBuilder AddShardedFilter(
        this IBloomFilterBuilder builder,
        string name,
        long expectedItems,
        double errorRate,
        int shardCount) {

        Preca.ThrowIfNullOrWhiteSpace(name);
        Preca.ThrowIfNegativeOrZero(expectedItems);
        Preca.ThrowIfNotBetweenExclusive(errorRate, BloomFilterConfiguration.MinimumErrorRate, BloomFilterConfiguration.MaximumErrorRate);
        if(shardCount != 0) {
            Preca.ThrowIfLessThan(shardCount, 2, () => new ArgumentOutOfRangeException(nameof(shardCount), "Shard count must be at least 2."));
            Preca.ThrowIfNotPowerOfTwo(shardCount, () => new ArgumentException("Shard count must be a power of 2.", nameof(shardCount)));
        }

        FilterDefinition definition = new() {
            ExpectedItems = expectedItems,
            ErrorRate = errorRate,
            Type = BloomFilterType.Sharded,
            ShardCount = shardCount
        };

        return builder.RegisterFilterDefinition(name, definition);
    }

    #endregion

    #region Rotating Filter Overloads

    /// <summary>
    /// Registers a sliding-window Rotating Bloom Filter linked to a marker type tag.
    /// </summary>
    public static IBloomFilterBuilder AddRotatingFilter<TTag>(
        this IBloomFilterBuilder builder,
        string name,
        long expectedItems,
        double errorRate,
        TimeSpan windowSize,
        int shardCount) where TTag : notnull {

        Preca.ThrowIfNullOrWhiteSpace(name);
        Preca.ThrowIfNegativeOrZero(expectedItems);
        Preca.ThrowIfNotBetweenExclusive(errorRate, BloomFilterConfiguration.MinimumErrorRate, BloomFilterConfiguration.MaximumErrorRate);
        Preca.ThrowIfLessThan(shardCount, 1);

        FilterDefinition definition = new() {
            ExpectedItems = expectedItems,
            ErrorRate = errorRate,
            Type = BloomFilterType.Rotating,
            WindowSize = windowSize,
            ShardCount = shardCount
        };

        return builder.RegisterFilterDefinition<TTag>(name, definition);
    }

    /// <summary>
    /// Registers a sliding-window Rotating Bloom Filter.
    /// </summary>
    public static IBloomFilterBuilder AddRotatingFilter(
        this IBloomFilterBuilder builder,
        string name,
        long expectedItems,
        double errorRate,
        TimeSpan windowSize,
        int shardCount) {

        Preca.ThrowIfNullOrWhiteSpace(name);
        Preca.ThrowIfNegativeOrZero(expectedItems);
        Preca.ThrowIfNotBetweenExclusive(errorRate, BloomFilterConfiguration.MinimumErrorRate, BloomFilterConfiguration.MaximumErrorRate);
        Preca.ThrowIfLessThan(shardCount, 1);

        FilterDefinition definition = new() {
            ExpectedItems = expectedItems,
            ErrorRate = errorRate,
            Type = BloomFilterType.Rotating,
            WindowSize = windowSize,
            ShardCount = shardCount
        };

        return builder.RegisterFilterDefinition(name, definition);
    }

    #endregion

    #region Scalable Filter Overloads

    /// <summary>
    /// Registers a Scalable Bloom Filter linked to a marker type tag using default double growth and 50% saturation.
    /// </summary>
    public static IBloomFilterBuilder AddScalableFilter<TTag>(
        this IBloomFilterBuilder builder,
        string name,
        long initialCapacity,
        double errorRate) where TTag : notnull {
        return builder.AddScalableFilter<TTag>(name, initialCapacity, errorRate, GrowthRate.Double, 0.50);
    }

    /// <summary>
    /// Registers a Scalable Bloom Filter linked to a marker type tag with custom growth rate.
    /// </summary>
    public static IBloomFilterBuilder AddScalableFilter<TTag>(
        this IBloomFilterBuilder builder,
        string name,
        long initialCapacity,
        double errorRate,
        GrowthRate growthRate) where TTag : notnull {
        return builder.AddScalableFilter<TTag>(name, initialCapacity, errorRate, growthRate, 0.50);
    }

    /// <summary>
    /// Registers a Scalable Bloom Filter linked to a marker type tag with custom growth rate and saturation threshold.
    /// </summary>
    public static IBloomFilterBuilder AddScalableFilter<TTag>(
        this IBloomFilterBuilder builder,
        string name,
        long initialCapacity,
        double errorRate,
        GrowthRate growthRate,
        double saturationThreshold) where TTag : notnull {

        Preca.ThrowIfNullOrWhiteSpace(name);
        Preca.ThrowIfNegativeOrZero(initialCapacity);
        Preca.ThrowIfNotBetweenExclusive(errorRate, BloomFilterConfiguration.MinimumErrorRate, BloomFilterConfiguration.MaximumErrorRate);
        Preca.ThrowIfNotBetweenExclusive(saturationThreshold, 0.0, 1.0);

        FilterDefinition definition = new() {
            ExpectedItems = initialCapacity,
            ErrorRate = errorRate,
            Type = BloomFilterType.Scalable,
            GrowthRate = growthRate.Value,
            SaturationThreshold = saturationThreshold
        };

        return builder.RegisterFilterDefinition<TTag>(name, definition);
    }

    /// <summary>
    /// Registers a Scalable Bloom Filter using default double growth and 50% saturation.
    /// </summary>
    public static IBloomFilterBuilder AddScalableFilter(
        this IBloomFilterBuilder builder,
        string name,
        long initialCapacity,
        double errorRate) {
        return builder.AddScalableFilter(name, initialCapacity, errorRate, GrowthRate.Double, 0.50);
    }

    /// <summary>
    /// Registers a Scalable Bloom Filter with custom growth rate.
    /// </summary>
    public static IBloomFilterBuilder AddScalableFilter(
        this IBloomFilterBuilder builder,
        string name,
        long initialCapacity,
        double errorRate,
        GrowthRate growthRate) {
        return builder.AddScalableFilter(name, initialCapacity, errorRate, growthRate, 0.50);
    }

    /// <summary>
    /// Registers a Scalable Bloom Filter with custom growth rate and saturation threshold.
    /// </summary>
    public static IBloomFilterBuilder AddScalableFilter(
        this IBloomFilterBuilder builder,
        string name,
        long initialCapacity,
        double errorRate,
        GrowthRate growthRate,
        double saturationThreshold) {

        Preca.ThrowIfNullOrWhiteSpace(name);
        Preca.ThrowIfNegativeOrZero(initialCapacity);
        Preca.ThrowIfNotBetweenExclusive(errorRate, BloomFilterConfiguration.MinimumErrorRate, BloomFilterConfiguration.MaximumErrorRate);
        Preca.ThrowIfNotBetweenExclusive(saturationThreshold, 0.0, 1.0);

        FilterDefinition definition = new() {
            ExpectedItems = initialCapacity,
            ErrorRate = errorRate,
            Type = BloomFilterType.Scalable,
            GrowthRate = growthRate.Value,
            SaturationThreshold = saturationThreshold
        };

        return builder.RegisterFilterDefinition(name, definition);
    }

    #endregion

    #region AppSettings Mapping & Storage

    /// <summary>
    /// Maps a named filter configured in appsettings.json to a strongly-typed marker tag.
    /// </summary>
    public static IBloomFilterBuilder MapFilter<TTag>(this IBloomFilterBuilder builder, string filterName)
        where TTag : notnull {

        builder.RegisterFilter(filterName);

        builder.Services.TryAddSingleton<IBloomFilter<TTag>>(sp => {
            IBloomFilter innerFilter = sp.GetRequiredKeyedService<IBloomFilter>(filterName);
            return new TypedBloomFilterWrapper<TTag>(innerFilter);
        });

        return builder;
    }

    /// <summary>
    /// Configures the Bloom Filter engine to persist data to the local file system using default options.
    /// </summary>
    /// <param name="builder">The Bloom Filter builder.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public static IBloomFilterBuilder UseFileSystemStorage(this IBloomFilterBuilder builder) {
        return builder.UseFileSystemStorage(_ => { });
    }

    /// <summary>
    /// Configures the Bloom Filter engine to persist data to the local file system with the specified storage directory.
    /// </summary>
    /// <param name="builder">The Bloom Filter builder.</param>
    /// <param name="path">The base directory path for file persistence.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public static IBloomFilterBuilder UseFileSystemStorage(
        this IBloomFilterBuilder builder,
        string path) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNullOrWhiteSpace(path);

        return builder.UseFileSystemStorage(options => options.Path = path);
    }

    /// <summary>
    /// Configures the Bloom Filter engine to persist data to the local file system using the specified configuration action.
    /// </summary>
    /// <param name="builder">The Bloom Filter builder.</param>
    /// <param name="configure">The action used to configure <see cref="FileSystemStorageOptions"/>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public static IBloomFilterBuilder UseFileSystemStorage(
        this IBloomFilterBuilder builder,
        Action<FileSystemStorageOptions> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);

        builder.Services.Configure(configure);
        builder.Services.RemoveAll<IBloomFilterStorage>();
        builder.Services.AddSingleton<IBloomFilterStorage, FileSystemBloomFilterStorage>();
        return builder;
    }

    /// <summary>
    /// Configures the Bloom Filter engine to use a custom persistence storage provider.
    /// </summary>
    /// <typeparam name="TStorage">The concrete storage provider type.</typeparam>
    /// <param name="builder">The Bloom Filter builder.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public static IBloomFilterBuilder UseStorage<TStorage>(this IBloomFilterBuilder builder)
        where TStorage : class, IBloomFilterStorage {
        Preca.ThrowIfNull(builder);

        builder.Services.RemoveAll<IBloomFilterStorage>();
        builder.Services.AddSingleton<IBloomFilterStorage, TStorage>();
        return builder;
    }

    /// <summary>
    /// Registers a custom persistent storage provider.
    /// </summary>
    public static IBloomFilterBuilder AddStorage<TStorage>(this IBloomFilterBuilder builder)
        where TStorage : class, IBloomFilterStorage {
        return builder.UseStorage<TStorage>();
    }

    /// <summary>
    /// Configures global Bloom Filter options using the specified configuration delegate.
    /// </summary>
    /// <param name="builder">The Bloom Filter builder.</param>
    /// <param name="configure">The action used to configure <see cref="BloomFilterOptions"/>.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    public static IBloomFilterBuilder Configure(
        this IBloomFilterBuilder builder,
        Action<BloomFilterOptions> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);

        builder.Services.Configure(configure);
        return builder;
    }

    #endregion

    #region Internal Registration Helpers

    private static IBloomFilterBuilder RegisterFilterDefinition<TTag>(
        this IBloomFilterBuilder builder,
        string name,
        FilterDefinition definition) where TTag : notnull {

        builder.RegisterFilterDefinition(name, definition);

        builder.Services.TryAddSingleton<IBloomFilter<TTag>>(sp => {
            IBloomFilter innerFilter = sp.GetRequiredKeyedService<IBloomFilter>(name);
            return new TypedBloomFilterWrapper<TTag>(innerFilter);
        });

        return builder;
    }

    private static IBloomFilterBuilder RegisterFilterDefinition(
        this IBloomFilterBuilder builder,
        string name,
        FilterDefinition definition) {

        builder.Services.Configure<BloomFilterOptions>(options => {
            options.Filters[name] = definition;
        });

        return builder.RegisterFilter(name);
    }

    private static IBloomFilterBuilder RegisterFilter(this IBloomFilterBuilder builder, string name) {
        builder.Services.TryAddKeyedSingleton<IBloomFilter>(name, (sp, key) => {
            BloomFilterFactory factory = sp.GetRequiredService<BloomFilterFactory>();
            IBloomFilterRegistry registry = sp.GetRequiredService<IBloomFilterRegistry>();
            ILoggerFactory loggerFactory = sp.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;
            return new LazyBloomFilterProxy(key?.ToString() ?? string.Empty, factory, registry, loggerFactory);
        });

        builder.Services.TryAddKeyedSingleton<IPersistentBloomFilter>(name, (sp, key) =>
            (IPersistentBloomFilter)sp.GetRequiredKeyedService<IBloomFilter>(key));

        return builder;
    }

    #endregion
}