namespace Wiaoj.ServiceDiscovery.Configuration;

/// <summary>One explicitly configured DNS hostname or IP address and its connection port.</summary>
public sealed class ConfiguredServiceEndpointOptions {
    /// <summary>The hostname or unscoped IP address, without URL syntax.</summary>
    public string? Host { get; set; }

    /// <summary>The connection port as seen from the consumer process or container.</summary>
    public int? Port { get; set; }
}
