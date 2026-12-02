using Microsoft.EntityFrameworkCore;

namespace Wiaoj.Pagination.EntityFrameworkCore.Tests.Integration;

public sealed class LongOffsetTests {
    [Theory]
    [InlineData(2147483649L, 1)]
    [InlineData(2147483648L, 2)]
    [InlineData(long.MaxValue, 100)]
    public async Task Unsupported_provider_offsets_are_rejected_before_query_execution(long page, int size) {
        var source = Array.Empty<int>().AsQueryable();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => source.ToPagedResultAsync(new PageRequest(page, size), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => source.ToPagedResultAsync(page, size, TestContext.Current.CancellationToken));
    }
    [Fact]
    public async Task Largest_supported_provider_offset_preserves_its_long_page_metadata() {
        var (context, connection) = TestDbContext.CreateInMemoryContext();
        await using var database = context; await using var transport = connection;
        context.Items.Add(new TestItem { Id = 1, Name = "one", Price = 1, CreatedAt = DateTimeOffset.UnixEpoch });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var result = await context.Items.OrderBy(x => x.Id).ToPagedResultAsync(new PageRequest(2147483648L, 1), TestContext.Current.CancellationToken);
        Assert.Empty(result.Items); Assert.Equal(2147483648L, result.Metadata.Page); Assert.Equal(1, result.Metadata.TotalCount);
    }
}
