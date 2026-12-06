using System.Security.Cryptography;
using System.Text;
using Wiaoj.Primitives.Cryptography.Hashing;

namespace Wiaoj.Primitives.Tests.Unit.Hashing;

public sealed class Sha512HashTests {
    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(12)]
    public void Two_segments_match_concatenation_in_supplied_order(int split) {
        ReadOnlySpan<byte> data = "hello world!"u8;

        Assert.Equal(Sha512Hash.Compute(data), Sha512Hash.Compute(data[..split], data[split..]));

        byte[] reversedSegments = [.. data[split..], .. data[..split]];
        Assert.Equal(Sha512Hash.Compute(reversedSegments.AsSpan()), Sha512Hash.Compute(data[split..], data[..split]));
    }

    private static byte[] GetRandomBytes(int length = 64) {
        byte[] buffer = new byte[length];
        RandomNumberGenerator.Fill(buffer);
        return buffer;
    }

    #region Temel Yapı ve Constructor Testleri

    [Fact]
    public void Constructor_Valid64Bytes_ShouldSucceed() {
        // Arrange
        byte[] expectedBytes = GetRandomBytes(64);

        // Act
        Sha512Hash hash = new(expectedBytes);

        // Assert
        Assert.Equal(expectedBytes, hash.AsSpan().ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(63)]
    [InlineData(65)]
    public void Constructor_InvalidLength_ShouldThrowArgumentException(int length) {
        // Arrange
        byte[] invalidBytes = GetRandomBytes(length);

        // Act & Assert
        Assert.Throws<ArgumentException>(() => new Sha512Hash(invalidBytes));
    }

    [Fact]
    public void Empty_ShouldReturnZeroFilledHash() {
        // Arrange
        Sha512Hash empty = Sha512Hash.Empty;

        // Act
        byte[] bytes = empty.AsSpan().ToArray();

        // Assert
        Assert.Equal(64, bytes.Length);
        foreach(byte b in bytes) {
            Assert.Equal(0, b);
        }
    }

    #endregion

    #region Eşitlik (Equality) Testleri

    [Fact]
    public void Equality_SameContent_ShouldBeEqual() {
        // Arrange
        byte[] bytes = GetRandomBytes(64);
        Sha512Hash hash1 = new(bytes);
        Sha512Hash hash2 = new(bytes);

        // Assert
        Assert.True(hash1.Equals(hash2));
        Assert.True(hash1 == hash2);
        Assert.False(hash1 != hash2);
        Assert.Equal(hash1.GetHashCode(), hash2.GetHashCode());
    }

    [Fact]
    public void Equality_DifferentContent_ShouldNotBeEqual() {
        // Arrange
        byte[] bytes1 = GetRandomBytes(64);
        byte[] bytes2 = GetRandomBytes(64);

        if(bytes1[0] == bytes2[0]) bytes2[0] = (byte)(bytes1[0] + 1);

        Sha512Hash hash1 = new(bytes1);
        Sha512Hash hash2 = new(bytes2);

        // Assert
        Assert.False(hash1.Equals(hash2));
        Assert.False(hash1 == hash2);
        Assert.True(hash1 != hash2);
        Assert.NotEqual(hash1.GetHashCode(), hash2.GetHashCode());
    }

    #endregion

    #region Sıralama (Comparison) Testleri

    [Fact]
    public void CompareTo_SmallerFirstByteDiffers_ShouldReturnNegative() {
        // Arrange
        byte[] smaller = new byte[64]; smaller[0] = 0x01;
        byte[] larger = new byte[64]; larger[0] = 0x02;
        Sha512Hash a = new(smaller);
        Sha512Hash b = new(larger);

        // Assert
        Assert.True(a.CompareTo(b) < 0);
        Assert.True(b.CompareTo(a) > 0);
        Assert.Equal(0, a.CompareTo(a));
    }

    [Fact]
    public void ComparisonOperators_ShouldReflectByteOrdering() {
        // Arrange
        byte[] smaller = new byte[64]; smaller[0] = 0x01;
        byte[] larger = new byte[64]; larger[0] = 0x02;
        Sha512Hash a = new(smaller);
        Sha512Hash b = new(larger);
        Sha512Hash sameValue = new(smaller);

        // Assert
        Assert.True(a < b);
        Assert.True(b > a);
        Assert.True(a <= b);
        Assert.True(a <= sameValue);
        Assert.True(b >= a);
        Assert.True(a >= sameValue);
        Assert.False(a > b);
        Assert.False(b < a);
    }

    [Fact]
    public void CompareTo_Object_NullShouldReturnPositive() {
        // Arrange
        Sha512Hash a = Sha512Hash.Compute("x");

        // Act & Assert
        Assert.True(((IComparable)a).CompareTo(null) > 0);
    }

    [Fact]
    public void CompareTo_Object_WrongTypeShouldThrow() {
        // Arrange
        Sha512Hash a = Sha512Hash.Compute("x");

        // Act & Assert
        Assert.Throws<ArgumentException>(() => ((IComparable)a).CompareTo("not-a-hash"));
    }

    #endregion

    #region Hesaplama (Computation) Testleri

    [Fact]
    public void Compute_ShouldMatchStandardDotNetSHA512() {
        // Arrange
        byte[] data = Encoding.UTF8.GetBytes("test-data-abc-1234567890");

        // Act - Sizin struct'ınızın hesaplaması
        Sha512Hash resultStruct = Sha512Hash.Compute(data);

        // Act - Standart .NET hesaplaması (Referans)
        byte[] expectedBytes = SHA512.HashData(data);

        // Assert
        Assert.Equal(expectedBytes, resultStruct.AsSpan().ToArray());
        Assert.Equal(Convert.ToHexString(expectedBytes), resultStruct.ToString());
    }

    [Fact]
    public void Compute_ReadOnlySpanChar_ShouldMatchBytesCompute() {
        // Arrange
        string text = "test-span-char-data";
        byte[] expectedBytes = SHA512.HashData(Encoding.UTF8.GetBytes(text));

        // Act
        Sha512Hash result = Sha512Hash.Compute(text.AsSpan());

        // Assert
        Assert.Equal(expectedBytes, result.AsSpan().ToArray());
    }

    [Fact]
    public void Compute_ReadOnlySpanChar_WithEncoding_ShouldMatchBytesCompute() {
        // Arrange
        string text = "encoding-test-data-şüöğçı";

        // Act & Assert - UTF-8
        byte[] utf8Expected = SHA512.HashData(Encoding.UTF8.GetBytes(text));
        Assert.Equal(utf8Expected, Sha512Hash.Compute(text.AsSpan(), Encoding.UTF8).AsSpan().ToArray());

        // Act & Assert - Unicode
        byte[] unicodeExpected = SHA512.HashData(Encoding.Unicode.GetBytes(text));
        Assert.Equal(unicodeExpected, Sha512Hash.Compute(text.AsSpan(), Encoding.Unicode).AsSpan().ToArray());
        // Act & Assert - ASCII
        byte[] asciiExpected = SHA512.HashData(Encoding.ASCII.GetBytes(text));
        Assert.Equal(asciiExpected, Sha512Hash.Compute(text.AsSpan(), Encoding.ASCII).AsSpan().ToArray());

        // Act & Assert - Latin1
        byte[] latin1Expected = SHA512.HashData(Encoding.Latin1.GetBytes(text));
        Assert.Equal(latin1Expected, Sha512Hash.Compute(text.AsSpan(), Encoding.Latin1).AsSpan().ToArray());
    }

    [Fact]
    public void Compute_String_ShouldMatchSpanCompute() {
        // Arrange
        string text = "string-vs-span-consistency";

        // Act
        Sha512Hash fromString = Sha512Hash.Compute(text);
        Sha512Hash fromSpan = Sha512Hash.Compute(text.AsSpan());

        // Assert
        Assert.Equal(fromString, fromSpan);
    }

    [Fact]
    public void Compute_LargeString_ShouldMatchBytesCompute() {
        // Arrange - String larger than 1024 bytes to exercise ArrayPool fallback
        string text = new('A', 2048);
        byte[] expectedBytes = SHA512.HashData(Encoding.UTF8.GetBytes(text));

        // Act
        Sha512Hash result = Sha512Hash.Compute(text.AsSpan());

        // Assert
        Assert.Equal(expectedBytes, result.AsSpan().ToArray());
    }

    [Fact]
    public void Compute_ReadOnlySpanChar_UnderStackThreshold_ShouldProduceZeroAllocations() {
        // Arrange
        ReadOnlySpan<char> chars = "small-payload-for-zero-alloc-test".AsSpan();

        // Warmup (JIT)
        _ = Sha512Hash.Compute(chars);

        // Act
        long beforeAllocated = GC.GetAllocatedBytesForCurrentThread();
        _ = Sha512Hash.Compute(chars);
        long afterAllocated = GC.GetAllocatedBytesForCurrentThread();

        // Assert
        Assert.Equal(0, afterAllocated - beforeAllocated);
    }

    [Fact]
    public void Compute_String_UnderStackThreshold_ShouldProduceZeroAllocations() {
        // Arrange
        string text = "small-string-for-zero-alloc-test";

        // Warmup (JIT)
        _ = Sha512Hash.Compute(text);

        // Act
        long beforeAllocated = GC.GetAllocatedBytesForCurrentThread();
        _ = Sha512Hash.Compute(text);
        long afterAllocated = GC.GetAllocatedBytesForCurrentThread();

        // Assert
        Assert.Equal(0, afterAllocated - beforeAllocated);
    }

    #endregion

    #region String Dönüşüm Testleri

    [Fact]
    public void ToString_ShouldReturnUppercaseHex() {
        // Arrange
        byte[] bytes = new byte[64];
        for(int i = 0; i < 64; i++) bytes[i] = 0xAB;
        Sha512Hash hash = new(bytes);

        // Act
        string result = hash.ToString();

        // Assert
        Assert.Equal(128, result.Length); // 64 byte * 2 = 128 karakter
        string expectedHex = new string('A', 1).Replace("A", "AB");
        StringBuilder sb = new();
        for(int i = 0; i < 64; i++) sb.Append("AB");

        Assert.Equal(sb.ToString(), result);
    }

    #endregion 

    #region Asenkron Stream (ComputeAsync) Testleri

    [Fact]
    public async Task ComputeAsync_ShouldMatchStandardDotNetSHA512_AndResetStreamPosition() {
        // Arrange
        byte[] data = Encoding.UTF8.GetBytes("async-stream-test-data-for-sha512");
        using MemoryStream ms = new(data);
        ms.Position = ms.Length;

        // Act
        Sha512Hash resultStruct = await Sha512Hash.ComputeAsync(ms, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(0, ms.Position);

        byte[] expectedBytes = SHA512.HashData(data);
        Assert.Equal(expectedBytes, resultStruct.AsSpan().ToArray());
    }

    [Fact]
    public async Task ComputeAsync_NullStream_ShouldThrowArgumentNullException() {
        // Arrange
        Stream nullStream = null!;

        // Act & Assert
        await Assert.ThrowsAnyAsync<ArgumentNullException>(() => Sha512Hash.ComputeAsync(nullStream, TestContext.Current.CancellationToken).AsTask());
    }

    #endregion
}