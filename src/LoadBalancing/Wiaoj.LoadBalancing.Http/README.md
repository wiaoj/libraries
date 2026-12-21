# Wiaoj.LoadBalancing.Http

The async HTTP adapter for a host-owned `ILoadBalancer<Uri>`. It selects a
configured backend, forwards the request using the supplied inner handler,
and restores the caller's original `RequestUri`. The selected endpoint ID is
local diagnostics, not a receipt or transmitted HTTP header.

The default lease covers request initiation through response headers. Set
`LoadBalancedHttpOptions.HoldLeaseThroughResponseBody` to include buffering
and reads through EOF, or terminal disposal after active work settles. A
resumable body read failure or cancellation does not by itself release
capacity; resume the stream or dispose the response.

Configure the real HTTP transport explicitly: the adapter is not an egress
or TLS policy, and underlying redirects can change routing. It does not add
retries or quotas. See the [family HTTP recipe](../README.md#use-the-http-adapter)
and [local two-backend example](../README.md#two-owned-backends-opt-in-integration-recipe).
This project is outside the release train.

## Admission paths

`AddLoadBalancedHandler` uses the synchronous selector. `AddLoadBalancedAsyncHandler`
uses the asynchronous capacity path and the `LoadBalancingExecutor`, so a pool that
requires external capacity can be consumed through HTTP. The executor path supports
`LoadBalancedHttpOptions.AdmissionTimeout` and `RetryPolicy`; the retry policy is the
single LoadBalancing retry owner for that client. Only GET, HEAD and OPTIONS results
are replay-safe, so a policy cannot retry a write with an unknown outcome.
`HoldLeaseThroughResponseBody` remains a synchronous-path option because the
executor releases its lease when the operation returns.

When `RequireSingleWiaojRetryOwner` is enabled, the Resilience HTTP guard counts
both its own retry layers and the LoadBalancing handler's declared owner count.
Composing both owners is rejected before dispatch.

## One unkeyed backend pool

If the app has one default HTTP pool, use `AddPool<Uri>` and
`AddLoadBalancedHandler()` rather than giving the pool a key. For example,
with two operator-configured backend URIs `firstAddress` and `secondAddress`:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;

services.AddLoadBalancing(lb =>
    lb.AddPool<Uri>(
        [new(EndpointId.From("catalog-a"), firstAddress), new(EndpointId.From("catalog-b"), secondAddress)],
        _ => new RoundRobinPolicy<Uri>()));

services.AddHttpClient("catalog", client => client.BaseAddress = new Uri("http://catalog.invalid/"))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false
    })
    .AddLoadBalancedHandler();
```

The parameterless overload resolves only the unkeyed `ILoadBalancer<Uri>`;
it does not fall back to a keyed pool. For multiple independent URI pools,
use the keyed registration below.

## Named `HttpClient` with a keyed backend pool

The host can compose the adapter with `IHttpClientFactory`; a second client
package is not needed. Use a host with `AddHttpClient` available, reference
`Wiaoj.LoadBalancing` as well as this adapter, and supply two absolute,
operator-configured backend URIs as `firstAddress` and `secondAddress`.
The factory creates a fresh delegating handler for each handler pipeline;
the keyed selector and its accounting are shared within the service provider.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;

const string clientName = "catalog";
const string poolKey = "catalog-backends";

services.AddLoadBalancing(lb =>
    lb.AddKeyedPool<Uri>(
        poolKey,
        [new(EndpointId.From("catalog-a"), firstAddress), new(EndpointId.From("catalog-b"), secondAddress)],
        _ => new RoundRobinPolicy<Uri>()));

services.AddHttpClient(clientName, client => client.BaseAddress = new Uri("http://catalog.invalid/"))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false
    })
    .AddLoadBalancedHandler(poolKey);

// In a consumer with an injected IHttpClientFactory:
using var client = httpClientFactory.CreateClient(clientName);
string items = await client.GetStringAsync("items", cancellationToken);
```

To keep the lease through the response body or to supply a context factory,
use `.AddLoadBalancedHandler(poolKey, new LoadBalancedHttpOptions { HoldLeaseThroughResponseBody = true })`
(or specify `ContextFactory` in the same options). A missing pool key fails
when the client pipeline is created.

The logical base address lets `HttpClient` resolve relative paths before the
adapter replaces the destination. It is not a fallback backend. Configure
redirects, credentials, cookies, proxies and deadlines at the host; do not
treat the DI key as a security or network policy. The
[named-client integration test](../../../tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Integration/Configuration/NamedHttpClientTests.cs)
runs the same registration against two loopback backends.

## Enforce outbound network policy on the selected backend

To use [Wiaoj.Net](../../Net/Wiaoj.Net/README.md), reference it in the
**host application**. The HTTP adapter does not depend on it. Keep the
keyed pool above and replace the `AddHttpClient` registration with this
one. For this example, the two operator-configured backend addresses are
`https://catalog-a.example.com/` and `https://catalog-b.example.com/`;
replace both addresses and allowed host names with your own.

```csharp
using Wiaoj.Net;

// Use this registration instead of the AddHttpClient chain above.
services.AddHttpClient(clientName, client => client.BaseAddress = new Uri("http://catalog.invalid/"))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false
    })
    .AddLoadBalancedHandler(poolKey)
    .AddOutboundNetworkPolicy(OutboundNetworkPolicy.PublicOnly with {
        AllowedHosts = new HashSet<string> { "catalog-a.example.com", "catalog-b.example.com" },
        AllowedPorts = new HashSet<int> { 443 }
    });
```

Load Balancing selects a backend and rewrites the request URI before
the transport runs. When opening a connection, Wiaoj.Net checks that
backend's host and port, resolves its host name, and connects only to a
permitted IP address. The logical `catalog.invalid` address is not a
connection target. TLS still validates the selected backend's HTTPS
host. Redirects are disabled so the transport does not follow a response
to a different destination on its own.

`PublicOnly` does not permit loopback or private networks by default,
so do not reuse this policy unchanged with the loopback test above. For
private backends, explicitly allow only the trusted networks you need.
This registration covers this client, not separately configured
readiness clients, and does not retry a rejected connection on a
different backend.
