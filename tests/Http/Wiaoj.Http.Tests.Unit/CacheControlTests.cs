namespace Wiaoj.Http.Tests.Unit;

public sealed class CacheControlTests {
    [Theory]
    [InlineData("private=\"foo bar\"")]
    [InlineData("no-cache=\"a b\"")]
    public void MalformedQuotedFieldList_IsInvalidInsteadOfThrowing(string text) {
        HttpResult<CacheControl> result = CacheControl.Read(text);

        Assert.False(result.TryGetValue(out _));
        Assert.False(CacheControl.TryParse(text, out _));
    }
}
