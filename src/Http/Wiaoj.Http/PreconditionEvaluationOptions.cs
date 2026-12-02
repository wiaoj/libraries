using Wiaoj.Preconditions;

namespace Wiaoj.Http;

/// <summary>Reusable evaluation configuration. Missing validators belong to RepresentationValidators, not configuration.</summary>
public sealed record PreconditionEvaluationOptions {
    private TimeProvider _timeProvider = TimeProvider.System;
    private HttpInputLimits _limits = HttpInputLimits.Unlimited;
    public TimeProvider TimeProvider { get => _timeProvider; init { Preca.ThrowIfNull(value, static () => new ArgumentNullException(nameof(value))); _timeProvider = value; } }
    public HttpInputLimits Limits { get => _limits; init { Preca.ThrowIfNull(value, static () => new ArgumentNullException(nameof(value))); _limits = value; } }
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

/// <summary>The method distinction used by HTTP conditional requests.</summary>
public enum PreconditionMethod {
    Other,
    GetOrHead,
    Query
}

/// <summary>Facts established after routing, checks and representation selection.</summary>
public readonly struct PreconditionFacts {
    public PreconditionMethod Method { get; }
    public bool ResourceExists { get; }
    public RepresentationValidators Validators { get; }

    public PreconditionFacts(PreconditionMethod method, bool resourceExists, RepresentationValidators validators) {
        if(!Enum.IsDefined(method)) throw new ArgumentOutOfRangeException(nameof(method));
        Method = method;
        ResourceExists = resourceExists;
        Validators = validators;
    }
}
