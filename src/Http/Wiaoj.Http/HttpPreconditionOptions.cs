using Wiaoj.Preconditions;

namespace Wiaoj.Http;

/// <summary>Reusable evaluation configuration. Missing validators belong to HttpRepresentation, not configuration.</summary>
public sealed record HttpPreconditionOptions {
    private TimeProvider _timeProvider = TimeProvider.System;
    private HttpInputLimits _limits = HttpInputLimits.Unlimited;
    public TimeProvider TimeProvider { get => _timeProvider; init { Preca.ThrowIfNull(value, static () => new ArgumentNullException(nameof(value))); _timeProvider = value; } }
    public HttpInputLimits Limits { get => _limits; init { Preca.ThrowIfNull(value, static () => new ArgumentNullException(nameof(value))); _limits = value; } }
    public static HttpPreconditionOptions Default { get; } = new();
}
