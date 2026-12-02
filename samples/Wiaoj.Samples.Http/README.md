# Wiaoj.Http parser playground

Run this console sample from the repository root with the .NET 11 SDK and the .NET 10 runtime:

```powershell
dotnet run --project samples/Wiaoj.Samples.Http
```

You can also open `Wiaoj.Libs.slnx` in Visual Studio and start `Wiaoj.Samples.Http` from the samples folder. Choose a number, then enter a header value or query string. Press **Enter** to use that example's preset and **0** to quit.

Run all presets, or send one custom input line without the menu:

```powershell
dotnet run --project samples/Wiaoj.Samples.Http -- --presets
'public, max-age=60, stale-if-error="120"' | dotnet run --project samples/Wiaoj.Samples.Http -- --stdin cache
'?z=2&flag&a=hello+world&empty=' | dotnet run --project samples/Wiaoj.Samples.Http -- --stdin query
```

- **Cache-Control:** Compare parsed output with the typed policy. Quoted durations are accepted and emitted as decimal tokens; unknown directives can prevent typed projection.
- **Link:** Compare strict and tolerant parsing and see counts for skipped items and parameters. No link is followed.
- **Accept-Language:** View the ordered preferences and which of three fixed languages the negotiator selects. The parser skips malformed entries; a successful empty result does not validate them.
- **Vary and ETag:** See normalized Vary fields and strict single-ETag diagnostics.
- **Query:** Compare order-preserving RFC 3986 query parsing with canonical sorting. The console strips an optional leading `?` before passing the query component to the parser. Key-only and empty values remain distinct. A literal `+` is not form-urlencoded space. Canonicalization is an explicit policy, not a wire-preserving reprint or a shared-cache key.
- **Conditional evaluation:** Try an `If-None-Match` value against a fixed selected ETag. A match shows `NotModified` for GET/HEAD and `PreconditionFailed` for QUERY. This demonstrates only the evaluator decision, not a QUERY endpoint, cache, or authorization pipeline.

Piped runs exit with 1 if the example rejects the input (the Link example uses strict acceptance for this decision) and 2 for invalid command arguments. Inputs are capped at 4,096 characters and parsers enforce at most 32 items. The sample prints to the console only and does not send requests or save input.
