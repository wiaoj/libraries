namespace Wiaoj.Incubation.ResultUnion;

internal static class NegativeCases {
    internal static int MissingFailure(Result<int> result) => result switch {
        Success<int> success => success.Value,
        null => throw new InvalidOperationException("Result is uninitialized."),
    };

    internal static Result<Error> RawErrorIsNotACase(Error error) => error;
}
