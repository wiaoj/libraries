namespace Wiaoj.Incubation.ResultUnion;

internal union Result<T>(Success<T>, Failure);

internal union Result(Ok, Failure) {
    internal static Result Success() => Ok.Instance;

    internal static Result<T> Success<T>(T value) =>
        global::Wiaoj.Incubation.ResultUnion.Success<T>.FromValue(value);

    internal static Result<T> SuccessNullable<T>(T value) =>
        global::Wiaoj.Incubation.ResultUnion.Success<T>.FromNullableValue(value);
}

internal sealed class Success<T> {
    private Success(T value) => Value = value;

    internal T Value { get; }

    internal static Result<T> FromValue(T value) {
        if(value is null) {
            return Failure.From(new Error(
                ErrorKind.Unexpected,
                "Result.NullValue",
                "A success value was promised, but the provided value is null."));
        }
        return new Success<T>(value);
    }

    internal static Result<T> FromNullableValue(T value) => new Success<T>(value);
}

internal sealed class Ok {
    private Ok() { }
    internal static Ok Instance { get; } = new();
}

internal enum ErrorKind {
    Validation,
    NotFound,
    Unexpected,
}

internal sealed record Error(ErrorKind Kind, string Code, string Description);

internal sealed class Failure {
    private Failure(Error[] errors) => Errors = Array.AsReadOnly(errors);

    internal IReadOnlyList<Error> Errors { get; }

    internal static Failure From(Error first, params Error[] remaining) {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(remaining);
        Error[] snapshot = new Error[remaining.Length + 1];
        snapshot[0] = first;
        for(int i = 0; i < remaining.Length; i++) {
            Error error = remaining[i];
            ArgumentNullException.ThrowIfNull(error, nameof(remaining));
            snapshot[i + 1] = error;
        }
        return new Failure(snapshot);
    }
}
