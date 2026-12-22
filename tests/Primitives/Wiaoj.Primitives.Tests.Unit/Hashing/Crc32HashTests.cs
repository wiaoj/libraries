using System.Text;
using Wiaoj.Primitives.Hashing;

namespace Wiaoj.Primitives.Tests.Unit.Hashing;

public sealed class Crc32HashTests {
    // Compared against the BCL IEEE implementation, so the ARM hardware path is
    // checked too wherever these tests run ("123456789" is the standard 0xCBF43926 vector).
    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("abc")]
    [InlineData("123456789")]
    [InlineData("The quick brown fox jumps over the lazy dog")]
    public void Compute_MatchesTheIeeeReferenceImplementation(string text) {
        byte[] data = Encoding.UTF8.GetBytes(text);

        Assert.Equal(System.IO.Hashing.Crc32.HashToUInt32(data), Crc32Hash.Compute(data).Value);
    }
}
