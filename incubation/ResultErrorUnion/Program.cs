using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Incubation.ResultErrorUnion;
using Wiaoj.Results;
using Wiaoj.Results.AspNetCore;

int checks = 0;

Require(!NotFound.TryCreate("CatalogItem", " ", out _), "empty resource ID rejected");
Require(!NotFound.TryCreate(null, "item-42", out _), "null resource type rejected");
if(!NotFound.TryCreate("CatalogItem", "item-42", out var missing))
    throw new InvalidOperationException("A valid resource identity must construct.");
BuiltInError notFound = missing;
Require(Describe(notFound) == "not-found:CatalogItem:item-42", "typed not-found fields");
await CompareHttp(notFound, Error.NotFoundById("CatalogItem", "item-42"), 404,
    "CatalogItem.NotFound", "CatalogItem with id 'item-42' was not found.");

ValidationIssue?[] issues = [new("email", "format"), new("quantity", "positive")];
Require(!Validation.TryCreate("Input.Invalid", "Fix the input.", [], out _), "empty issue list rejected");
Require(!Validation.TryCreate("Input.Invalid", "Fix the input.", [null], out _), "null issue rejected");
Require(!Validation.TryCreate("Input.Invalid", "Fix the input.", [new("email", " ")], out _), "blank rule rejected");
Require(!Validation.TryCreate(" ", "Fix the input.", issues, out _), "invalid legacy code rejected");
if(!Validation.TryCreate("Input.Invalid", "Fix the input.", issues, out var invalid))
    throw new InvalidOperationException("A valid issue list must construct.");
BuiltInError validation = invalid;
issues[0] = new("different", "different");
Require(Describe(validation) == "validation:email/format,quantity/positive", "typed rules and copy");
await CompareHttp(validation, Error.Validation("Input.Invalid", "Fix the input."), 400,
    "Input.Invalid", "Fix the input.");

Error manual = Error.NotFound("Catalog.Missing", "Selected item is missing.")
    .WithCause(new InvalidOperationException("Diagnostics only"))
    .WithMetadata("retryable", false)
    .WithMetadata("code", "not-the-public-code");
Require(!LegacyError.TryWrap(default, out _), "raw default rejected");
Require(!LegacyError.TryWrap(Error.None, out _), "no-error sentinel rejected");
if(!LegacyError.TryWrap(manual, out var fallback))
    throw new InvalidOperationException("An admissible existing error must wrap.");
BuiltInError legacy = fallback;
Require(Describe(legacy) == "legacy:Catalog.Missing", "legacy data never inferred");
Require(ReferenceEquals(manual.Cause, legacy.ToLegacy().Cause), "legacy cause retained in-process");
Require(ReferenceEquals(manual.Metadata, legacy.ToLegacy().Metadata), "legacy metadata retained without new semantics");
await CompareHttp(legacy, manual, 404, "Catalog.Missing", "Selected item is missing.");

Error custom = Error.Custom(new ErrorType("ApplicationSpecial"), "App.Custom", "Existing custom category.");
if(!LegacyError.TryWrap(custom, out var customCase))
    throw new InvalidOperationException("An existing custom category must wrap.");
BuiltInError legacyCustom = customCase;
Require(legacyCustom.ToLegacy().Type == custom.Type, "custom category preserved");
Require(!ErrorTypeHttpMapper.TryMap(legacyCustom.ToLegacy().Type, out _), "existing custom mapping policy unchanged");

BuiltInError uninitialized = default;
Require(Describe(uninitialized) == "uninitialized", "explicit zero-state switch arm");
await CompareHttp(uninitialized, Error.Uninitialized, 500, "Result.Uninitialized",
    "The result is in an uninitialized default state.");

Console.WriteLine($"PASS BuiltInError: {checks} checks.");

void Require(bool condition, string name) {
    if(!condition) throw new InvalidOperationException($"Check failed: {name}.");
    checks++;
}

async Task CompareHttp(BuiltInError typed, Error prior, int expectedStatus, string expectedCode, string expectedDetail) {
    Error bridged = typed.ToLegacy();
    Require(bridged == prior, $"legacy Error equality for {expectedCode}");
    ProblemDetailsProjection policy = new() { TypeNamespace = "https://errors.example.test" };
    const string instance = "/resources/item-42";
    var baseline = await ExecuteHttp(prior.ToProblemDetails(instance, policy));
    var candidate = await ExecuteHttp(bridged.ToProblemDetails(instance, policy));
    Require(candidate == baseline, $"unchanged full HTTP response for {expectedCode}");
    Require(candidate.Status == expectedStatus && candidate.ContentType == "application/problem+json",
        $"status and content type for {expectedCode}");
    using JsonDocument json = JsonDocument.Parse(candidate.Body);
    JsonElement body = json.RootElement;
    Require(body.GetProperty("status").GetInt32() == expectedStatus &&
        body.GetProperty("code").GetString() == expectedCode &&
        body.GetProperty("detail").GetString() == expectedDetail &&
        body.GetProperty("title").GetString() == prior.Type.Name &&
        body.GetProperty("type").GetString() == $"https://errors.example.test/{expectedCode}" &&
        body.GetProperty("instance").GetString() == instance,
        $"ProblemDetails identity and payload for {expectedCode}");
    Require(!body.TryGetProperty("issues", out _) && !body.TryGetProperty("resourceId", out _) &&
        !body.TryGetProperty("cause", out _), $"new internal fields not leaked for {expectedCode}");
    if(prior.Metadata?.ContainsKey("retryable") == true) {
        Require(body.GetProperty("retryable").ValueKind == JsonValueKind.False,
            "known legacy metadata extension retained");
        Require(!candidate.Body.Contains("Diagnostics only", StringComparison.Ordinal), "cause message not serialized");
    }
}

static async Task<(int Status, string? ContentType, string Body)> ExecuteHttp(ProblemDetails problem) {
    await using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
    await using var stream = new MemoryStream();
    var context = new DefaultHttpContext { RequestServices = services };
    context.Response.Body = stream;
    await Microsoft.AspNetCore.Http.Results.Problem(problem).ExecuteAsync(context);
    stream.Position = 0;
    using var reader = new StreamReader(stream);
    return (context.Response.StatusCode, context.Response.ContentType, await reader.ReadToEndAsync());
}

static string Describe(BuiltInError error) => error switch {
    NotFound missing => $"not-found:{missing.ResourceType}:{missing.ResourceId}",
    Validation invalid => "validation:" + string.Join(",", invalid.Issues.Select(issue => $"{issue.Field}/{issue.Rule}")),
    LegacyError legacy => $"legacy:{legacy.Value.Code}",
    null => "uninitialized",
};
