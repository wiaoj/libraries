using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Results.AspNetCore.Tests.Unit;

[Collection("ProblemDetailsProjection")]
public sealed class ResultEndpointBindingTests {
    private int _handlerCalls;
    private int _bindingFailuresObserved;
    private const string RequestPath = "/orders/12?units=3";
    private const string ValidJson = """{"quantity":2}""";

    [Theory]
    [InlineData("/orders/not-an-id?units=3", ValidJson, "application/json", HttpStatusCode.BadRequest, true)]
    [InlineData("/orders/12?units=invalid", ValidJson, "application/json", HttpStatusCode.BadRequest, true)]
    [InlineData("/orders/12", ValidJson, "application/json", HttpStatusCode.BadRequest, true)]
    [InlineData(RequestPath, """{"quantity":""", "application/json", HttpStatusCode.BadRequest, false)]
    [InlineData(RequestPath, """{"quantity":"bad"}""", "application/json", HttpStatusCode.BadRequest, false)]
    [InlineData(RequestPath, ValidJson, "text/plain", HttpStatusCode.UnsupportedMediaType, false)]
    public async Task BindingFailuresKeepTheFrameworkResponse(
        string path, string body, string contentType, HttpStatusCode status, bool expectedFilterObservation) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplication app = await CreateAppAsync(useGroup: false, ct);
        using HttpClient client = app.GetTestClient();
        using StringContent content = new(body, Encoding.UTF8, contentType);
        using HttpResponseMessage response = await client.PostAsync(path, content, ct);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(0, this._handlerCalls);
        if(expectedFilterObservation) {
            Assert.Equal(1, this._bindingFailuresObserved);
        }

        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.Equal((int)status, problem.RootElement.GetProperty("status").GetInt32());
        Assert.False(problem.RootElement.TryGetProperty(ResultProblemDetailsExtensions.CodeExtensionKey, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BoundRequestsStillProjectSuccessAndBusinessFailure(bool useGroup) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplication app = await CreateAppAsync(useGroup, ct);
        using HttpClient client = app.GetTestClient();
        using StringContent validBody = new(ValidJson, Encoding.UTF8, "application/json");
        using HttpResponseMessage valid = await client.PostAsync(RequestPath, validBody, ct);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        Assert.Equal("17", await valid.Content.ReadAsStringAsync(ct));

        using StringContent invalidOrder = new("""{"quantity":0}""", Encoding.UTF8, "application/json");
        using HttpResponseMessage invalid = await client.PostAsync(RequestPath, invalidOrder, ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("application/problem+json", invalid.Content.Headers.ContentType?.MediaType);
        using JsonDocument problem = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync(ct));
        Assert.Equal("Order.Quantity", problem.RootElement.GetProperty(ResultProblemDetailsExtensions.CodeExtensionKey).GetString());
        Assert.Equal(2, this._handlerCalls);
        Assert.Equal(0, this._bindingFailuresObserved);
    }

    private async Task<WebApplication> CreateAppAsync(bool useGroup, CancellationToken ct) {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddProblemDetails();
        builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
        WebApplication app = builder.Build();
        app.UseStatusCodePages();

        RouteGroupBuilder group = app.MapGroup("/orders");
        group.AddEndpointFilter(async (context, next) => {
            object? result = await next(context);
            if(context.HttpContext.Response.StatusCode == StatusCodes.Status400BadRequest) {
                Interlocked.Increment(ref this._bindingFailuresObserved);
            }
            return result;
        });

        if(useGroup) {
            group.WithResultFilter();
        }

        RouteHandlerBuilder endpoint = group.MapPost("/{id}", (int id, int units, OrderInput input) => {
            Interlocked.Increment(ref this._handlerCalls);
            return input.Quantity > 0
                ? Result.Success(id + units + input.Quantity)
                : Result.Failure<int>(Error.Validation("Order.Quantity", "Quantity must be positive."));
        });

        if(!useGroup) {
            endpoint.WithResultFilter();
        }

        await app.StartAsync(ct);
        return app;
    }

    public sealed record OrderInput(int Quantity);
}
