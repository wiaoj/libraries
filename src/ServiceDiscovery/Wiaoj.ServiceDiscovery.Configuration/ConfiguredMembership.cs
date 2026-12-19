using System.Collections.Immutable;
using Microsoft.Extensions.Options;

namespace Wiaoj.ServiceDiscovery.Configuration;

internal static class ConfiguredMembership {
    private const int MaxEndpoints = 1024;

    internal static ImmutableArray<ServiceEndpoint> Create(string scope, ConfiguredServiceDiscoveryOptions options) {
        if(!TryCreate(options, out var endpoints, out string? failure))
            throw new OptionsValidationException(scope, typeof(ConfiguredServiceDiscoveryOptions), [failure!]);
        return endpoints;
    }

    internal static bool TryCreate(ConfiguredServiceDiscoveryOptions options,
            out ImmutableArray<ServiceEndpoint> endpoints, out string? failure) {
        if(options.Disabled) {
            endpoints = [];
            failure = null;
            return true;
        }

        endpoints = default;
        if(options.Endpoints is not { } entries) {
            failure = "Endpoints must be present; use an empty array to declare zero members.";
            return false;
        }

        if(entries.Length > MaxEndpoints) {
            failure = $"Endpoints must contain at most {MaxEndpoints} members.";
            return false;
        }

        HashSet<ServiceEndpoint> unique = new(entries.Length);
        for(int i = 0; i < entries.Length; i++) {
            if(entries[i] is not { Host: { } host, Port: { } port }) {
                failure = $"Endpoints[{i}] requires Host and Port.";
                return false;
            }

            try {
                if(!unique.Add(new(host, port))) {
                    failure = $"Endpoints[{i}] duplicates a canonical host and port.";
                    return false;
                }
            }
            catch(ArgumentException) {
                failure = $"Endpoints[{i}] must contain a valid hostname or IP address and a port from 1 to 65535.";
                return false;
            }
        }

        endpoints = unique.OrderBy(x => x.Host, StringComparer.Ordinal).ThenBy(x => x.Port).ToImmutableArray();
        failure = null;
        return true;
    }
}

internal sealed class ConfiguredMembershipValidator : IValidateOptions<ConfiguredServiceDiscoveryOptions> {
    public ValidateOptionsResult Validate(string? name, ConfiguredServiceDiscoveryOptions options) =>
        ConfiguredMembership.TryCreate(options, out _, out string? failure)
            ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failure!);
}
