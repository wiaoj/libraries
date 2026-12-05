using System.Collections.ObjectModel;

namespace Wiaoj.Results;

/// <summary>The successful case of a result with a payload.</summary>
/// <typeparam name="TValue">The payload type.</typeparam>
/// <param name="Value">The result payload, including null for nullable payload types.</param>
public readonly record struct Success<TValue>(TValue Value);

/// <summary>The successful case of a non-generic result, without a payload.</summary>
public sealed class Ok {
    private Ok() { }

    /// <summary>Gets the shared no-payload success marker.</summary>
    public static Ok Default { get; } = new();
}

/// <summary>The failure case of a result, with one or more ordered errors.</summary>
public readonly struct Failure {
    private readonly Error _singleError;
    internal ReadOnlyCollection<Error>? MultipleErrors { get; }

    internal Failure(Error singleError, ReadOnlyCollection<Error>? multipleErrors) {
        this._singleError = singleError;
        this.MultipleErrors = multipleErrors;
    }

    /// <summary>Gets the first error, or the uninitialized sentinel for a default case.</summary>
    public Error FirstError => this.MultipleErrors is { } errors
        ? errors[0]
        : this._singleError.Equals(default) ? Error.Uninitialized : this._singleError;

    /// <summary>Gets the errors in the order supplied at creation.</summary>
    public IReadOnlyList<Error> Errors => this.MultipleErrors is { } errors ? errors : [FirstError];

    /// <summary>Creates a failure from one error.</summary>
    public static Failure From(Error error) => new(error, null);

    /// <summary>Creates a failure from a nonempty error list, preserving its order.</summary>
    public static Failure From(IReadOnlyList<Error> errors) {
        ArgumentNullException.ThrowIfNull(errors);
        if(errors.Count == 0)
            throw new ArgumentException("At least one error is required to create a failed result.", nameof(errors));
        return errors.Count == 1
            ? From(errors[0])
            : new Failure(default, new ReadOnlyCollection<Error>([.. errors]));
    }
}
