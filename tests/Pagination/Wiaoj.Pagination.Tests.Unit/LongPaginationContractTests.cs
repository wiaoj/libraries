using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace Wiaoj.Pagination.Tests.Unit;

public sealed class LongPaginationContractTests {
    [Theory]
    [InlineData(2147483648L, 1, 2147483647L)]
    [InlineData(2147483649L, 100, 214748364800L)]
    [InlineData(long.MaxValue, 1, long.MaxValue - 1)]
    [InlineData(92233720368547759L, 100, 9223372036854775800L)]
    public void Offsets_are_exact_Int64_values(long page, int size, long expected) {
        var request = new PageRequest(page, size);
        Assert.Equal(expected, request.CalculateOffset()); Assert.Equal(expected, request.CalculateSkip());
        Assert.True(request.TryCalculateOffset(out long offset)); Assert.Equal(expected, offset);
        var (actualPage, actualSize) = request; Assert.Equal(page, actualPage); Assert.Equal(size, actualSize);
    }
    [Fact]
    public void Int64_overflow_is_reported_without_saturation_and_default_offset_is_zero() {
        var request = new PageRequest(long.MaxValue, 2);
        Assert.False(request.TryCalculateOffset(out long offset)); Assert.Equal(0, offset);
        Assert.Throws<OverflowException>(() => request.CalculateOffset()); Assert.Throws<OverflowException>(() => request.CalculateSkip());
        Assert.Equal(0, default(PageRequest).CalculateOffset()); Assert.True(default(PageRequest).TryCalculateOffset(out offset));
        Assert.Equal(new PageRequest(2147483648L, PageRequest.DefaultSize), PageRequest.ForPage(2147483648L));
    }
    [Theory]
    [InlineData("2147483648:100", 2147483648L, 100)]
    [InlineData("9223372036854775807:1", long.MaxValue, 1)]
    [InlineData("9223372036854775807", long.MaxValue, 20)]
    [InlineData("-9223372036854775808:0", 1L, 20)]
    [InlineData("2147483648,200", 2147483648L, 100)]
    public void Character_and_utf8_parsers_preserve_long_pages_and_int_sizes(string input, long page, int size) {
        Assert.True(PageRequest.TryParse(input, out var chars)); Assert.Equal(page, chars.Page); Assert.Equal(size, chars.Size);
        Assert.True(PageRequest.TryParse(Encoding.UTF8.GetBytes(input), out var bytes)); Assert.Equal(chars, bytes);
        Span<char> output = stackalloc char[64]; Assert.True(chars.TryFormat(output, out int written));
        Assert.Equal(chars, PageRequest.Parse(output[..written]));
        Span<byte> utf8 = stackalloc byte[64]; Assert.True(chars.TryFormat(utf8, out written)); Assert.Equal(chars, PageRequest.Parse(utf8[..written]));
    }
    [Theory]
    [InlineData("9223372036854775808:1")]
    [InlineData("-9223372036854775809:1")]
    [InlineData("1:2147483648")]
    [InlineData("1.5:20")]
    [InlineData("1:20:30")]
    public void Invalid_or_out_of_range_numbers_return_no_partial_request(string input) {
        Assert.False(PageRequest.TryParse(input, out var chars)); Assert.Equal(default, chars);
        Assert.False(PageRequest.TryParse(Encoding.UTF8.GetBytes(input), out var bytes)); Assert.Equal(default, bytes);
    }
    [Fact]
    public void Long_utf8_input_does_not_require_a_stack_buffer_proportional_to_input() {
        byte[] invalid = Enumerable.Repeat((byte)'9', 1_000_000).ToArray();
        Assert.False(PageRequest.TryParse(invalid, out _));
        Assert.False(PageRequest.TryParse(new byte[] { 0xff }, out _));
    }
    [Fact]
    public void Metadata_json_and_deconstruction_preserve_Int64_boundaries() {
        var metadata = new PageMetadata(long.MaxValue, long.MaxValue, 1);
        string json = JsonSerializer.Serialize(metadata);
        Assert.Contains("\"page\":9223372036854775807", json);
        Assert.Equal(metadata, JsonSerializer.Deserialize<PageMetadata>(json));
        var (count, page, size, pages) = metadata;
        Assert.Equal(long.MaxValue, count); Assert.Equal(long.MaxValue, page); Assert.Equal(1, size); Assert.Equal(long.MaxValue, pages);
        Assert.False(metadata.HasNext); Assert.True(metadata.HasPrevious);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PageMetadata>("{\"page\":9223372036854775808}"));
    }
    [Fact]
    public void Seeded_offset_math_matches_BigInteger_without_wrapping() {
        var random = new Random(28736);
        for(int i = 0; i < 10000; i++) {
            long page = random.NextInt64(1, long.MaxValue); int size = random.Next(1, 101);
            var expected = (new BigInteger(page) - 1) * size; var request = new PageRequest(page, size);
            Assert.Equal(expected <= long.MaxValue, request.TryCalculateOffset(out long offset));
            Assert.Equal(expected <= long.MaxValue ? (long)expected : 0, offset);
        }
    }
    [Fact]
    public void Long_parsing_and_offset_calculation_allocate_no_managed_memory() {
        byte[] input = "92233720368547758:100"u8.ToArray();
        for(int i = 0; i < 1000; i++) { PageRequest.TryParse(input, out var request); _ = request.CalculateOffset(); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i = 0; i < 1000; i++) { PageRequest.TryParse(input, out var request); _ = request.CalculateOffset(); }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.DoesNotContain(typeof(PageRequest).GetConstructors().SelectMany(c => c.GetParameters()), p => p.IsOptional);
    }
}
