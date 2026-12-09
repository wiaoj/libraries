using System.Net;
using System.Text;
using Wiaoj.Http;

namespace Wiaoj.Samples.Http.AspNetCore;

/// <summary>Run the sample with --verify to exercise these typed client requests against loopback Kestrel.</summary>
internal static class DocumentClient {
    public static async Task VerifyAsync(HttpClient client) {
        const string path = "/documents/example";
        using var missing = await client.GetAsync(path);
        Require(missing.StatusCode == HttpStatusCode.NotFound, "Missing document returns 404.");

        using var missingMatch = await PutAsync(client, path, EntityTagCondition.Any, create: false, "missing");
        Require(missingMatch.StatusCode == HttpStatusCode.PreconditionFailed, "If-Match:* cannot create a missing document.");

        // Create only if absent, using the same typed writer as an update.
        using var created = await PutAsync(client, path, EntityTagCondition.Any, create: true, "first");
        Require(created.StatusCode == HttpStatusCode.Created, "If-None-Match:* creates a missing document.");
        var original = created.Headers.ReadEntityTag().GetValueOrThrow();
        using var duplicateCreate = await PutAsync(client, path, EntityTagCondition.Any, create: true, "duplicate");
        Require(duplicateCreate.StatusCode == HttpStatusCode.PreconditionFailed, "Create cannot overwrite an existing document.");

        using var current = await client.GetAsync(path);
        var selected = current.Headers.ReadEntityTag().GetValueOrThrow();
        Require(selected == original, "GET exposes the created revision.");

        // Two clients edit the same revision: exactly one atomic write succeeds.
        var attempts = await Task.WhenAll(
            PutAsync(client, path, EntityTagCondition.Of(selected), create: false, "second-a"),
            PutAsync(client, path, EntityTagCondition.Of(selected), create: false, "second-b"));
        try {
            Require(attempts.Count(r => r.StatusCode == HttpStatusCode.NoContent) == 1, "Exactly one competing update succeeds.");
            Require(attempts.Count(r => r.StatusCode == HttpStatusCode.PreconditionFailed) == 1, "The losing update returns 412.");
            var changed = attempts.Single(r => r.StatusCode == HttpStatusCode.NoContent).Headers.ReadEntityTag().GetValueOrThrow();
            Require(changed != selected, "Successful PUT emits the new persisted validator.");
            using var saved = await client.GetAsync(path);
            Require(saved.Headers.ReadEntityTag().Value == changed, "GET observes the new revision.");
            string text = await saved.Content.ReadAsStringAsync();
            Require(text is "second-a" or "second-b", "The winning bytes were saved.");
        } finally { foreach(var response in attempts) response.Dispose(); }
        Console.WriteLine("Optimistic concurrency verified: missing/create, competing If-Match updates, 412, and new validators.");
    }

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, string path, EntityTagCondition condition, bool create, string text) {
        using var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text)) };
        if(create) request.Headers.SetIfNoneMatch(condition);
        else request.Headers.SetIfMatch(condition);
        return await client.SendAsync(request);
    }

    private static void Require(bool condition, string message) {
        if(!condition) throw new InvalidOperationException(message);
    }
}
