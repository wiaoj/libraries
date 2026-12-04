namespace Wiaoj.Primitives.Tests.Unit;

public sealed class Base64EncodingParityTests {
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(191)]
    [InlineData(192)]
    [InlineData(193)]
    [InlineData(767)]
    [InlineData(768)]
    [InlineData(769)]
    [InlineData(65_535)]
    [InlineData(65_536)]
    [InlineData(65_537)]
    public void FromBytesPreservesCanonicalTextAndDecodedBytes(int length) {
        byte[] buffer = new byte[length + 2];
        new Random(4648).NextBytes(buffer);
        ReadOnlySpan<byte> input = buffer.AsSpan(1, length);
        string expected = Convert.ToBase64String(input);

        Base64String standard = Base64String.FromBytes(input);
        Base64UrlString url = Base64UrlString.FromBytes(input);

        Assert.Equal(expected, standard.Value);
        Assert.Equal(expected.TrimEnd('=').Replace('+', '-').Replace('/', '_'), url.Value);
        Assert.Equal(input.ToArray(), standard.ToBytes());
        Assert.Equal(input.ToArray(), url.ToBytes());
    }
}
