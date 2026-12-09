using System.Diagnostics.CodeAnalysis;

namespace Wiaoj.Http;

/// <summary>Diagnostics for explicitly tolerant readers.</summary>
public readonly record struct HttpReadDiagnostics(int InvalidItems, int UnsupportedItems, int IgnoredParameters) {
    public bool HasRecovery => InvalidItems != 0 || UnsupportedItems != 0 || IgnoredParameters != 0;
}

/// <summary>A successful owned value or a diagnostic failure. Default means an absent field.</summary>
public readonly struct HttpReadResult<T> where T : notnull {
    private readonly T? _value;
    internal HttpReadResult(HttpReadStatus status, T? value, HttpReadDiagnostics diagnostics = default) {
        Status = status; _value = status == HttpReadStatus.Success ? value : default; Diagnostics = diagnostics;
    }
    public HttpReadStatus Status { get; }
    public bool IsPresent => Status != HttpReadStatus.Absent;
    public bool HasValue => Status == HttpReadStatus.Success;
    public HttpReadDiagnostics Diagnostics { get; }
    public T Value => HasValue ? _value! : throw new InvalidOperationException($"HTTP value is not available: {Status}.");
    public bool TryGetValue([MaybeNullWhen(false)] out T value) { value = HasValue ? _value! : default!; return HasValue; }
    public T GetValueOrThrow() => HasValue ? _value! : Status == HttpReadStatus.LimitExceeded
        ? throw new ArgumentException("HTTP input exceeds configured limits.")
        : throw new FormatException($"Cannot read HTTP value: {Status}.");
    internal static HttpReadResult<T> Success(T value, HttpReadDiagnostics diagnostics = default) => new(HttpReadStatus.Success, value, diagnostics);
    internal static HttpReadResult<T> Failure(HttpReadStatus status) => new(status, default);
}
