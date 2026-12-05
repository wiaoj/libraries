using System.Text.Json;

namespace Wiaoj.Results.Tests.Unit;

public sealed class ResultUnionTests {
    [Fact]
    public void NativePatterns_DiscriminateErrorPayloadFromFailure() {
        Error error = Error.Validation("Input.Required", "Input is required.");
        Result<Error> payload = new Success<Error>(error);
        Result<Error> rejected = Failure.From(error);

        Assert.Equal("payload:Input.Required", Describe(payload));
        Assert.Equal("failure:Input.Required", Describe(rejected));
        Assert.Equal("payload:Input.Required", Describe(Result.Success(error)));
    }

    [Fact]
    public void NativePatterns_KeepDefaultDistinctFromCases() {
        Assert.Equal("uninitialized", Describe(default(Result<Error>)));
        Assert.Equal("uninitialized", DescribeCommand(default));
        Assert.Equal("ok", DescribeCommand(Result.Completed()));
        Assert.Equal("failure", DescribeCommand(Failure.From(Error.Failure())));
        Assert.Equal(Error.Uninitialized, default(Result<Error>).FirstError);
    }

    [Fact]
    public void FailureCase_ProvidesAnOrderedSnapshot() {
        Error first = Error.Validation("Input.Required", "Input is required.");
        Error second = Error.Validation("Input.Length", "Length is invalid.");
        Error[] input = [first, second];
        Result<Error> result = Failure.From(input);
        input[0] = second;

        Assert.Equal(new[] { first, second }, result.Errors);
        Assert.Equal(first, result.FirstError);
        Assert.Throws<ArgumentException>(() => Failure.From(Array.Empty<Error>()));
    }

    [Fact]
    public void JsonEnvelope_KeepsAnExplicitNullPayloadAndRejectsMissingValue() {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
        string json = JsonSerializer.Serialize(Result.Success<string?>(null), options);

        Assert.Equal("""{"isSuccess":true,"value":null}""", json);
        Result<string?> roundTripped = JsonSerializer.Deserialize<Result<string?>>(json, options);
        Assert.True(roundTripped is Success<string?> { Value: null });
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Result<string?>>("""{"isSuccess":true}""", options));
    }

    private static string Describe(Result<Error> result) => result switch {
        Success<Error> payload => "payload:" + payload.Value.Code,
        Failure failure => "failure:" + failure.FirstError.Code,
        null => "uninitialized",
    };

    private static string DescribeCommand(Result result) => result switch {
        Ok => "ok",
        Failure => "failure",
        null => "uninitialized",
    };
}
