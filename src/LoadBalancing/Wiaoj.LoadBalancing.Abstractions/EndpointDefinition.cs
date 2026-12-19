using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Configuration of a single backend with a positive weight.</summary>
public sealed record EndpointDefinition<T> {
    public EndpointDefinition(EndpointId id, T endpoint, int weight = 1, bool isEnabled = true) {
        Id = id;
        Endpoint = endpoint;
        Weight = weight;
        IsEnabled = isEnabled;
    }

    public EndpointId Id {
        get;
        init {
            Preca.ThrowIfNullOrWhiteSpace(value.Value, nameof(Id));
            field = value;
        }
    }

    public T Endpoint {
        get;
        init {
            Preca.ThrowIfNull(value, nameof(Endpoint));
            field = value;
        }
    }

    public int Weight {
        get;
        init {
            Preca.ThrowIfLessThan(value, 1, nameof(Weight));
            field = value;
        }
    }

    public bool IsEnabled { get; init; }

    /// <summary>Maximum concurrent leases; null uses the pool's endpoint default, if configured.</summary>
    public int? MaxInFlight {
        get;
        init {
            if(value is int limit)
                Preca.ThrowIfLessThan(limit, 1, nameof(MaxInFlight));
            field = value;
        }
    }
}
