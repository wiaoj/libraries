using System.Globalization;
using Wiaoj.Incubation.ResultUnion;

int checks = 0;
Error missing = new(ErrorKind.NotFound, "Limit.Missing", "No configured limit was found.");
Error invalid = new(ErrorKind.Validation, "Limit.Invalid", "The limit must be a positive integer.");

Require(Describe(ParseLimit("42")) == "success:42", "valid input");
Require(Describe(ParseLimit("-1")) == "failure:Limit.Invalid", "invalid input");
Require(Describe(Result.Success(0)) == "success:0", "zero is a value");
Require(Result.Success<string?>(null) is Failure { Errors: [{ Kind: ErrorKind.Unexpected, Code: "Result.NullValue" }] },
    "compatible factory rejects a null reference");
Require(Result.Success<int?>(null) is Failure { Errors: [{ Code: "Result.NullValue" }] },
    "compatible factory rejects an absent nullable value type");
Require(Describe(Result.SuccessNullable<string?>(null)) == "success:null", "opt-in null reference payload");
Require(Describe(Result.SuccessNullable<int?>(null)) == "success:null", "opt-in absent nullable value type payload");
Require(DescribeCommand(Result.Success()) == "ok", "no-payload success is distinct");
Result commandFailure = Failure.From(missing);
Require(DescribeCommand(commandFailure) == "failure:Limit.Missing", "no-payload result can fail");
Require(Failure.From(missing).Errors is [var only] && object.ReferenceEquals(only, missing), "single error");
Error[] remaining = [invalid];
Result<int> multiple = Failure.From(missing, remaining);
Require(Describe(multiple) == "failure:Limit.Missing,Limit.Invalid", "multiple error order");
remaining[0] = missing;
Require(Describe(multiple) == "failure:Limit.Missing,Limit.Invalid", "caller cannot mutate the error snapshot");
Result<Error> errorPayload = Result.Success(missing);
Require(errorPayload is Success<Error> caseSuccess && object.ReferenceEquals(caseSuccess.Value, missing), "Error can be payload");
Result<Error> errorFailure = Failure.From(missing);
Require(errorFailure is Failure caseFailure && object.ReferenceEquals(caseFailure.Errors[0], missing), "same Error can instead be failure");
ExpectUninitialized(() => _ = Describe(default(Result<int>)), "default typed result");
ExpectUninitialized(() => _ = DescribeCommand(default(Result)), "default no-payload result");
Result<int>[] uninitialized = new Result<int>[1];
ExpectUninitialized(() => _ = Describe(uninitialized[0]), "zero-initialized array element");

Console.WriteLine($"PASS ResultUnion: {checks} checks.");

void Require(bool condition, string name) {
    if(!condition) throw new InvalidOperationException($"Check failed: {name}.");
    checks++;
}

void ExpectUninitialized(Action action, string name) {
    try {
        action();
    }
    catch(InvalidOperationException error) when(error.Message == "Result is uninitialized.") {
        checks++;
        return;
    }
    throw new InvalidOperationException($"Check failed: {name}.");
}

static Result<int> ParseLimit(string input) {
    if(int.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value > 0) {
        return Result.Success(value);
    }
    return Failure.From(new Error(ErrorKind.Validation, "Limit.Invalid", "The limit must be a positive integer."));
}

static string Describe<T>(Result<T> result) => result switch {
    Success<T> success => success.Value is null ? "success:null" : $"success:{success.Value}",
    Failure failure => FormatFailure(failure),
    null => throw new InvalidOperationException("Result is uninitialized."),
};

static string DescribeCommand(Result result) => result switch {
    Ok => "ok",
    Failure failure => FormatFailure(failure),
    null => throw new InvalidOperationException("Result is uninitialized."),
};

static string FormatFailure(Failure failure) =>
    "failure:" + string.Join(",", failure.Errors.Select(static error => error.Code));
