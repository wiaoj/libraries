using System.Buffers.Binary;

namespace Wiaoj.Primitives.Tests.Unit;

public sealed class BinaryWritingTests {
    private const byte Sentinel = 0xA5;

    [Theory]
    [InlineData(-62135596800000L, "FFFFC77CEDD32800")]
    [InlineData(-1L, "FFFFFFFFFFFFFFFF")]
    [InlineData(0L, "0000000000000000")]
    [InlineData(1L, "0000000000000001")]
    [InlineData(1700000000123L, "0000018BCFE5687B")]
    [InlineData(253402300799999L, "0000E677D21FDBFF")]
    public void UnixTimestampWritesSignedBigEndianMilliseconds(long milliseconds, string expected) {
        UnixTimestamp timestamp = UnixTimestamp.FromMilliseconds(milliseconds);
        Span<byte> buffer = stackalloc byte[10];
        buffer.Fill(Sentinel);

        Assert.True(timestamp.TryWriteBytes(buffer[1..]));
        Assert.Equal(expected, Convert.ToHexString(buffer.Slice(1, sizeof(long))));
        Assert.Equal(milliseconds, BinaryPrimitives.ReadInt64BigEndian(buffer[1..]));
        Assert.Equal(Sentinel, buffer[0]);
        Assert.Equal(Sentinel, buffer[^1]);
    }

    [Theory]
    [InlineData(0.0, "0000000000000000")]
    [InlineData(double.Epsilon, "0000000000000001")]
    [InlineData(0.1, "3FB999999999999A")]
    [InlineData(0.25, "3FD0000000000000")]
    [InlineData(0.5, "3FE0000000000000")]
    [InlineData(1.0, "3FF0000000000000")]
    public void PercentageWritesBigEndianBinary64Fraction(double fraction, string expected) {
        Percentage percentage = Percentage.FromDouble(fraction);
        Span<byte> buffer = stackalloc byte[10];
        buffer.Fill(Sentinel);

        Assert.True(percentage.TryWriteBytes(buffer[1..]));
        Assert.Equal(expected, Convert.ToHexString(buffer.Slice(1, sizeof(double))));
        Assert.Equal(fraction, BinaryPrimitives.ReadDoubleBigEndian(buffer[1..]));
        Assert.Equal(Sentinel, buffer[0]);
        Assert.Equal(Sentinel, buffer[^1]);
    }

    [Fact]
    public void PercentageSignedZeroHasOneEncodingWithoutChangingItsStoredValue() {
        Percentage negativeZero = Percentage.FromDouble(BitConverter.Int64BitsToDouble(long.MinValue));
        Span<byte> buffer = stackalloc byte[sizeof(double)];
        buffer.Fill(Sentinel);

        Assert.Equal(Percentage.Zero, negativeZero);
        Assert.True(negativeZero.TryWriteBytes(buffer));
        Assert.Equal("0000000000000000", Convert.ToHexString(buffer));
        Assert.Equal(long.MinValue, BitConverter.DoubleToInt64Bits(negativeZero.Value));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    public void PercentageStillRejectsNonfiniteOrOutOfRangeCandidates(double fraction) {
        Assert.Throws<ArgumentOutOfRangeException>(() => Percentage.FromDouble(fraction));
    }

    [Fact]
    public void ShortDestinationsRemainEntirelyUntouchedAndExactDestinationsSucceed() {
        Span<byte> buffer = stackalloc byte[10];
        buffer.Fill(Sentinel);

        for(int length = 0; length < sizeof(long); length++) {
            Assert.False(UnixTimestamp.MinValue.TryWriteBytes(buffer.Slice(1, length)));
            Assert.False(Percentage.Full.TryWriteBytes(buffer.Slice(1, length)));
            for(int i = 0; i < buffer.Length; i++) {
                Assert.Equal(Sentinel, buffer[i]);
            }
        }

        Assert.True(default(UnixTimestamp).TryWriteBytes(buffer.Slice(1, sizeof(long))));
        Assert.Equal("0000000000000000", Convert.ToHexString(buffer.Slice(1, sizeof(long))));
        Assert.True(default(Percentage).TryWriteBytes(buffer.Slice(1, sizeof(double))));
        Assert.Equal("0000000000000000", Convert.ToHexString(buffer.Slice(1, sizeof(double))));
        Assert.Equal(Sentinel, buffer[0]);
        Assert.Equal(Sentinel, buffer[^1]);
    }
}
