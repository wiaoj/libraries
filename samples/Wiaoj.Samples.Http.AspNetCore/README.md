# Wiaoj.Http ASP.NET Core sample

Run with the .NET 11 SDK:

```sh
dotnet run --project samples/Wiaoj.Samples.Http.AspNetCore
```

GET/HEAD `/greeting` selects English or Turkish with a prepared LanguageCatalog, evaluates HttpRepresentation metadata with HandlePreconditions, and applies an explicit ResponseCachePolicy. Matching validators return 304; excluded languages return 406; configured input limits return 431. Cache metadata varies by Accept-Language. The fixed greeting representation uses no response compression; applications that vary encoding must choose appropriate weak or encoding-specific strong validators.

GET/HEAD/PUT `/documents/{id}` demonstrates optimistic concurrency with a process-local, thread-safe store. GET of an absent document returns 404. PUT selects a snapshot or `HttpRepresentation.Missing` and evaluates preconditions before reading the request body. `If-Match:*` cannot create a missing document; `If-None-Match:*` creates only if absent. This sample also chooses to return 428 for writes without either condition.

Run the complete typed client scenario against a temporary loopback Kestrel listener:

```sh
dotnet run --project samples/Wiaoj.Samples.Http.AspNetCore -- --verify
```

[DocumentClient.cs](DocumentClient.cs) constructs `EntityTagCondition` values and uses `request.Headers.SetIfMatch(...)` / `SetIfNoneMatch(...)`. It creates a document, reads its validator, submits two competing updates, verifies one 204 and one 412, and checks that the successful PUT supplies a new validator that agrees with the following GET. Creation returns 201.

The early HTTP decision does not protect the later write by itself. [DemoDocumentStore.cs](DemoDocumentStore.cs) checks the exact selected revision and replaces the bytes under one lock; a competing create or update makes that comparison fail and the endpoint returns 412. The endpoint emits the newly saved ETag only after this operation succeeds. Incoming bytes are saved unchanged and returned unchanged, so the strong ETag describes the stored representation.

The store is an in-memory demonstration, with no persistence across process restarts. An application must supply authorization, transport/body limits, durable storage, and an atomic concurrency check at its persistence boundary, such as a revision predicate in an UPDATE or a transactional compare-and-swap. If it transforms the PUT bytes, it must follow HTTP's validator rules for transformed representations. The library evaluates HTTP conditions; it does not perform that atomic storage operation.
