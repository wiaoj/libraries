# Wiaoj.Modulith.AspNetCore

Adds ASP.NET Core web module orchestration to Wiaoj.Modulith. Register modules
with AddModulith, then call AddModulithAspNetCore on the service collection.
After building the WebApplication, await UseModulithAsync before running it so
web modules can configure middleware and endpoints.

For a generic host without ASP.NET Core, use Wiaoj.Modulith alone.
