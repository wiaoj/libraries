# Wiaoj.WellKnown.DependencyInjection

The small shared composition contract for the WellKnown packages. `services.AddWellKnown()` returns a builder over the same service collection without registering or enabling anything. Install Discovery for `AddDiscovery()`, or the server package for `AddOAuthProtectedResource(...)`; endpoint mapping remains explicit.

The assembly uses the dependency-injection abstractions supplied by .NET 11 and depends only on Wiaoj.Preconditions. It owns neither metadata models nor HTTP. The shared contract lets both packages extend the same builder without making Discovery depend on ASP.NET Core or making server-only hosts install Discovery.
