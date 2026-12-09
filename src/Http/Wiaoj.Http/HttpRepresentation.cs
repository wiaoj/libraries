namespace Wiaoj.Http;

/// <summary>Facts about an already selected representation. Default is a missing representation.</summary>
public readonly struct HttpRepresentation {
    private HttpRepresentation(EntityTag? entityTag, DateTimeOffset? lastModified) {
        if(entityTag is { IsEmpty: true }) throw new ArgumentException("A supplied entity-tag must be valid.", nameof(entityTag));
        Exists = true; EntityTag = entityTag; LastModified = lastModified;
        EntityTagHeader = entityTag?.ToString();
        LastModifiedHeader = lastModified?.ToUniversalTime().ToString("r", System.Globalization.CultureInfo.InvariantCulture);
    }
    public bool Exists { get; }
    public EntityTag? EntityTag { get; }
    public DateTimeOffset? LastModified { get; }
    internal string? EntityTagHeader { get; }
    internal string? LastModifiedHeader { get; }
    public static HttpRepresentation Missing => default;
    public static HttpRepresentation Existing(EntityTag? entityTag = null, DateTimeOffset? lastModified = null) => new(entityTag, lastModified);
}

public enum HttpPreconditionOutcome { Uninitialized, Continue, NotModified, PreconditionFailed, LimitExceeded }

/// <summary>The HTTP decision, with limit failure represented in the same outcome.</summary>
public readonly record struct HttpPreconditionEvaluation(HttpPreconditionOutcome Outcome);
