using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using HttpResult = Microsoft.AspNetCore.Http.IResult;

namespace Wiaoj.Results.AspNetCore.Tests.Unit;

[Collection("ProblemDetailsProjection")]
public sealed class ResultJsonHttpMappingTests {
    [Theory]
    [InlineData(200)]
    [InlineData(201)]
    [InlineData(202)]
    [InlineData(204)]
    [InlineData(207)]
    public async Task TypedSuccessMatchesLegacyHttpContract(int status) {
        await CheckHttpPairAsync(
            () => Result.Success(new Receipt(17)).ToHttpResult(status),
            () => Result.Success(new Receipt(17)).ToJsonHttpResult(
                ResultMappingJsonContext.Default.Receipt, ResultMappingJsonContext.Default.ProblemDetails, status, instance: null),
            (HttpStatusCode)status, status == 204 ? null : "application/json");
    }

    [Fact]
    public async Task BodylessSuccessMatchesLegacyHttpContract() {
        await CheckHttpPairAsync(
            () => Result.Success().ToHttpResult(),
            () => Result.Success().ToJsonHttpResult(ResultMappingJsonContext.Default.ProblemDetails),
            HttpStatusCode.NoContent, expectedMediaType: null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TypedProblemsMatchLegacyProjectionAndWireShape(bool multipleErrors) {
        Error first = Error.Validation("Order.Quantity", "Quantity is required.")
            .WithMetadata("code", "ignored")
            .WithMetadata("inventory", new Inventory("north", 3));
        Result<Receipt> failure = multipleErrors
            ? new List<Error> { first, Error.Validation("Order.Stock", "Stock must be positive.") }
            : first;

        await CheckHttpPairAsync(
            () => failure.ToHttpResult(201, "/order/17"),
            () => failure.ToJsonHttpResult(ResultMappingJsonContext.Default.Receipt,
                ResultMappingJsonContext.Default.ProblemDetails, 201, "/order/17"),
            HttpStatusCode.BadRequest, "application/problem+json");
    }

    [Fact]
    public async Task BodylessFailureMatchesLegacyHttpContract() {
        Result<Success> failure = Error.NotFound("Order.Missing", "Order not found.");
        await CheckHttpPairAsync(
            () => failure.ToHttpResult(),
            () => failure.ToJsonHttpResult(ResultMappingJsonContext.Default.ProblemDetails),
            HttpStatusCode.NotFound, "application/problem+json");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationBeforeWritingDoesNotMutateProblemResponse(bool cancelDuringSerialization) {
        using CancellationTokenSource abort = new();
        DefaultHttpContext context = new() { RequestAborted = abort.Token };
        using MemoryStream body = new();
        context.Response.Body = body;
        Result<Receipt> failure = Error.Validation("Order.Aborted", "Validation canceled.")
            .WithMetadata("abort", new AbortPayload(abort));
        HttpResult response = failure.ToJsonHttpResult(ResultMappingJsonContext.Default.Receipt,
            ResultMappingJsonContext.Default.ProblemDetails);
        if(!cancelDuringSerialization) {
            abort.Cancel();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => response.ExecuteAsync(context));
        Assert.True(abort.IsCancellationRequested);
        Assert.False(context.Response.HasStarted);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Null(context.Response.ContentType);
        Assert.Equal(0, body.Length);
    }

    private static async Task CheckHttpPairAsync(Func<HttpResult> legacy, Func<HttpResult> typed,
        HttpStatusCode expectedStatus, string? expectedMediaType) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using WebApplication app = builder.Build();
        app.MapGet("/legacy", legacy);
        app.MapGet("/typed", typed);
        await app.StartAsync(ct);

        using HttpClient client = app.GetTestClient();
        using HttpResponseMessage oldResponse = await client.GetAsync("/legacy", ct);
        using HttpResponseMessage newResponse = await client.GetAsync("/typed", ct);
        Assert.Equal(expectedStatus, oldResponse.StatusCode);
        Assert.Equal(oldResponse.StatusCode, newResponse.StatusCode);
        Assert.Equal(expectedMediaType, oldResponse.Content.Headers.ContentType?.MediaType);
        Assert.Equal(oldResponse.Content.Headers.ContentType?.MediaType, newResponse.Content.Headers.ContentType?.MediaType);
        string oldBody = await oldResponse.Content.ReadAsStringAsync(ct);
        string newBody = await newResponse.Content.ReadAsStringAsync(ct);
        if(expectedMediaType is null) {
            Assert.Empty(oldBody);
            Assert.Empty(newBody);
            return;
        }

        using JsonDocument oldJson = JsonDocument.Parse(oldBody);
        using JsonDocument newJson = JsonDocument.Parse(newBody);
        Assert.True(JsonElement.DeepEquals(oldJson.RootElement, newJson.RootElement),
            $"Legacy: {oldBody}; typed: {newBody}");
    }

    public sealed record Receipt(int Id);
    public sealed record Inventory(string Warehouse, int Remaining);

    [JsonConverter(typeof(AbortPayloadConverter))]
    public sealed record AbortPayload(CancellationTokenSource Abort);

    public sealed class AbortPayloadConverter : JsonConverter<AbortPayload> {
        public override AbortPayload Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, AbortPayload value, JsonSerializerOptions options) {
            value.Abort.Cancel();
            writer.WriteStringValue("canceled during serialization");
        }
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ResultJsonHttpMappingTests.Receipt))]
[JsonSerializable(typeof(ProblemDetails))]
[JsonSerializable(typeof(ResultProblemViolation[]))]
[JsonSerializable(typeof(ResultJsonHttpMappingTests.Inventory))]
[JsonSerializable(typeof(ResultJsonHttpMappingTests.AbortPayload))]
internal sealed partial class ResultMappingJsonContext : JsonSerializerContext { }
