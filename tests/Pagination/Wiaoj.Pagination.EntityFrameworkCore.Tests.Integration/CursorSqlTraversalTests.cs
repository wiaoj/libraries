using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Wiaoj.Pagination.EntityFrameworkCore.Tests.Integration;

[Trait("Category", "Integration")]
[Trait("Subsystem", "EntityFrameworkCore")]
public sealed class CursorSqlTraversalTests {
    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 3)]
    [InlineData(true, 1)]
    [InlineData(true, 3)]
    public async Task Cursor_round_trips_keep_tied_rows_in_order_using_a_bounded_SQL_seek(bool descendingCategory, int limit) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync(ct);

        ReaderRecorder recorder = new();
        await using TestDbContext db = new(new DbContextOptionsBuilder<TestDbContext>()
            .UseSqlite(connection).AddInterceptors(recorder).Options);
        await db.Database.EnsureCreatedAsync(ct);

        // Uneven groups, with more equal keys than a page can hold. Seed out of both desired orders.
        db.SmallKeyItems.AddRange(
            new() { Id = 42, CategoryId = 20 }, new() { Id = 81, CategoryId = 30 },
            new() { Id = 15, CategoryId = 10 }, new() { Id = 73, CategoryId = 20 },
            new() { Id = 96, CategoryId = 20 }, new() { Id = 20, CategoryId = 10 },
            new() { Id = 35, CategoryId = 30 }, new() { Id = 59, CategoryId = 20 });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        IQueryable<SmallKeyItem> rows = db.SmallKeyItems.AsNoTracking();
        IOrderedQueryable<SmallKeyItem> ordered = descendingCategory
            ? rows.OrderByDescending(x => x.CategoryId).ThenBy(x => x.Id)
            : rows.OrderBy(x => x.CategoryId).ThenByDescending(x => x.Id);
        long[] expected = descendingCategory
            ? [35, 81, 42, 59, 73, 96, 15, 20]
            : [20, 15, 96, 73, 59, 42, 81, 35];
        long[][] expectedPages = expected.Chunk(limit).ToArray();
        CursorToken cursor = CursorToken.Empty;
        CursorResult<SmallKeyItem> page = CursorResult<SmallKeyItem>.Empty;

        for(int index = 0; index < expectedPages.Length; index++) {
            page = await FetchAsync(cursor, CursorDirection.Forward);
            Assert.Equal(expectedPages[index], ReadIds(page));
            Assert.Equal(index > 0, page.Metadata.HasPrevious);
            Assert.Equal(index + 1 < expectedPages.Length, page.Metadata.HasNext);
            cursor = RoundTrip(page.Metadata.EndCursor);
        }

        cursor = RoundTrip(page.Metadata.StartCursor);
        for(int index = expectedPages.Length - 2; index >= 0; index--) {
            page = await FetchAsync(cursor, CursorDirection.Backward);
            Assert.Equal(expectedPages[index], ReadIds(page));
            Assert.Equal(index > 0, page.Metadata.HasPrevious);
            Assert.True(page.Metadata.HasNext);
            cursor = RoundTrip(page.Metadata.StartCursor);
        }

        async Task<CursorResult<SmallKeyItem>> FetchAsync(CursorToken token, CursorDirection direction) {
            recorder.Reads.Clear();
            CursorResult<SmallKeyItem> result = await ordered
                .ToCursorResultAsync(new CursorRequest(token, limit, direction), x => x.CategoryId, ct);
            (string sql, object?[] parameters) = Assert.Single(recorder.Reads);
            Assert.Contains("ORDER BY", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("OFFSET", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(parameters, value => value is int count && count == limit + 1);
            if(!token.IsEmpty) {
                Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(" OR ", sql, StringComparison.OrdinalIgnoreCase);
            }
            return result;
        }
    }

    private static long[] ReadIds(CursorResult<SmallKeyItem> page) =>
        page.Items.AsSpan().ToArray().Select(x => x.Id).ToArray();

    private static CursorToken RoundTrip(CursorToken token) {
        Assert.False(token.IsEmpty);
        return CursorToken.Parse(token.Value);
    }

    private sealed class ReaderRecorder : DbCommandInterceptor {
        public List<(string Sql, object?[] Parameters)> Reads { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default) {
            this.Reads.Add((command.CommandText, command.Parameters.Cast<DbParameter>().Select(p => p.Value).ToArray()));
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
