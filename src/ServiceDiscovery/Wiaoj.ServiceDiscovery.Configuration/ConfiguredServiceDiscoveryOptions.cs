namespace Wiaoj.ServiceDiscovery.Configuration;

/// <summary>The complete, explicitly configured membership of one logical service.</summary>
public sealed class ConfiguredServiceDiscoveryOptions {
    /// <summary>Force an authoritative empty membership and ignore inherited endpoint configuration.</summary>
    public bool Disabled { get; set; }

    /// <summary>Required when not disabled. An explicitly empty array means the service has no configured endpoints.</summary>
    public ConfiguredServiceEndpointOptions?[]? Endpoints { get; set; }
}

/// <summary>One explicitly configured DNS hostname or IP address and its connection port.</summary>
public sealed class ConfiguredServiceEndpointOptions {
    /// <summary>The hostname or unscoped IP address, without URL syntax.</summary>
    public string? Host { get; set; }

    /// <summary>The connection port as seen from the consumer process or container.</summary>
    public int? Port { get; set; }
}
