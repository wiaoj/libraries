using Wiaoj.Primitives.Hashing;

namespace Wiaoj.Primitives.Tests.Unit.Hashing;

public sealed class Crc32HashTests {
    [Fact]
    public void Compute_StandardCheckValue_IsIeeeCrc32() {
        // IEEE 802.3 CRC-32 of "123456789" is the standard check value 0xCBF43926.
        Assert.Equal(0xCBF43926u, Crc32Hash.Compute("123456789"u8).Value);
    }
}
