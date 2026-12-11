# Wiaoj.Http examples

Run with the .NET 11 SDK:

```sh
dotnet run --project samples/Wiaoj.Samples.Http
```

The public API sample demonstrates full Cache-Control reading/editing, tolerant Link recovery diagnostics, language negotiation, typed outgoing Accept-Language construction, ordered and canonical queries, and GET versus QUERY preconditions. Encoded query input excludes `?`; literal `+` is preserved as data. No network requests are sent.
