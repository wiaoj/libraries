namespace Wiaoj.Preconditions.Tests.Unit;

public sealed class ExceptionFiltersTests {
    [Fact]
    public void OutOfMemoryIsFatal() =>
        Assert.True(ExceptionFilters.IsFatal(new OutOfMemoryException()));

    [Fact]
    public void AccessViolationIsFatal() =>
        Assert.True(ExceptionFilters.IsFatal(new AccessViolationException()));

    [Fact]
    public void OrdinaryAndCancellationExceptionsAreNotFatal() {
        Assert.False(ExceptionFilters.IsFatal(new InvalidOperationException()));
        Assert.False(ExceptionFilters.IsFatal(new OperationCanceledException()));
    }
}
