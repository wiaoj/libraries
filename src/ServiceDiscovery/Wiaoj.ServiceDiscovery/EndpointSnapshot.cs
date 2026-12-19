using System.Collections.Immutable;
using Wiaoj.Preconditions;

namespace Wiaoj.ServiceDiscovery;

/// <summary>An immutable, complete observation, or an explicit withdrawal of authority.</summary>
public sealed class EndpointSnapshot {
    private EndpointSnapshot(string? revision, DateTimeOffset observedAt, DateTimeOffset validUntil,
                             ImmutableArray<ServiceEndpoint> endpoints) {
        Revision = revision;
        ObservedAt = observedAt;
        ValidUntil = validUntil;
        Endpoints = endpoints;
    }

    /// <summary>Opaque source revision; null only for a withdrawal.</summary>
    public string? Revision { get; }
    public DateTimeOffset ObservedAt { get; }
    public DateTimeOffset ValidUntil { get; }
    public ImmutableArray<ServiceEndpoint> Endpoints { get; }
    public bool IsWithdrawn => Revision is null;

    /// <summary>Creates a replacement set. Empty means the service currently has no members.</summary>
    public static EndpointSnapshot Complete(string revision, DateTimeOffset observedAt, DateTimeOffset validUntil,
                                            IEnumerable<ServiceEndpoint> endpoints) {
        Preca.ThrowIfNullOrWhiteSpace(revision);
        Preca.ThrowIfNull(endpoints);
        if(validUntil <= observedAt)
            throw new ArgumentOutOfRangeException(nameof(validUntil), "Validity must extend beyond the observation.");
        HashSet<ServiceEndpoint> seen = [];
        var members = ImmutableArray.CreateBuilder<ServiceEndpoint>();
        foreach(var endpoint in endpoints) {
            Preca.ThrowIfNull(endpoint, nameof(endpoints));
            if(!seen.Add(endpoint))
                throw new ArgumentException("Complete membership cannot contain duplicate endpoints.", nameof(endpoints));
            members.Add(endpoint);
        }

        return new(revision, observedAt, validUntil, members.ToImmutable());
    }

    /// <summary>The source cannot currently vouch for membership. Forget the previous set.</summary>
    public static EndpointSnapshot Withdrawn(DateTimeOffset observedAt) => new(null, observedAt, observedAt, []);

    /// <summary>Validity covers [ObservedAt, ValidUntil); a withdrawal is never fresh.</summary>
    public bool IsFreshAt(DateTimeOffset now) => !IsWithdrawn && ObservedAt <= now && now < ValidUntil;
}
