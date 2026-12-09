using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Wiaoj.Http;

/// <summary>Recovery counts for explicitly tolerant readers.</summary>
public readonly record struct HttpReadDiagnostics(int InvalidItems, int UnsupportedItems, int IgnoredParameters) {
    public bool HasRecovery => InvalidItems != 0 || UnsupportedItems != 0 || IgnoredParameters != 0;
}

/// <summary>A non-null HTTP value and any tolerant-read recovery diagnostics.</summary>
public readonly struct HttpSuccess<T> where T : notnull {
    private readonly T? _value;
    internal bool IsInitialized { get; }
    public HttpSuccess(T value, HttpReadDiagnostics diagnostics = default) {
        ArgumentNullException.ThrowIfNull(value);
        _value = value; Diagnostics = diagnostics; IsInitialized = true;
    }
    public T Value => IsInitialized ? _value! : throw new InvalidOperationException("The success case is uninitialized.");
    public HttpReadDiagnostics Diagnostics { get; }
    public void Deconstruct(out T value) { value = Value; }
    public void Deconstruct(out T value, out HttpReadDiagnostics diagnostics) { value = Value; diagnostics = Diagnostics; }
}

/// <summary>The HTTP input is explicitly absent.</summary>
public readonly record struct HttpAbsent;
/// <summary>The HTTP input is present but malformed.</summary>
public readonly record struct HttpInvalid;
/// <summary>The input uses a feature or value outside the supported model.</summary>
public readonly record struct HttpUnsupported;
/// <summary>The input or output exceeds the configured work limits.</summary>
public readonly record struct HttpLimitExceeded;
/// <summary>No supported representation satisfies the supplied preferences.</summary>
public readonly record struct HttpNotAcceptable;

/// <summary>A C# 15 union shared by HTTP reading, negotiation and precondition evaluation.</summary>
/// <remarks>Default has null union contents and is uninitialized, not absent. Use type patterns for cases
/// and a null pattern for default. Inline storage and the compiler's non-boxing access pattern avoid boxing
/// on construction, typed extraction and case matching, including value-type payloads.</remarks>
[Union]
public readonly struct HttpResult<T> : HttpResult<T>.IUnionMembers where T : notnull {
    private enum Case : byte { Uninitialized, Success, Absent, Invalid, Unsupported, LimitExceeded, NotAcceptable }
    private readonly Case _case;
    private readonly HttpSuccess<T> _success;

    public HttpResult(HttpSuccess<T> value) {
        if(!value.IsInitialized) throw new ArgumentException("An initialized success case is required.", nameof(value));
        _case = Case.Success; _success = value;
    }
    public HttpResult(HttpAbsent value) { _case = Case.Absent; }
    public HttpResult(HttpInvalid value) { _case = Case.Invalid; }
    public HttpResult(HttpUnsupported value) { _case = Case.Unsupported; }
    public HttpResult(HttpLimitExceeded value) { _case = Case.LimitExceeded; }
    public HttpResult(HttpNotAcceptable value) { _case = Case.NotAcceptable; }

    public bool IsSuccess => _case == Case.Success;
    /// <summary>The typed success payload. Throws for every other case, including default.</summary>
    public T Value => IsSuccess ? _success.Value : throw new InvalidOperationException($"HTTP value is not available: {_case}.");
    /// <summary>Success recovery counts, or zero counts for other cases.</summary>
    public HttpReadDiagnostics Diagnostics => _success.Diagnostics;
    public bool TryGetValue([MaybeNullWhen(false)] out T value) {
        value = IsSuccess ? _success.Value : default!;
        return IsSuccess;
    }
    public T GetValueOrThrow() {
        if(IsSuccess) return _success.Value;
        if(_case == Case.Uninitialized) throw new InvalidOperationException("The HTTP result is uninitialized.");
        if(_case == Case.LimitExceeded) throw new ArgumentException("HTTP input exceeds configured limits.");
        throw new FormatException($"Cannot read HTTP value: {_case}.");
    }

    /// <summary>Compiler union members, separated from typed Value/TryGetValue ergonomics.</summary>
    /// <remarks>HasValue means any non-null case, including a failure, rather than success.
    /// Object access can box; normal type/null patterns use the non-boxing members instead.</remarks>
    public interface IUnionMembers {
        static HttpResult<T> Create(HttpSuccess<T> value) => new(value);
        static HttpResult<T> Create(HttpAbsent value) => new(value);
        static HttpResult<T> Create(HttpInvalid value) => new(value);
        static HttpResult<T> Create(HttpUnsupported value) => new(value);
        static HttpResult<T> Create(HttpLimitExceeded value) => new(value);
        static HttpResult<T> Create(HttpNotAcceptable value) => new(value);
        object? Value { get; }
        bool HasValue { get; }
        bool TryGetValue(out HttpSuccess<T> value);
        bool TryGetValue(out HttpAbsent value);
        bool TryGetValue(out HttpInvalid value);
        bool TryGetValue(out HttpUnsupported value);
        bool TryGetValue(out HttpLimitExceeded value);
        bool TryGetValue(out HttpNotAcceptable value);
    }
    object? IUnionMembers.Value => _case switch {
        Case.Success => _success, Case.Absent => new HttpAbsent(), Case.Invalid => new HttpInvalid(),
        Case.Unsupported => new HttpUnsupported(), Case.LimitExceeded => new HttpLimitExceeded(),
        Case.NotAcceptable => new HttpNotAcceptable(), _ => null
    };
    bool IUnionMembers.HasValue => _case != Case.Uninitialized;
    bool IUnionMembers.TryGetValue(out HttpSuccess<T> value) { value = _success; return _case == Case.Success; }
    bool IUnionMembers.TryGetValue(out HttpAbsent value) { value = default; return _case == Case.Absent; }
    bool IUnionMembers.TryGetValue(out HttpInvalid value) { value = default; return _case == Case.Invalid; }
    bool IUnionMembers.TryGetValue(out HttpUnsupported value) { value = default; return _case == Case.Unsupported; }
    bool IUnionMembers.TryGetValue(out HttpLimitExceeded value) { value = default; return _case == Case.LimitExceeded; }
    bool IUnionMembers.TryGetValue(out HttpNotAcceptable value) { value = default; return _case == Case.NotAcceptable; }

    // Low-level scanners retain internal status/out-value paths. Map once at the public boundary.
    internal HttpResult(HttpParseStatus status, T? value, HttpReadDiagnostics diagnostics = default) =>
        this = status == HttpParseStatus.Success ? Success(value!, diagnostics) : Failure(status);
    internal static HttpResult<T> Success(T value, HttpReadDiagnostics diagnostics = default) => new(new HttpSuccess<T>(value, diagnostics));
    internal static HttpResult<T> Failure(HttpParseStatus status) => status switch {
        HttpParseStatus.Absent => new HttpAbsent(), HttpParseStatus.Invalid => new HttpInvalid(),
        HttpParseStatus.Unsupported => new HttpUnsupported(), HttpParseStatus.LimitExceeded => new HttpLimitExceeded(),
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };
}
