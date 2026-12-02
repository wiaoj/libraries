# Wiaoj.Http parser examples

Open `Wiaoj.Libs.slnx` in Visual Studio. In **Solution Explorer**, right-click **samples → Wiaoj.Samples.Http** and choose **Set as Startup Project**. Open `Program.cs`, place a breakpoint on a `Show…` call with **F9**, then **F5** to start debugging and **F11** to step inside. Edit the input literals near the top to explore other cases.

From the repository root (.NET 11 SDK and .NET 10 runtime):

```powershell
dotnet run --project samples/Wiaoj.Samples.Http
```

The default Debug run prints an unquoted stale cache duration, strict Link rejection with tolerant recovery, `tr-TR` negotiation, deduplicated Vary fields, a weak ETag, ordered and canonical query strings, and different matching `If-None-Match` outcomes: `NotModified` for GET/HEAD and `PreconditionFailed` for QUERY.

Each example uses real public APIs with input limits. The query input is the component without the leading `?`; canonical sorting is a distinct policy, not a shared-cache key. The conditional example covers only the decision for an already selected representation. No example sends requests or saves input.
