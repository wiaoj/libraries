using System.Security.Cryptography;
using System.Text;
using Wiaoj.Primitives.Cryptography.Hashing;

namespace Wiaoj.Primitives.Tests.Unit.Hashing;

public sealed class Sha256HashTests {
    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(12)]
    public void Two_segments_match_concatenation_in_supplied_order(int split) {
        ReadOnlySpan<byte> data = "hello world!"u8;

        Assert.Equal(Sha256Hash.Compute(data), Sha256Hash.Compute(data[..split], data[split..]));

        byte[] reversedSegments = [.. data[split..], .. data[..split]];
        Assert.Equal(Sha256Hash.Compute(reversedSegments.AsSpan()), Sha256Hash.Compute(data[split..], data[..split]));
    }

    private static byte[] GetRandomBytes(int length = 32) {
        byte[] buffer = new byte[length];
        RandomNumberGenerator.Fill(buffer);
        return buffer;
    }

    #region Temel Yapı ve Constructor Testleri

    [Fact]
    public void Constructor_Valid32Bytes_ShouldSucceed() {
        // Arrange
        byte[] expectedBytes = GetRandomBytes(32);

        // Act
        Sha256Hash hash = new(expectedBytes);

        // Assert
        Assert.Equal(expectedBytes, hash.AsSpan().ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(33)]
    public void Constructor_InvalidLength_ShouldThrowArgumentException(int length) {
        // Arrange
        byte[] invalidBytes = GetRandomBytes(length);

        // Act & Assert
        Assert.Throws<ArgumentException>(() => new Sha256Hash(invalidBytes));
    }

    [Fact]
    public void Empty_ShouldReturnZeroFilledHash() {
        // Arrange
        Sha256Hash empty = Sha256Hash.Empty;

        // Act
        byte[] bytes = empty.AsSpan().ToArray();

        // Assert
        Assert.Equal(32, bytes.Length);
        foreach(var b in bytes) {
            Assert.Equal(0, b);
        }
    }

    #endregion

    #region Eşitlik (Equality) Testleri

    [Fact]
    public void Equality_SameContent_ShouldBeEqual() {
        // Arrange
        byte[] bytes = GetRandomBytes(32);
        Sha256Hash hash1 = new(bytes);
        Sha256Hash hash2 = new(bytes);

        // Assert
        Assert.True(hash1.Equals(hash2));
        Assert.True(hash1 == hash2);
        Assert.False(hash1 != hash2);
        Assert.Equal(hash1.GetHashCode(), hash2.GetHashCode());
    }

    [Fact]
    public void Equality_DifferentContent_ShouldNotBeEqual() {
        // Arrange
        byte[] bytes1 = GetRandomBytes(32);
        byte[] bytes2 = GetRandomBytes(32);

        if(bytes1[0] == bytes2[0]) bytes2[0] = (byte)(bytes1[0] + 1);

        Sha256Hash hash1 = new(bytes1);
        Sha256Hash hash2 = new(bytes2);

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
        byte[] smaller = new byte[32]; smaller[0] = 0x01;
        byte[] larger = new byte[32]; larger[0] = 0x02;
        Sha256Hash a = new(smaller);
        Sha256Hash b = new(larger);

        // Assert
        Assert.True(a.CompareTo(b) < 0);
        Assert.True(b.CompareTo(a) > 0);
        Assert.Equal(0, a.CompareTo(a));
    }

    [Fact]
    public void ComparisonOperators_ShouldReflectByteOrdering() {
        // Arrange
        byte[] smaller = new byte[32]; smaller[0] = 0x01;
        byte[] larger = new byte[32]; larger[0] = 0x02;
        Sha256Hash a = new(smaller);
        Sha256Hash b = new(larger);
        Sha256Hash sameValue = new(smaller);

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
        Sha256Hash a = Sha256Hash.Compute("x");

        // Act & Assert
        Assert.True(((IComparable)a).CompareTo(null) > 0);
    }

    [Fact]
    public void CompareTo_Object_WrongTypeShouldThrow() {
        // Arrange
        Sha256Hash a = Sha256Hash.Compute("x");

        // Act & Assert
        Assert.Throws<ArgumentException>(() => ((IComparable)a).CompareTo("not-a-hash"));
    }

    #endregion

    #region Hesaplama (Computation) Testleri

    [Fact]
    public void Compute_ShouldMatchStandardDotNetSHA256() {
        // Arrange
        byte[] data = Encoding.UTF8.GetBytes("test-data-abc");

        // Act - Sizin struct'ınızın hesaplaması
        Sha256Hash resultStruct = Sha256Hash.Compute(data);

        // Act - Standart .NET hesaplaması (Referans)
        byte[] expectedBytes = SHA256.HashData(data);

        // Assert
        Assert.Equal(expectedBytes, resultStruct.AsSpan().ToArray());
        Assert.Equal(Convert.ToHexString(expectedBytes), resultStruct.ToString());
    }

    [Fact]
    public void Compute_ReadOnlySpanChar_ShouldMatchBytesCompute() {
        // Arrange
        string text = "test-span-char-data";
        byte[] expectedBytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));

        // Act
        Sha256Hash result = Sha256Hash.Compute(text.AsSpan());

        // Assert
        Assert.Equal(expectedBytes, result.AsSpan().ToArray());
    }

    [Fact]
    public void Compute_ReadOnlySpanChar_WithEncoding_ShouldMatchBytesCompute() {
        // Arrange
        string text = "encoding-test-data-şüöğçı";

        // Act & Assert - UTF-8
        byte[] utf8Expected = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        Assert.Equal(utf8Expected, Sha256Hash.Compute(text.AsSpan(), Encoding.UTF8).AsSpan().ToArray());

        // Act & Assert - Unicode
        byte[] unicodeExpected = SHA256.HashData(Encoding.Unicode.GetBytes(text));
        Assert.Equal(unicodeExpected, Sha256Hash.Compute(text.AsSpan(), Encoding.Unicode).AsSpan().ToArray());

        // Act & Assert - ASCII
        byte[] asciiExpected = SHA256.HashData(Encoding.ASCII.GetBytes(text));
        Assert.Equal(asciiExpected, Sha256Hash.Compute(text.AsSpan(), Encoding.ASCII).AsSpan().ToArray());
        // Act & Assert - Latin1
        byte[] latin1Expected = SHA256.HashData(Encoding.Latin1.GetBytes(text));
        Assert.Equal(latin1Expected, Sha256Hash.Compute(text.AsSpan(), Encoding.Latin1).AsSpan().ToArray());
    }

    [Fact]
    public void Compute_String_ShouldMatchSpanCompute() {
        // Arrange
        string text = "string-vs-span-consistency";

        // Act
        Sha256Hash fromString = Sha256Hash.Compute(text);
        Sha256Hash fromSpan = Sha256Hash.Compute(text.AsSpan());

        // Assert
        Assert.Equal(fromString, fromSpan);
    }

    [Fact]
    public void Compute_LargeString_ShouldMatchBytesCompute() {
        // Arrange - String larger than 1024 bytes to exercise ArrayPool fallback
        string text = new('A', 2048);
        byte[] expectedBytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));

        // Act
        Sha256Hash result = Sha256Hash.Compute(text.AsSpan());

        // Assert
        Assert.Equal(expectedBytes, result.AsSpan().ToArray());
    }

    [Fact]
    public void Compute_ReadOnlySpanChar_UnderStackThreshold_ShouldProduceZeroAllocations() {
        // Arrange
        ReadOnlySpan<char> chars = "small-payload-for-zero-alloc-test".AsSpan();

        // Warmup (JIT)
        _ = Sha256Hash.Compute(chars);

        // Act
        long beforeAllocated = GC.GetAllocatedBytesForCurrentThread();
        _ = Sha256Hash.Compute(chars);
        long afterAllocated = GC.GetAllocatedBytesForCurrentThread();

        // Assert
        Assert.Equal(0, afterAllocated - beforeAllocated);
    }

    [Fact]
    public void Compute_String_UnderStackThreshold_ShouldProduceZeroAllocations() {
        // Arrange
        string text = "small-string-for-zero-alloc-test";

        // Warmup (JIT)
        _ = Sha256Hash.Compute(text);

        // Act
        long beforeAllocated = GC.GetAllocatedBytesForCurrentThread();
        _ = Sha256Hash.Compute(text);
        long afterAllocated = GC.GetAllocatedBytesForCurrentThread();

        // Assert
        Assert.Equal(0, afterAllocated - beforeAllocated);
    }

    #endregion

    #region String Dönüşüm Testleri

    [Fact]
    public void ToString_ShouldReturnUppercaseHex() {
        // Arrange
        byte[] bytes = new byte[32];
        for(int i = 0; i < 32; i++) bytes[i] = 0xAB;
        Sha256Hash hash = new(bytes);

        // Act
        string result = hash.ToString();

        // Assert
        Assert.Equal(64, result.Length);
        Assert.Equal("ABABABABABABABABABABABABABABABABABABABABABABABABABABABABABABABAB", result);
    }

    #endregion

    #region Asenkron Stream (ComputeAsync) Testleri

    [Fact]
    public async Task ComputeAsync_ShouldMatchStandardDotNetSHA256_AndResetStreamPosition() {
        // Arrange
        byte[] data = Encoding.UTF8.GetBytes("async-stream-test-data-for-sha256");
        using MemoryStream ms = new(data);
        // Stream'i kasıtlı olarak en sona sarıyoruz
        ms.Position = ms.Length;

        // Act
        Sha256Hash resultStruct = await Sha256Hash.ComputeAsync(ms, TestContext.Current.CancellationToken);

        // Assert
        // 1. İşlem bittiğinde stream başa sarılmış olmalı
        Assert.Equal(0, ms.Position);

        // 2. Hash sonucu standart referansla aynı olmalı
        byte[] expectedBytes = SHA256.HashData(data);
        Assert.Equal(expectedBytes, resultStruct.AsSpan().ToArray());
    }

    [Fact]
    public async Task ComputeAsync_NullStream_ShouldThrowArgumentNullException() {
        // Arrange
        Stream nullStream = null!;

        // Act & Assert
        await Assert.ThrowsAnyAsync<ArgumentNullException>(() => Sha256Hash.ComputeAsync(nullStream, TestContext.Current.CancellationToken).AsTask());
    }

    #endregion
}