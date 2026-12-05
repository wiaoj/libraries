namespace Wiaoj.Results.Tests.Unit.CompilerCases;

// Keep this in a separate compilation so a normal product test run remains runnable.
internal static class IncompleteResultSwitch {
    internal static int MissingGenericFailure(Result<int> result) => result switch {
        Success<int> success => success.Value,
        null => -1,
    };

    internal static int MissingNonGenericFailure(Result result) => result switch {
        Ok => 1,
        null => -1,
    };

    internal static Result RawErrorIsNotANonGenericCase(Error error) => error;
}
