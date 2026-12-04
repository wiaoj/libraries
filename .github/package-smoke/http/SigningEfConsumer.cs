using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Pagination;
using Wiaoj.Pagination.Signing;
using Wiaoj.Querying;
using Wiaoj.Security;

var configuration = new ConfigurationManager();
configuration["CursorSigning:Catalog:Purpose"] = "catalog.v1";
var services = new ServiceCollection();
services.AddSingleton<ISubkeyDeriver<SmokeKeyContext>>(static _ => new SmokeKeyDeriver());
services.AddPagination(pagination => pagination.AddKeysetCursorSigning<SmokeCursorProfile, SmokeKeyContext>(
    configuration.GetSection("CursorSigning:Catalog")));
using var serviceProvider = services.BuildServiceProvider();
KeysetCursorSigning signing = serviceProvider.GetRequiredService<IKeysetCursorSigning<SmokeCursorProfile>>().Policy;

await using var connection = new SqliteConnection("Data Source=:memory:");
await connection.OpenAsync();
await using var db = new SmokeDb(new DbContextOptionsBuilder<SmokeDb>().UseSqlite(connection).Options);
await db.Database.EnsureCreatedAsync();
db.Assets.AddRange(new Asset { Id = 3 }, new Asset { Id = 1 }, new Asset { Id = 2 });
await db.SaveChangesAsync();

var query = QueryRequest.Parse("");
var schema = new SmokeSchema();
var first = await db.Assets.ToCursorResultAsync(query, schema,
    new CursorRequest(CursorToken.Empty, 1, CursorDirection.Forward), signing, CancellationToken.None);
CursorToken cursor = first.Metadata.EndCursor;
byte[] wire = new byte[cursor.GetDecodedLength()];
if (!first.Metadata.HasNext || !cursor.TryDecode(wire, out int written) || written < 4
    || wire[0] != 0x53 || wire[1] != 1 || !signing.TryVerify(cursor, out byte[] payload) || payload.Length == 0)
    throw new InvalidOperationException("The EF adapter did not issue a verified v1 cursor.");
var second = await db.Assets.ToCursorResultAsync(query, schema,
    new CursorRequest(cursor, 1, CursorDirection.Forward), signing, CancellationToken.None);
if (first.Items.AsSpan()[0].Id != 1 || second.Items.AsSpan()[0].Id != 2)
    throw new InvalidOperationException("The EF adapter did not traverse the SQLite result in order.");

Console.WriteLine("EF adapter local NuGet consumer verified typed signing and v1 cursor traversal on SQLite.");

internal sealed class SmokeKeyContext : ISecretContext { }
internal sealed class SmokeCursorProfile { }
internal sealed class SmokeKeyDeriver : ISubkeyDeriver<SmokeKeyContext>
{
    public KeyVersion CurrentKeyVersion => KeyVersion.Of(1);
    public IReadOnlyCollection<KeyVersion> KeyVersions => [this.CurrentKeyVersion];

    // Deterministic smoke fixture only; applications use their registered Security deriver.
    public void DeriveSubkey(KeyVersion version, ReadOnlySpan<byte> purpose, Span<byte> destination)
    {
        if (!version.Equals(this.CurrentKeyVersion))
            throw new KeyNotFoundException();
        destination.Fill(17);
    }
}
internal sealed record AssetSummary(long Id);
internal sealed class Asset { public long Id { get; set; } }
internal sealed class SmokeSchema : QuerySchema<Asset, AssetSummary>
{
    public SmokeSchema()
    {
        Project(a => new AssetSummary(a.Id));
        TieBreaker(a => a.Id);
    }
}
internal sealed class SmokeDb(DbContextOptions<SmokeDb> options) : DbContext(options)
{
    public DbSet<Asset> Assets => Set<Asset>();
}
