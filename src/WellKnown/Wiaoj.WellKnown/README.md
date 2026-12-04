# Wiaoj.WellKnown

The transport-neutral core for well-known OAuth metadata: RFC 8414 and RFC 9728 document contracts, metadata URI derivation, and the shared dependency-injection builder.

`services.AddWellKnown()` is inert: it does not register an HTTP client, authenticate requests, or map endpoints. Add the package for the host's role:

- `Wiaoj.WellKnown.Discovery` to fetch metadata from a service, a worker, or a CLI. It uses the neutral core and adds no ASP.NET Core runtime requirement.
- `Wiaoj.WellKnown.AspNetCore` to publish metadata or `security.txt` from an ASP.NET Core app. It depends on the neutral core, not the discovery client.
- `Wiaoj.WellKnown.JwtBearer` for automatic protected resource metadata in ASP.NET Core JWT Bearer challenges.

If an existing ASP.NET Core application used the older `Wiaoj.WellKnown` package to publish documents, change its package reference to `Wiaoj.WellKnown.AspNetCore` and rebuild it. The existing registration, mapping, and challenge helper calls retain their namespaces and signatures. Do not add an ASP.NET Core package to a client just to share metadata or the builder.
