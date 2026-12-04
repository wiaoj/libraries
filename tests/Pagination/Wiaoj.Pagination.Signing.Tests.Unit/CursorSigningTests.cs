namespace Wiaoj.Pagination.Signing.Tests.Unit;

public sealed class CursorSigningTests {
    [Fact]
    public void MovedSignerPreservesExactLegacyEnvelopeAndRejectsDifferentPurpose() {
        var key = new KeysetCursorSigningKey("key-old", Enumerable.Range(0, 32).Select(static n => (byte)n).ToArray());
        byte[] payload = [1, 2, 3, 4];
        var signing = new KeysetCursorSigning("catalog.v1", key);
        CursorToken signed = signing.BeginPage().Sign(payload);

        // Independently calculated with the v1 marker, key ID and original signed domain.
        Assert.Equal("UwEHa2V5LW9sZAECAwREGhhTLlYMgXeBfyl8UuOr4rGh08dianLaIGnZYmiBYg", signed.ToString());
        Assert.True(signing.TryVerify(signed, out byte[] decoded));
        Assert.Equal(payload, decoded);
        Assert.False(new KeysetCursorSigning("other.v1", key).TryVerify(signed, out _));
        Assert.False(signing.TryVerify(CursorToken.FromBytes(payload), out _));
    }

    [Fact]
    public void DefaultPageSignerCannotIssueAnything() {
        Assert.Throws<InvalidOperationException>(() => default(KeysetCursorSigning.PageSigner).Sign([1]));
    }

    [Fact]
    public void RotationReadsRetainedKeysButOnlyIssuesWithCurrentKey() {
        var old = new KeysetCursorSigningKey("old", new byte[32]);
        var next = new KeysetCursorSigningKey("next", Enumerable.Repeat((byte)4, 32).ToArray());
        byte[] payload = [5];
        CursorToken oldCursor = new KeysetCursorSigning("catalog.v1", old).BeginPage().Sign(payload);
        var rotated = new KeysetCursorSigning("catalog.v1", next, [old]);

        Assert.True(rotated.TryVerify(oldCursor, out byte[] decoded));
        Assert.Equal(payload, decoded);
        CursorToken newCursor = rotated.BeginPage().Sign(payload);
        Assert.NotEqual(oldCursor, newCursor);
        Assert.True(new KeysetCursorSigning("catalog.v1", next).TryVerify(newCursor, out _));
        Assert.False(new KeysetCursorSigning("catalog.v1", next).TryVerify(oldCursor, out _));
    }
}
