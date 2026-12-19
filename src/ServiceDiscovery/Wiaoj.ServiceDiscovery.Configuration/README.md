# Wiaoj.ServiceDiscovery.Configuration

Use explicit host/port membership when Kubernetes is not available or required.
The provider serves the same `IServiceEndpointSource` contract and does not
contact a container daemon, resolve DNS ahead of use, or check endpoint health.

```json
{
  "Discovery": {
    "local-preview": { "Endpoints": [{ "Host": "localhost", "Port": 5080 }] },
    "compose-preview": { "Endpoints": [{ "Host": "preview", "Port": 8080 }] },
    "disabled-preview": { "Disabled": true }
  }
}
```

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wiaoj.ServiceDiscovery;

var builder = Host.CreateApplicationBuilder(args);
const string scope = "local-preview";
builder.Services.AddConfiguredServiceDiscovery(scope,
    builder.Configuration.GetSection($"Discovery:{scope}"));
using var host = builder.Build();
await host.StartAsync(stoppingToken);
var source = host.Services.GetRequiredKeyedService<IServiceEndpointSource>(scope);
var view = new ServiceMembershipView();
Task observation = view.ObserveAsync(source, stoppingToken);
// Read view.Read() for each routing decision; cancel and await observation on shutdown.
```

A scope is a case-sensitive DI key. A different scope is not a fallback and
does not share membership. From Docker Compose or Podman Compose, use the
service's DNS name and container port when both containers share the network.
From the host, use the host address and published port. `localhost` in a
container means that container itself.

Typed named options are validated on startup. For an enabled scope, a missing
or null endpoint list, missing fields, invalid addresses or ports, or duplicates
after canonical normalization are errors. At most 1,024 entries are supported
per scope. An empty list with no inherited indexed entries is authoritative
zero. .NET merges array entries by configuration key; a later
`"Endpoints": []` does **not** erase earlier entries. Set `"Disabled": true`
in the later provider to force authoritative zero and ignore inherited
endpoints. Before observation, after stop, or after expiry the view is unknown.

Configuration is read once for each named scope and changes require restart.
The provider periodically renews only the configured set, never learns about
replace/drain, authenticates endpoints, or performs active health checks. Pair
it with routing and health policy in the consuming application if needed.
