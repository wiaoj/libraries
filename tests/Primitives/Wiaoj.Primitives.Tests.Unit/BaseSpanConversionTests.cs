using System.Text;

namespace Wiaoj.Primitives.Tests.Unit;

public sealed class BaseSpanConversionTests {
    private delegate bool EncodeChars(ReadOnlySpan<byte> source, Span<char> destination, out int written);
    private delegate bool ConvertBytes(ReadOnlySpan<byte> source, Span<byte> destination, out int written);
    private delegate bool DecodeChars(ReadOnlySpan<char> source, Span<byte> destination, out int written);
    private delegate bool DecodeInstance(Span<byte> destination, out int written);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    [InlineData(64)]
    [InlineData(193)]
    [InlineData(769)]
    [InlineData(1024)]
    public void BothSpanSurfacesMatchOwnedValuesWithExactFitAndShortBuffers(int length) {
        byte[] padded = new byte[length + 2];
        new Random(282).NextBytes(padded);
        ReadOnlySpan<byte> input = padded.AsSpan(1, length);
        Base32String base32 = Base32String.FromBytes(input);
        Base62String base62 = Base62String.FromBytes(input);
        Base64String base64 = Base64String.FromBytes(input);
        Base64UrlString base64Url = Base64UrlString.FromBytes(input);

        HexString hex = HexString.FromBytes(input);
        HexString hexLower = HexString.FromBytesLower(input);

        Assert.Equal(Convert.ToHexString(input), hex.Value);
        Assert.Equal(Convert.ToHexStringLower(input), hexLower.Value);
        Exercise(input, hex.Value, input, HexString.GetEncodedLength, HexString.GetMaxDecodedLength,
            HexString.TryEncode, HexString.TryEncode, HexString.TryDecode, HexString.TryDecode, hex.TryDecode);
        Exercise(input, hexLower.Value, input, HexString.GetEncodedLength, HexString.GetMaxDecodedLength,
            HexString.TryEncodeLower, HexString.TryEncodeLower, HexString.TryDecode, HexString.TryDecode, hexLower.TryDecode);

        Assert.Equal(Convert.ToBase64String(input), base64.Value);
        Assert.Equal(base64.Value.TrimEnd('=').Replace('+', '-').Replace('/', '_'), base64Url.Value);
        Exercise(input, base32.Value, input, Base32String.GetEncodedLength, Base32String.GetMaxDecodedLength,
            Base32String.TryEncode, Base32String.TryEncode, Base32String.TryDecode, Base32String.TryDecode, base32.TryDecode);
        Exercise(input, base62.Value, base62.ToBytes(), Base62String.GetEncodedLength, Base62String.GetMaxDecodedLength,
            Base62String.TryEncode, Base62String.TryEncode, Base62String.TryDecode, Base62String.TryDecode, base62.TryDecode);
        Exercise(input, base64.Value, input, Base64String.GetEncodedLength, Base64String.GetMaxDecodedLength,
            Base64String.TryEncode, Base64String.TryEncode, Base64String.TryDecode, Base64String.TryDecode, base64.TryDecode);
        Exercise(input, base64Url.Value, input, Base64UrlString.GetEncodedLength, Base64UrlString.GetMaxDecodedLength,
            Base64UrlString.TryEncode, Base64UrlString.TryEncode, Base64UrlString.TryDecode, Base64UrlString.TryDecode, base64Url.TryDecode);
    }

    [Fact]
    public void Base62PreservesWidthOnEncodeButNotOnDecode() {
        Assert.Equal("", Base62String.FromBytes([]).Value);
        Assert.Equal("01", Base62String.FromBytes([1]).Value);
        Assert.Equal("001", Base62String.FromBytes([0, 1]).Value);

        Span<byte> output = stackalloc byte[1];
        Assert.True(Base62String.TryDecode("001", output, out int written));
        Assert.Equal(1, written);
        Assert.Equal(1, output[0]);
        Assert.True(Base62String.TryDecode("A", output, out _));
        Assert.Equal(10, output[0]);
        Assert.True(Base62String.TryDecode("a"u8, output, out _));
        Assert.Equal(36, output[0]);
    }

    [Theory]
    [InlineData(1, "00")]
    [InlineData(2, "000")]
    [InlineData(3, "00000")]
    public void Base62ZeroFillsEveryDigit(int length, string expected) {
        byte[] input = new byte[length];
        Base62String id = Base62String.FromBytes(input);
        Assert.Equal(expected, id.Value);
        Exercise(input, expected, [0], Base62String.GetEncodedLength, Base62String.GetMaxDecodedLength,
            Base62String.TryEncode, Base62String.TryEncode, Base62String.TryDecode, Base62String.TryDecode, id.TryDecode);
    }

