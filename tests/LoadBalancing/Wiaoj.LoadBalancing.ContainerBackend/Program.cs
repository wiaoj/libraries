using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

string name = Environment.GetEnvironmentVariable("FIXTURE_BACKEND_NAME") ??
    throw new InvalidOperationException("FIXTURE_BACKEND_NAME is required.");
string key = Environment.GetEnvironmentVariable("FIXTURE_CONTROL_KEY") ??
    throw new InvalidOperationException("FIXTURE_CONTROL_KEY is required.");
string identity = $"{name}:{Guid.CreateVersion7():N}";
int ready = 0;
var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
app.MapGet("/identity", () => identity);
app.MapGet("/ready", () => Volatile.Read(ref ready) == 1 ? Results.Ok() : Results.StatusCode(503));
app.MapGet("/work", () => identity);
app.MapGet("/hold", async (HttpContext context, IHostApplicationLifetime lifetime) => {
    using var cancel = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
    context.Response.ContentType = "text/plain";
    await context.Response.WriteAsync(identity + "|", cancel.Token);
    await context.Response.Body.FlushAsync(cancel.Token);
    await finish.Task.WaitAsync(cancel.Token);
    await context.Response.WriteAsync("done", cancel.Token);
});
app.MapPost("/control/ready", (HttpRequest request) => {
    if(!Authorized(request))
        return Results.NotFound();
    Volatile.Write(ref ready, 1);
    return Results.NoContent();
});
app.MapPost("/control/finish", (HttpRequest request) => {
    if(!Authorized(request))
        return Results.NotFound();
    finish.TrySetResult();
    return Results.NoContent();
});
await app.RunAsync();

bool Authorized(HttpRequest request) =>
    string.Equals(request.Headers["X-Fixture-Key"].ToString(), key, StringComparison.Ordinal);
