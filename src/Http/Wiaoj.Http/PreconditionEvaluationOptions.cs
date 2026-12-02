namespace Wiaoj.Http;

/// <summary>Reusable evaluation configuration. Missing validators belong to RepresentationValidators, not configuration.</summary>
public sealed record PreconditionEvaluationOptions {
    private TimeProvider _timeProvider = TimeProvider.System;
    private HttpInputLimits _limits = HttpInputLimits.Unlimited;
    public TimeProvider TimeProvider { get => _timeProvider; init { ArgumentNullException.ThrowIfNull(value); _timeProvider = value; } }
    public HttpInputLimits Limits { get => _limits; init { ArgumentNullException.ThrowIfNull(value); _limits = value; } }
    public static PreconditionEvaluationOptions Default { get; } = new();
}

/// <summary>Validators of the selected representation. Absent metadata is distinct from absent configuration.</summary>
public readonly record struct RepresentationValidators {
    public EntityTag EntityTag { get; init; }
    public DateTimeOffset? LastModified { get; init; }
    public RepresentationValidators(EntityTag entityTag) { EntityTag = entityTag; }
    public RepresentationValidators(DateTimeOffset lastModified) { LastModified = lastModified; }
    public RepresentationValidators(EntityTag entityTag, DateTimeOffset lastModified) { EntityTag = entityTag; LastModified = lastModified; }
}
