using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql;
using NpgsqlTypes;
using Wiaoj.Pagination;
using Wiaoj.Pagination.Signing;

namespace Wiaoj.Querying.Pagination.EntityFrameworkCore.Tests.Integration;

[Trait("Category", "Integration")]
[Trait("Provider", "PostgreSQL")]
public sealed class PostgreSqlNullableCursorTests {
    private const string ConnectionVariable = "WIAOJ_QUERYING_TEST_POSTGRES";
    public static bool IsConfigured => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable));

    [Theory(Skip = "Set WIAOJ_QUERYING_TEST_POSTGRES to a dedicated PostgreSQL test database.", SkipUnless = nameof(IsConfigured))]
    // Cover each meaningful dimension while concentrating both directions on the mixed null boundary.
    [InlineData("lockedAt", false, false, "mixed", 2, "11,12,21,31,32,33")]
    [InlineData("lockedAt", true, false, "mixed", 2, "21,12,11,33,32,31")]
    [InlineData("resolvedAt", false, true, "mixed", 2, "12,21,11,31,32,33")]
    [InlineData("resolvedAt", true, true, "mixed", 2, "11,21,12,33,32,31")]
    [InlineData("lockedAt", false, true, "mixed", 1, "11,12,21,31,32,33")]
    [InlineData("resolvedAt", true, false, "mixed", 4, "11,21,12,33,32,31")]
    [InlineData("lockedAt", true, false, "all-null", 2, "33,32,31")]
    [InlineData("resolvedAt", false, true, "all-null", 1, "31,32,33")]
    [InlineData("lockedAt", false, false, "all-values", 2, "11,12,21")]
    [InlineData("resolvedAt", true, true, "all-values", 1, "11,21,12")]
    [InlineData("lockedAt", false, false, "empty", 2, "")]
    [InlineData("resolvedAt", true, true, "single-null", 2, "31")]
    [InlineData("isLocked", false, true, "mixed", 2, "12,21,11,31,32,33")]
    [InlineData("isLocked", true, false, "mixed", 2, "11,21,12,33,32,31")]
    [InlineData("moderationRank", false, false, "mixed", 2, "12,21,11,31,32,33")]
    [InlineData("moderationRank", true, true, "mixed", 2, "11,21,12,33,32,31")]
    [InlineData("default", false, true, "mixed", 2, "11,12,21,31,32,33")]
    [InlineData("lockedAt,-resolvedAt", false, false, "mixed", 2, "11,12,21,33,32,31")]
    [InlineData("tie-breaker-only", false, false, "mixed", 2, "11,12,21,31,32,33")]
    public async Task Thread_cursor_pages_cross_nulls_and_ties(
        string field, bool descending, bool signed, string dataset, int pageSize, string expectedIds) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string connectionString = Environment.GetEnvironmentVariable(ConnectionVariable)
            ?? throw new InvalidOperationException($"Missing {ConnectionVariable}.");
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync(ct);
        ReadRecorder recorder = new();
        await using CursorDb db = new(new DbContextOptionsBuilder<CursorDb>().UseNpgsql(connection).AddInterceptors(recorder).Options);
        // A temp table is scoped to this one connection. No shared tables are created or deleted.
        await db.Database.ExecuteSqlRawAsync("""CREATE TEMP TABLE "cursor_probe" ("Id" integer PRIMARY KEY, "LockedAt" timestamptz NULL, "ResolvedAt" timestamptz NULL, "IsLocked" boolean NULL, "ModerationRank" integer NULL)""", ct);
        DateTimeOffset early = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        DateTimeOffset late = early.AddHours(1);
        if(dataset is "mixed" or "all-values") {
            db.Rows.AddRange(
                new Row(12, early, early, false) { ModerationRank = new(-10) },
                new Row(21, late, early, false) { ModerationRank = new(-10) },
                new Row(11, early, late, true) { ModerationRank = new(20) });
        }
        if(dataset is "mixed" or "all-null" or "single-null") {
            db.Rows.Add(new(31, null, null, null));
        }
        if(dataset is "mixed" or "all-null") {
            db.Rows.AddRange(new(33, null, null, null), new(32, null, null, null));
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        bool tieBreakerOnly = field == "tie-breaker-only";
        CursorSchema schema = new(useDefaultSort: !tieBreakerOnly);
        KeysetCursorSigning signing = new("test.postgres.cursor", new KeysetCursorSigningKey("k1", new byte[32]));
        QueryRequest query = field is "default" or "tie-breaker-only"
            ? QueryRequest.CreateBuilder().Build()
            : new(Sort.Parse(descending ? "-" + field : field));
        int[][] pages = expectedIds.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => int.Parse(x, CultureInfo.InvariantCulture)).Chunk(pageSize).ToArray();
        if(pages.Length == 0) {
            CursorResult<CursorRow> empty = await FetchAsync(CursorToken.Empty, CursorDirection.Forward, null);
            Assert.Empty(Ids(empty));
            Assert.False(empty.Metadata.HasNext);
            Assert.False(empty.Metadata.HasPrevious);
            return;
        }
        CursorResult<CursorRow> page = CursorResult<CursorRow>.Empty;
        CursorToken cursor = CursorToken.Empty;
        DateTimeOffset? pivotTime = null;
        for(int i = 0; i < pages.Length; i++) {
            page = await FetchAsync(cursor, CursorDirection.Forward, pivotTime);
            Assert.Equal(pages[i], Ids(page));
            Assert.Equal(i + 1 < pages.Length, page.Metadata.HasNext);
            Assert.Equal(i > 0, page.Metadata.HasPrevious);
            cursor = RoundTrip(page.Metadata.EndCursor);
            pivotTime = Timestamp(page.Items.AsSpan()[^1]);
        }

        cursor = RoundTrip(page.Metadata.StartCursor);
        pivotTime = Timestamp(page.Items.AsSpan()[0]);
        for(int i = pages.Length - 2; i >= 0; i--) {
            page = await FetchAsync(cursor, CursorDirection.Backward, pivotTime);
            Assert.Equal(pages[i], Ids(page));
            Assert.True(page.Metadata.HasNext);
            Assert.Equal(i > 0, page.Metadata.HasPrevious);
            cursor = RoundTrip(page.Metadata.StartCursor);
            pivotTime = Timestamp(page.Items.AsSpan()[0]);
        }

        DateTimeOffset? Timestamp(CursorRow row) => field switch {
            "lockedAt" or "default" => row.LockedAt,
            "resolvedAt" => row.ResolvedAt,
            _ => null
        };

        async Task<CursorResult<CursorRow>> FetchAsync(
            CursorToken token, CursorDirection direction, DateTimeOffset? timestamp) {
            recorder.Reads.Clear();
            CursorRequest request = new(token, pageSize, direction);
            CursorResult<CursorRow> result = signed
                ? await db.Rows.AsNoTracking().ToCursorResultAsync(query, schema, request, signing, ct)
                : await db.Rows.AsNoTracking().ToCursorResultAsync(query, schema, request, ct);
            var command = Assert.Single(recorder.Reads);
            Assert.Contains("ORDER BY", command.Sql, StringComparison.Ordinal);
            if(tieBreakerOnly) {
                string order = command.Sql[command.Sql.IndexOf("ORDER BY", StringComparison.Ordinal)..];
                Assert.Matches(direction == CursorDirection.Backward
                    ? """^ORDER BY \w+\."Id" DESC\s+LIMIT """
                    : """^ORDER BY \w+\."Id"(?: ASC)?\s+LIMIT """, order);
                Assert.DoesNotContain("IS NULL", command.Sql, StringComparison.Ordinal);
            }
            else {
                Assert.Contains("IS NULL", command.Sql, StringComparison.Ordinal);
            }
            Assert.Contains("LIMIT", command.Sql, StringComparison.Ordinal);
            Assert.DoesNotContain("OFFSET", command.Sql, StringComparison.Ordinal);
            if(!token.IsEmpty) {
                Assert.Contains("WHERE", command.Sql, StringComparison.Ordinal);
                // Includes a boundary value as well as the take limit; the cursor isn't interpolated in SQL.
                Assert.True(command.ParameterCount > 1);
            }
            if(timestamp is { } expectedTimestamp) {
                Assert.Contains(expectedTimestamp, command.TimestampParameters);
            }
            else if(field != "lockedAt,-resolvedAt") {
                Assert.Empty(command.TimestampParameters);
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

    // Deliberately implements no equality or relational operators.
    public readonly struct ModerationRank(int value) : IComparable<ModerationRank> {
        public int Value { get; } = value;

        public int CompareTo(ModerationRank other) => this.Value.CompareTo(other.Value);

        public override bool Equals(object? obj) => obj is ModerationRank other && this.Value == other.Value;

        public override int GetHashCode() => this.Value;
    }

    public sealed record Row(int Id, DateTimeOffset? LockedAt, DateTimeOffset? ResolvedAt, bool? IsLocked) {
        public ModerationRank? ModerationRank { get; init; }
    }

    public sealed record CursorRow(int Id, DateTimeOffset? LockedAt, DateTimeOffset? ResolvedAt, bool? IsLocked, ModerationRank? ModerationRank);

    private sealed class CursorDb(DbContextOptions<CursorDb> options) : DbContext(options) {
        public DbSet<Row> Rows => Set<Row>();

        protected override void OnModelCreating(ModelBuilder model) {
            model.Entity<Row>().ToTable("cursor_probe").Property(x => x.Id).ValueGeneratedNever();
            model.Entity<Row>().Property(x => x.ModerationRank).HasConversion(
                new ValueConverter<ModerationRank, int>(rank => rank.Value, value => new ModerationRank(value)));
        }
    }

    private sealed class CursorSchema : QuerySchema<Row, CursorRow> {
        public CursorSchema(bool useDefaultSort) {
            Project(x => new CursorRow(x.Id, x.LockedAt, x.ResolvedAt, x.IsLocked, x.ModerationRank));
            Property(x => x.LockedAt).HasName("lockedAt").AllowSort().AsCursor();
            Property(x => x.ResolvedAt).HasName("resolvedAt").AllowSort().AsCursor();
            Property(x => x.IsLocked).HasName("isLocked").AllowSort().AsCursor();
            QueryKeyCodec<ModerationRank> rankCodec = new(
                rank => rank.Value.ToString(CultureInfo.InvariantCulture),
                text => new ModerationRank(int.Parse(text, CultureInfo.InvariantCulture)));
            Property(x => x.ModerationRank).HasName("moderationRank").AsCursor(rankCodec);
            if(useDefaultSort) {
                DefaultSort(x => x.LockedAt);
            }
            TieBreaker(x => x.Id);
        }
    }

    private sealed class ReadRecorder : DbCommandInterceptor {
        public List<(string Sql, int ParameterCount, DateTimeOffset[] TimestampParameters)> Reads { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) {
            DateTimeOffset[] timestamps = command.Parameters.OfType<NpgsqlParameter>()
                .Where(p => p.NpgsqlDbType == NpgsqlDbType.TimestampTz)
                .Select(p => p.Value).OfType<DateTimeOffset>().ToArray();
            this.Reads.Add((command.CommandText, command.Parameters.Count, timestamps));
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
