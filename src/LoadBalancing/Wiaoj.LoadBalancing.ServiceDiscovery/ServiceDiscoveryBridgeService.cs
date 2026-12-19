using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wiaoj.Preconditions;
using Wiaoj.ServiceDiscovery;

namespace Wiaoj.LoadBalancing.ServiceDiscovery;
/// <summary>Keeps a discovery subscription applied to a bridge for the lifetime of the host.</summary>
/// <remarks>
/// Every reconnect increments the incarnation, so late deliveries from the previous subscription are fenced.
/// A failed or ended subscription is replaced after <see cref="ReconnectDelay"/>.
/// </remarks>
public sealed class ServiceDiscoveryBridgeService<TEndpoint> : BackgroundService {
    private readonly ServiceDiscoveryEndpointPoolBridge<TEndpoint> _bridge;
    private readonly IServiceEndpointSource _source;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;

    /// <summary>Creates the hosted loop.</summary>
    /// <param name="bridge">The bridge that applies observations.</param>
    /// <param name="source">The discovery subscription to consume.</param>
    /// <param name="timeProvider">Used for the reconnect delay.</param>
    /// <param name="logger">Reports ordinary completion at Debug and failures at Warning.</param>
    /// <param name="reconnectDelay">Pause before a new subscription; one second when null.</param>
    public ServiceDiscoveryBridgeService(
        ServiceDiscoveryEndpointPoolBridge<TEndpoint> bridge,
        IServiceEndpointSource source,
        TimeProvider timeProvider,
        ILogger<ServiceDiscoveryBridgeService<TEndpoint>> logger,
        TimeSpan? reconnectDelay = null) {
        Preca.ThrowIfNull(bridge);
        Preca.ThrowIfNull(source);
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(logger);
        if(reconnectDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(reconnectDelay));

        this._bridge = bridge;
        this._source = source;
        this._timeProvider = timeProvider;
        this._logger = logger;
        this.ReconnectDelay = reconnectDelay ?? TimeSpan.FromSeconds(1);
    }

    /// <summary>Pause before a new subscription.</summary>
    public TimeSpan ReconnectDelay { get; }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        long incarnation = 0;
        while(!stoppingToken.IsCancellationRequested) {
            try {
                await this._bridge.RunAsync(this._source, ++incarnation, stoppingToken).ConfigureAwait(false);
                ServiceDiscoveryBridgeLogs.SubscriptionEnded(this._logger);
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) {
                break;
            }
            catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) {
                ServiceDiscoveryBridgeLogs.SubscriptionFailed(this._logger, error);
            }

            try {
                await Task.Delay(this.ReconnectDelay, this._timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch(OperationCanceledException) {
                break;
            }
        }
    }
}
