using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Wiaoj.Pagination;
using Wiaoj.Pagination.Signing;

namespace Wiaoj.Querying.Pagination.EntityFrameworkCore.Tests.Integration;

[Trait("Category", "Integration")]
[Trait("Provider", "PostgreSQL")]
public sealed class PostgreSqlCursorTests {
    private const string ConnectionVariable = "WIAOJ_QUERYING_TEST_POSTGRES";
    public static bool IsConfigured => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable));

    [Theory(Skip = "Set WIAOJ_QUERYING_TEST_POSTGRES to a dedicated PostgreSQL test database.", SkipUnless = nameof(IsConfigured))]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Descending_and_ascending_cursor_pages_cover_nulls_and_ties(bool descending, bool signed) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using NpgsqlConnection connection = new(Environment.GetEnvironmentVariable(ConnectionVariable)!);
        await connection.OpenAsync(ct);
        ReadRecorder recorder = new();
        await using CursorDb db = new(new DbContextOptionsBuilder<CursorDb>().UseNpgsql(connection).AddInterceptors(recorder).Options);
        // A temp table is scoped to this one connection. No shared tables are created or deleted.
        await db.Database.ExecuteSqlRawAsync("""CREATE TEMP TABLE "cursor_probe" ("Id" integer PRIMARY KEY, "Label" text NULL)""", ct);
        db.Rows.AddRange(new(4, "beta"), new(8, null), new(6, "omega"), new(1, ""), new(7, null),
            new(2, "alpha"), new(3, "alpha"), new(5, "beta"));
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        CursorSchema schema = new();
        KeysetCursorSigning signing = new("test.postgres.cursor", new KeysetCursorSigningKey("k1", new byte[32]));
        QueryRequest query = descending ? QueryRequest.CreateBuilder().OrderByDescending(nameof(Row.Label)).Build()
            : QueryRequest.CreateBuilder().OrderBy(nameof(Row.Label)).Build();
        int[] expected = descending ? [6, 5, 4, 3, 2, 1, 8, 7] : [1, 2, 3, 4, 5, 6, 7, 8];
        int[][] pages = expected.Chunk(2).ToArray();
        CursorResult<CursorRow> page = CursorResult<CursorRow>.Empty;
        CursorToken cursor = CursorToken.Empty;
        for(int i = 0; i < pages.Length; i++) {
            page = await FetchAsync(cursor, CursorDirection.Forward);
            Assert.Equal(pages[i], Ids(page));
            Assert.Equal(i + 1 < pages.Length, page.Metadata.HasNext);
            Assert.Equal(i > 0, page.Metadata.HasPrevious);
            cursor = RoundTrip(page.Metadata.EndCursor);
        }

        cursor = RoundTrip(page.Metadata.StartCursor);
        for(int i = pages.Length - 2; i >= 0; i--) {
            page = await FetchAsync(cursor, CursorDirection.Backward);
            Assert.Equal(pages[i], Ids(page));
            Assert.True(page.Metadata.HasNext);
            Assert.Equal(i > 0, page.Metadata.HasPrevious);
            cursor = RoundTrip(page.Metadata.StartCursor);
        }

        async Task<CursorResult<CursorRow>> FetchAsync(CursorToken token, CursorDirection direction) {
            recorder.Reads.Clear();
            CursorRequest request = new(token, 2, direction);
            CursorResult<CursorRow> result = signed
                ? await db.Rows.AsNoTracking().ToCursorResultAsync(query, schema, request, signing, ct)
                : await db.Rows.AsNoTracking().ToCursorResultAsync(query, schema, request, ct);
            var command = Assert.Single(recorder.Reads);
            Assert.Contains("ORDER BY", command.Sql, StringComparison.Ordinal);
            Assert.Contains("LIMIT", command.Sql, StringComparison.Ordinal);
            Assert.DoesNotContain("OFFSET", command.Sql, StringComparison.Ordinal);
            if(!token.IsEmpty) {
                Assert.Contains("WHERE", command.Sql, StringComparison.Ordinal);
                // Includes a boundary value as well as the take limit; the cursor isn't interpolated in SQL.
                Assert.True(command.ParameterCount > 1);
            }
            return result;
        }
    }

    private static int[] Ids(CursorResult<CursorRow> page) =>
        page.Items.AsSpan().ToArray().Select(x => x.Id).ToArray();

    private static CursorToken RoundTrip(CursorToken cursor) {
        Assert.False(cursor.IsEmpty);
        return CursorToken.Parse(cursor.Value);
    }

    public sealed record Row(int Id, string? Label);
    public sealed record CursorRow(int Id, string? Label);

    private sealed class CursorDb(DbContextOptions<CursorDb> options) : DbContext(options) {
        public DbSet<Row> Rows => Set<Row>();

        protected override void OnModelCreating(ModelBuilder model) {
            model.Entity<Row>().ToTable("cursor_probe").Property(x => x.Id).ValueGeneratedNever();
        }
    }

    private sealed class CursorSchema : QuerySchema<Row, CursorRow> {
        public CursorSchema() {
            Project(x => new CursorRow(x.Id, x.Label));
            Property(x => x.Label).AsCursor();
            TieBreaker(x => x.Id);
        }
    }

    private sealed class ReadRecorder : DbCommandInterceptor {
        public List<(string Sql, int ParameterCount)> Reads { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) {
            this.Reads.Add((command.CommandText, command.Parameters.Count));
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
