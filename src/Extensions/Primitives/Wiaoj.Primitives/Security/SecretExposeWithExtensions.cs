using System.Runtime.CompilerServices;

#pragma warning disable IDE0130
namespace Wiaoj.Primitives;
#pragma warning restore IDE0130

public readonly unsafe partial struct Secret<T> where T : unmanaged {
    /// <summary>
    /// Provides scoped access to this secret and another secret together.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ExposeWith<TOther>(
        in Secret<TOther> other,
        SecretSpanAction<T, TOther> action)
        where TOther : unmanaged {
        using Borrow left = new(this);
        using Secret<TOther>.Borrow right = new(other);
        Preca.ThrowIfNull(action);
        action(left.Span, right.Span);
    }

    /// <summary>
    /// Provides scoped access to both secrets with state to avoid closure allocation.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ExposeWith<TOther, TState>(
        in Secret<TOther> other,
        TState state,
        SecretSpanAction<T, TOther, TState> action)
        where TOther : unmanaged
        where TState : allows ref struct {
        using Borrow left = new(this);
        using Secret<TOther>.Borrow right = new(other);
        Preca.ThrowIfNull(action);
        action(left.Span, right.Span, state);
    }

    /// <summary>
    /// Provides scoped access to both secrets and returns the callback result.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TResult ExposeWith<TOther, TResult>(
        in Secret<TOther> other,
        SecretSpanFunc<T, TOther, TResult> func)
        where TOther : unmanaged {
        using Borrow left = new(this);
        using Secret<TOther>.Borrow right = new(other);
        Preca.ThrowIfNull(func);
        return func(left.Span, right.Span);
    }

    /// <summary>
    /// Provides scoped access to both secrets with state and returns the callback result.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TResult ExposeWith<TOther, TState, TResult>(
        in Secret<TOther> other,
        TState state,
        SecretSpanFunc<T, TOther, TState, TResult> func)
        where TOther : unmanaged
        where TState : allows ref struct {
        using Borrow left = new(this);
        using Secret<TOther>.Borrow right = new(other);
        Preca.ThrowIfNull(func);
        return func(left.Span, right.Span, state);
    }
}
