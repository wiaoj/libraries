using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IO;
using Wiaoj.BloomFilter.Engine;
using Wiaoj.BloomFilter.Seeding;
using Wiaoj.BloomFilter.Testing;
using Wiaoj.BloomFilter.Tests.Unit.Fakes;

namespace Wiaoj.BloomFilter.Tests.Unit.Engine;

public class BloomFilterFactoryTests {
    private sealed class TestAutoSeeder(FilterName filterName) : IAutoBloomFilterSeeder {
        private readonly TaskCompletionSource<IPersistentBloomFilter> _seeded =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public FilterName FilterName { get; } = filterName;
        public Task<IPersistentBloomFilter> Seeded => this._seeded.Task;

        public Task SeedAsync(IPersistentBloomFilter filter, CancellationToken cancellationToken) {
            try {
                filter.Add("seeded-item"u8);
                this._seeded.TrySetResult(filter);
                return Task.CompletedTask;
            } catch(Exception error) {
                this._seeded.TrySetException(error);
                throw;
            }
        }
    }

    private static BloomFilterFactory CreateFactory(
        BloomFilterOptions options,
        IBloomFilterStorage? storage = null,
        IEnumerable<IAutoBloomFilterSeeder>? seeders = null,
        IHostApplicationLifetime? hostLifetime = null) {

        return new BloomFilterFactory(
            new BloomFilterConfigurationFactory(),
            new FakeOptionsMonitor<BloomFilterOptions>(options),
            NullLoggerFactory.Instance,
            seeders ?? [],
            TimeProvider.System,
            new RecyclableMemoryStreamManager(),
            storage ?? new FakeBloomFilterStorage()
        );
    }

    public sealed class CreateMethod {
        [Fact]
        public async Task Should_CreateAndInitializeFilter_When_ConfigurationExists() {
            // Arrange
            BloomFilterOptions options = new();
            options.Filters["test-filter"] = new FilterDefinition { ExpectedItems = 1_000, ErrorRate = 0.01 };

            BloomFilterFactory factory = CreateFactory(options);

            // Act
            IPersistentBloomFilter filter = await factory.Create("test-filter", TestContext.Current.CancellationToken);

            // Assert
            Assert.NotNull(filter);
            Assert.Equal("test-filter", filter.Name);
        }

        [Fact]
        public async Task Should_ThrowInvalidOperationException_When_ConfigurationIsMissing() {
            // Arrange
            BloomFilterOptions options = new();
            BloomFilterFactory factory = CreateFactory(options);

            // Act & Assert
            await Assert.ThrowsAsync<InvalidOperationException>(() => factory.Create("non-existent-filter", TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task Should_ThrowValidationException_When_FilterConfigurationIsInvalid() {
            // Arrange
            BloomFilterOptions options = new();
            options.Filters["bad-filter"] = new FilterDefinition {
                ExpectedItems = 10_000,
                ErrorRate = 0.01,
                Type = BloomFilterType.Sharded,
                ShardCount = 3 // Invalid non-power of 2
            };
            BloomFilterFactory factory = CreateFactory(options);

            // Act & Assert: Factory must validate the definition before creating
            await Assert.ThrowsAnyAsync<ArgumentException>(() => factory.Create("bad-filter", TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task Should_TriggerAutoSeeder_When_DataIsCorruptOrEmpty() {
            // Arrange
            FilterName filterName = FilterName.Parse("corrupt-filter");
            BloomFilterOptions options = new();
            options.Filters[filterName.Value] = new FilterDefinition { ExpectedItems = 1_000, ErrorRate = 0.01 };
            options.Lifecycle.AutoReseed = true;

            TestAutoSeeder seeder = new(filterName);
            FakeBloomFilterStorage storage = new();

            // Seed a corrupted header into storage to force reload failure
            BloomFilterConfiguration config = new BloomFilterConfigurationFactory().Create(filterName, 1_000, 0.01);
            using MemoryStream corruptedStream = new([0xFF, 0xFF, 0xFF, 0xFF]);
            await storage.SaveAsync(filterName.Value, config, corruptedStream, TestContext.Current.CancellationToken);

            BloomFilterFactory factory = CreateFactory(options, storage: storage, seeders: [seeder]);

            // Act and assert against actual background seeding, not elapsed time.
            using var seedLifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            try {
                IPersistentBloomFilter filter = await factory.Create(filterName.Value, seedLifetime.Token);
                IPersistentBloomFilter seeded = await seeder.Seeded.WaitAsync(TimeSpan.FromSeconds(10), seedLifetime.Token);
                Assert.Same(filter, seeded);
            } catch {
                // Stop pending background work on failure; successful seeding can still finish its save.
                await seedLifetime.CancelAsync();
                throw;
            }
        }
    }
}