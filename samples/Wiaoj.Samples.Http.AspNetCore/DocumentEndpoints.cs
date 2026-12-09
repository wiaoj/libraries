using Wiaoj.Http;
using Wiaoj.Http.AspNetCore;

namespace Wiaoj.Samples.Http.AspNetCore;

internal static class DocumentEndpoints {
    private static readonly ResponseCachePolicy NoStore = new() { CacheControl = CacheControl.NeverStore };

    public static void MapDocuments(this WebApplication app, DemoDocumentStore store, HttpPreconditionOptions options) {
        app.MapMethods("/documents/{id}", [HttpMethods.Get, HttpMethods.Head], (HttpContext context, string id) => {
            var selected = store.Read(id);
            // Ordinary routing/resource errors precede conditional evaluation on a read.
            if(selected is null) return Results.NotFound();
            if(context.HandlePreconditions(selected.Representation, NoStore, options).IsHandled) return Results.Empty;
            return Results.Bytes(selected.Content, "application/octet-stream");
        });
        app.MapPut("/documents/{id}", (HttpContext context, string id) => PutAsync(context, id, store, options));
    }

    internal static async Task<IResult> PutAsync(HttpContext context, string id, DemoDocumentStore store, HttpPreconditionOptions options) {
        // In a real application, route and authorize before selecting this snapshot.
        var selected = store.Read(id);
        var representation = selected?.Representation ?? HttpRepresentation.Missing;
        // Early stale/missing If-Match failures stop before reading the body or mutating state.
        if(context.HandlePreconditions(representation, options: options).IsHandled) return Results.Empty;

        // This sample chooses to require a write condition; the HTTP library does not impose this policy.
        var conditions = context.Request.Headers.ReadPreconditions();
        if(conditions.GetCount(PreconditionHeader.IfMatch) == 0 && conditions.GetCount(PreconditionHeader.IfNoneMatch) == 0)
            return Results.StatusCode(StatusCodes.Status428PreconditionRequired);

        using var body = new MemoryStream();
        await context.Request.Body.CopyToAsync(body, context.RequestAborted);
        // The HTTP decision is advisory until persistence checks the same revision atomically.
        // This also detects a competing create when the selected representation was Missing.
        if(!store.TryWrite(id, selected?.Revision, body.ToArray(), out var saved)) {
            context.Response.Headers.SetCacheControl(CacheControl.NeverStore);
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed);
        }

        // PUT continuation does not stamp the selected validator. Emit the NEW persisted revision.
        // Bytes are saved unchanged, so the strong validator describes exactly the saved representation.
        context.Response.Headers.SetEntityTag(saved.Tag);
        context.Response.Headers.SetCacheControl(CacheControl.NeverStore);
        if(selected is null) {
            context.Response.Headers.Location = context.Request.PathBase.Add(context.Request.Path).ToUriComponent();
            return Results.StatusCode(StatusCodes.Status201Created);
        }
        return Results.NoContent();
    }
}
