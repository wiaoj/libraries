namespace Wiaoj.Http.Tests.Unit;

public sealed class CacheControlTests {
    [Theory]
    [InlineData("max-age")]
    [InlineData("s-maxage")]
    [InlineData("stale-while-revalidate")]
    [InlineData("stale-if-error")]
    public void DeltaSecondsDirective_RejectsNonNumericValue(string name) {
        Assert.Throws<ArgumentException>(() => new CacheDirective(name, "abc"));
    }
}
