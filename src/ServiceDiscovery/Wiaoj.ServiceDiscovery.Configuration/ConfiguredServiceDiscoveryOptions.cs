namespace Wiaoj.ServiceDiscovery.Configuration;

/// <summary>The complete, explicitly configured membership of one logical service.</summary>
public sealed class ConfiguredServiceDiscoveryOptions {
    /// <summary>Force an authoritative empty membership and ignore inherited endpoint configuration.</summary>
    public bool Disabled { get; set; }

    /// <summary>Required when not disabled. An explicitly empty array means the service has no configured endpoints.</summary>
    public ConfiguredServiceEndpointOptions?[]? Endpoints { get; set; }
}

