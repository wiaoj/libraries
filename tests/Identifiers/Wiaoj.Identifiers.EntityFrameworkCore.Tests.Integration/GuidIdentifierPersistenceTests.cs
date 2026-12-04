using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Wiaoj.Identifiers.EntityFrameworkCore.Tests.Integration;

[Identifier("external", Kind = IdentifierKind.Guid)]
public readonly partial record struct ExternalRecordId;

[Identifier("versioned", Kind = IdentifierKind.GuidV7)]
public readonly partial record struct VersionedRecordId;

public sealed class GuidIdentifierPersistenceTests {
    [Fact]
    public async Task Should_Generate_And_RoundTrip_Provider_Guids_Without_An_Installed_Codec() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);

        var options = new DbContextOptionsBuilder<GuidContext>().UseSqlite(connection).Options;
        var external = ExternalRecordId.From(Guid.Parse("d9428888-122b-4e3e-8786-c53c4fb7e161"));
        VersionedRecordId generated;
        await using(var db = new GuidContext(options)) {
            await db.Database.EnsureCreatedAsync(ct);
            var entity = new VersionedRecord { ExternalId = external };
            db.Add(entity);
            await db.SaveChangesAsync(ct);
            generated = entity.Id;
            Assert.Equal(7, generated.ToGuid().Version);
            Assert.Equal(external, entity.ExternalId);
            AssertGuidProvider<VersionedRecordId>(db, nameof(VersionedRecord.Id));
            AssertGuidProvider<ExternalRecordId>(db, nameof(VersionedRecord.ExternalId));
        }

        await using(var db = new GuidContext(options)) {
            var loaded = await db.Set<VersionedRecord>().SingleAsync(record => record.Id == generated, ct);
            Assert.Equal(external, loaded.ExternalId);
            Assert.Equal(generated, await db.Set<VersionedRecord>()
                .Where(record => record.ExternalId == external)
                .Select(record => record.Id).SingleAsync(ct));
        }
    }

    [Fact]
    public void Assembly_Scan_Should_Configure_Both_Guid_Kinds() {
        var options = new DbContextOptionsBuilder<ScanningContext>().UseSqlite("Data Source=:memory:").Options;
        using var db = new ScanningContext(options);
        AssertGuidProvider<VersionedRecordId>(db, nameof(VersionedRecord.Id));
        AssertGuidProvider<ExternalRecordId>(db, nameof(VersionedRecord.ExternalId));
    }

    private static void AssertGuidProvider<TId>(DbContext db, string propertyName) where TId : struct, IGuidIdentifier<TId> {
        ValueConverter? converter = db.Model.FindEntityType(typeof(VersionedRecord))!
            .FindProperty(propertyName)!.GetValueConverter();
        var typed = Assert.IsType<GuidIdentifierValueConverter<TId>>(converter);
        Assert.Equal(typeof(Guid), typed.ProviderClrType);
    }

    private sealed class GuidContext(DbContextOptions<GuidContext> options) : DbContext(options) {
        protected override void ConfigureConventions(ModelConfigurationBuilder builder) {
            builder.AddGuidIdentifier<VersionedRecordId>().AddGuidIdentifier<ExternalRecordId>();
        }

        protected override void OnModelCreating(ModelBuilder builder) => builder.Entity<VersionedRecord>();
    }

    private sealed class ScanningContext(DbContextOptions<ScanningContext> options) : DbContext(options) {
        protected override void ConfigureConventions(ModelConfigurationBuilder builder) {
            builder.AddIdentifiersFromAssemblies(typeof(VersionedRecordId).Assembly);
        }

        protected override void OnModelCreating(ModelBuilder builder) => builder.Entity<VersionedRecord>();
    }

    private sealed class VersionedRecord {
        public VersionedRecordId Id { get; set; }
        public ExternalRecordId ExternalId { get; set; }
    }
}