    [Theory]
    [InlineData("MY======")]
    [InlineData("my")]
    [InlineData("my=")]
    public void Base32RetainsExistingCaseAndPaddingAcceptance(string text) {
        Span<byte> output = stackalloc byte[1];
        Assert.True(Base32String.TryDecode(text, output, out int written));
        Assert.Equal(1, written);
        Assert.Equal((byte)'f', output[0]);
        Assert.True(Base32String.TryDecode(Encoding.UTF8.GetBytes(text), output, out written));
        Assert.Equal(1, written);
        Assert.Equal((byte)'f', output[0]);
    }

    [Fact]
    public void HexAcceptsMixedCaseWithoutNormalizingParsedText() {
        const string text = "aB00fF";
        byte[] expected = [0xAB, 0, 0xFF];
        byte[] destination = new byte[expected.Length];

        Assert.Equal(text, HexString.Parse(text).Value);
        Assert.True(HexString.TryDecode(text, destination, out int written));
        Assert.Equal(expected.Length, written);
        Assert.Equal(expected, destination);
        Assert.True(HexString.TryDecode("aB00fF"u8, destination, out written));
        Assert.Equal(expected.Length, written);
        Assert.Equal(expected, destination);
    }

    [Fact]
    public void MalformedInputsNeverReportPartialValues() {
        AssertInvalid("aBb", HexString.TryDecode, HexString.TryDecode);
        AssertInvalid("aBé0", HexString.TryDecode, HexString.TryDecode);
        AssertInvalid("0xab", HexString.TryDecode, HexString.TryDecode);
        AssertInvalid("aB 0", HexString.TryDecode, HexString.TryDecode);
        AssertInvalid("MY======Z", Base32String.TryDecode, Base32String.TryDecode);
        AssertInvalid("MY==é", Base32String.TryDecode, Base32String.TryDecode);
        AssertInvalid("000000!0", Base62String.TryDecode, Base62String.TryDecode);
        AssertInvalid("Zm9v$w==", Base64String.TryDecode, Base64String.TryDecode);
        AssertInvalid("Zm9v$w", Base64UrlString.TryDecode, Base64UrlString.TryDecode);
        AssertInvalid("Zm9vÉw", Base64UrlString.TryDecode, Base64UrlString.TryDecode);
    }

    private static void AssertInvalid(string text, DecodeChars chars, ConvertBytes utf8) {
        byte[] output = new byte[64];
        Assert.False(chars(text, output, out int written));
        Assert.Equal(0, written);
        Assert.False(utf8(Encoding.UTF8.GetBytes(text), output, out written));
        Assert.Equal(0, written);
    }

    private static void Exercise(ReadOnlySpan<byte> bytes, string expected, ReadOnlySpan<byte> raw,
        Func<int, int> encodedLength, Func<int, int> maxDecodedLength, EncodeChars writeChars, ConvertBytes writeUtf8,
        DecodeChars readChars, ConvertBytes readUtf8, DecodeInstance readValue) {
        Assert.Equal(expected.Length, encodedLength(bytes.Length));
        Assert.True(maxDecodedLength(expected.Length) >= raw.Length);

        Span<char> chars = new char[expected.Length];
        Span<byte> utf8 = new byte[expected.Length];
        Assert.True(writeChars(bytes, chars, out int written));
        Assert.Equal(expected.Length, written);
        Assert.Equal(expected, chars.ToString());
        Assert.True(writeUtf8(bytes, utf8, out written));
        Assert.Equal(expected.Length, written);
        Assert.Equal(expected, Encoding.ASCII.GetString(utf8));
        if(expected.Length != 0) {
            Assert.False(writeChars(bytes, chars[..^1], out written));
            Assert.Equal(0, written);
            Assert.False(writeUtf8(bytes, utf8[..^1], out written));
            Assert.Equal(0, written);
        }

        Span<byte> decoded = new byte[raw.Length];
        Assert.True(readChars(expected, decoded, out written));
        Assert.Equal(raw.Length, written);
        Assert.True(raw.SequenceEqual(decoded));
        Assert.True(readUtf8(utf8, decoded, out written));
        Assert.Equal(raw.Length, written);
        Assert.True(raw.SequenceEqual(decoded));
        Assert.True(readValue(decoded, out written));
        Assert.Equal(raw.Length, written);
        Assert.True(raw.SequenceEqual(decoded));
        if(raw.Length != 0) {
            Assert.False(readChars(expected, decoded[..^1], out written));
            Assert.Equal(0, written);
            Assert.False(readUtf8(utf8, decoded[..^1], out written));
            Assert.Equal(0, written);
            Assert.False(readValue(decoded[..^1], out written));
            Assert.Equal(0, written);
        }
    }
}
