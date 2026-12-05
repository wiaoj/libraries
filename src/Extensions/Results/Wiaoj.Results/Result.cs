using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Contracts;
using System.Runtime.CompilerServices;

namespace Wiaoj.Results; 
/// <summary>
/// Represents a payload-less <see cref="Ok"/> or a <see cref="Wiaoj.Results.Failure"/>, and provides the existing result factories.
/// <para>
/// Extended by:
/// <list type="bullet">
///   <item><description><c>Result.Try.cs</c> — wrapping exceptions as <see cref="Result{TValue}"/>.</description></item>
///   <item><description><c>Result.Combine.cs</c> — aggregating multiple results.</description></item>
/// </list>
/// </para>
/// </summary>
[Union]
public readonly partial struct Result : IResult, IUnion {
    private const byte OkTag = 1;
    private const byte FailureTag = 2;

    private readonly Failure _failure;
    private readonly byte _tag;

    /// <summary>Creates a completed result without a payload.</summary>
    public Result(Ok value) {
        this._tag = value is null ? (byte)0 : OkTag;
    }

    /// <summary>Creates a failure with the supplied ordered errors.</summary>
    public Result(Failure value) {
        this._failure = value;
        this._tag = FailureTag;
    }

    /// <summary>Gets the union case, or null if the result is uninitialized.</summary>
    public object? Value => this._tag switch {
        OkTag => Ok.Default,
        FailureTag => this._failure,
        _ => null,
    };

    /// <summary>Gets whether the result contains a case.</summary>
    public bool HasValue => this._tag != 0;

    /// <summary>Attempts to read the completion case.</summary>
    public bool TryGetValue([NotNullWhen(true)] out Ok? value) {
        value = this.IsSuccess ? Ok.Default : null;
        return value is not null;
    }

    /// <summary>Attempts to read the failure case.</summary>
    public bool TryGetValue(out Failure value) {
        value = this._failure;
        return this._tag == FailureTag;
    }

    /// <inheritdoc/>
    public bool IsSuccess => this._tag == OkTag;

    /// <inheritdoc/>
    public bool IsFailure => !IsSuccess;

    /// <inheritdoc/>
    public Error FirstError => this._tag switch {
        FailureTag => this._failure.FirstError,
        OkTag => throw new InvalidOperationException("Cannot access an error of a successful result."),
        _ => Error.Uninitialized,
    };

    /// <inheritdoc/>
    public IReadOnlyList<Error> Errors => this._tag switch {
        FailureTag => this._failure.Errors,
        OkTag => [],
        _ => [Error.Uninitialized],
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