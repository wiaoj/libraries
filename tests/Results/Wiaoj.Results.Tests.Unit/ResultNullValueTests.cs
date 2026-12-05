namespace Wiaoj.Results.Tests.Unit;

[Trait("Category", Category.StateAndInvariants)]
public sealed class ResultNullValueTests {
    [Fact]
    public void ImplicitConversion_AndFactory_PreserveNullAsAValue() {
        Result<string?> implicitResult = (string?)null;
        Result<string?> factory = Result.Success<string?>(null);

        Assert.True(implicitResult.IsSuccess);
        Assert.True(factory.IsSuccess);
        Assert.True(factory is Success<string?> { Value: null });
        Assert.True(factory.TryGetValue(out string? value));
        Assert.Null(value);
        Assert.Empty(factory.Errors);
        Assert.Equal(implicitResult, factory);
    }

    [Fact]
    public void NullableValueTypeWithoutValue_IsSuccessful() {
        Result<int?> result = Result.Success<int?>(null);
        Assert.True(result.TryGetValue(out int? value));
        Assert.Null(value);
    }

    [Fact]
    public void ImplicitConversion_NonNullableValueTypeDefault_IsStillSuccess() {
        Result<int> result = 0;
        Assert.True(result.TryGetValue(out int value));
        Assert.Equal(0, value);
    }

    [Fact]
    public void Map_WhenMapperReturnsNull_PreservesAValue() {
        Result<int> source = 5;
        Result<string?> mapped = source.Map(_ => (string?)null);

        Assert.True(mapped.TryGetValue(out string? value));
        Assert.Null(value);
    }
}
