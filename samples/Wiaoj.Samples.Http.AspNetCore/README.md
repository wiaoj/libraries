# Wiaoj.Http ASP.NET Core sample

Run with the .NET 11 SDK:

```sh
dotnet run --project samples/Wiaoj.Samples.Http.AspNetCore
```

GET/HEAD `/greeting` selects English or Turkish with a prepared LanguageCatalog, evaluates HttpRepresentation metadata with HandlePreconditions, and applies an explicit ResponseCachePolicy. Matching validators return 304; excluded languages return 406; configured input limits return 431. Cache metadata varies by Accept-Language. The fixed greeting representation uses no response compression; applications that vary encoding must choose appropriate weak or encoding-specific strong validators.
