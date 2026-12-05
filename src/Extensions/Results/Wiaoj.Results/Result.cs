using System.Diagnostics.Contracts;
using System.Runtime.CompilerServices;

namespace Wiaoj.Results; 
/// <summary>
/// Represents a payload-less <see cref="Ok"/> or a <see cref="Failure"/>, and provides the existing result factories.
/// <para>
/// Extended by:
/// <list type="bullet">
///   <item><description><c>Result.Try.cs</c> — wrapping exceptions as <see cref="Result{TValue}"/>.</description></item>
///   <item><description><c>Result.Combine.cs</c> — aggregating multiple results.</description></item>
/// </list>
/// </para>
/// </summary>
public readonly partial union Result(Ok, Failure) : IResult {
    /// <inheritdoc/>
    public bool IsSuccess => this.Value is Ok;

    /// <inheritdoc/>
    public bool IsFailure => !IsSuccess;

    /// <inheritdoc/>
    public Error FirstError => this.Value switch {
        Failure failure => failure.FirstError,
        null => Error.Uninitialized,
        _ => throw new InvalidOperationException("Cannot access an error of a successful result."),
    };

    /// <inheritdoc/>
    public IReadOnlyList<Error> Errors => this.Value switch {
        Failure failure => failure.Errors,
        null => [Error.Uninitialized],
        _ => [],
    };

    /// <summary>Creates a successful non-generic result without a payload.</summary>
    public static Result Completed() => Ok.Default;


    /// <summary>
    /// Creates a successful <see cref="Result{TValue}"/> of <see cref="Success"/>
    /// for operations that return no value.
    /// </summary>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Result<Success> Success() {
        return Wiaoj.Results.Success.Default;
    }

    /// <summary>
    /// Creates a successful <see cref="Result{TValue}"/> containing
    /// <paramref name="value"/>.
    /// </summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="value">The value to wrap.</param>
    [Pure] 
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Result<T> Success<T>(T value) {
        return value;
    }

    /// <summary>
    /// Creates a failed <see cref="Result{TValue}"/> of <see cref="Success"/>
    /// from a single <paramref name="error"/>.
    /// </summary>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Result<Success> Failure(Error error) {
        return error;
    }

    /// <summary>
    /// Creates a failed <see cref="Result{TValue}"/> of <see cref="Success"/>
    /// from a list of errors.
    /// </summary>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Result<Success> Failure(List<Error> errors) {
        return errors;
    }

    /// <summary>
    /// Creates a failed <see cref="Result{TValue}"/> of <typeparamref name="T"/>
    /// from a single <paramref name="error"/>.
    /// Useful when a method returns <see cref="Result{TValue}"/> but needs to
    /// propagate an error without having a value to return.
    /// </summary>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Result<T> Failure<T>(Error error) {
        return error;
    }
}