namespace Wiaoj.LoadBalancing.Internal;

internal sealed class EndpointRuntime<T>(EndpointDefinition<T> definition, EndpointAccounting accounting, EndpointPoolOptions options)
    : IEndpointState<T>, IEndpointLatencyState {
    private int _weight = definition.Weight;
    private volatile bool _isEnabled = definition.IsEnabled;

    public EndpointRuntime(EndpointDefinition<T> definition, EndpointPoolOptions options, LocalPoolCapacity? poolCapacity)
        : this(definition, new EndpointAccounting(options, definition.IsEnabled, poolCapacity), options) {
    }

    public EndpointId Id { get; } = definition.Id;
    public T Endpoint { get; } = definition.Endpoint;
    public int Weight => Volatile.Read(ref _weight);

    public bool IsEnabled {
        get => _isEnabled;
        set => _isEnabled = value;
    }

    public EndpointAccounting Accounting { get; } = accounting;
    public int InFlight => Accounting.InFlight;
    public int MaxInFlight { get; private set; } = ResolveLimit(definition, options);

    internal static int ResolveLimit(EndpointDefinition<T> definition, EndpointPoolOptions options) =>
        definition.MaxInFlight ?? options.DefaultEndpointMaxInFlight ?? int.MaxValue;

    public bool TryGetLatency(out TimeSpan latency) {
        latency = default;
        return Accounting.Signals?.TryGetLatency(out latency) ?? false;
    }

    public void UpdateConfiguration(EndpointDefinition<T> configuration) {
        Volatile.Write(ref _weight, configuration.Weight);
        _isEnabled = configuration.IsEnabled;
        MaxInFlight = ResolveLimit(configuration, options);
    }
}
