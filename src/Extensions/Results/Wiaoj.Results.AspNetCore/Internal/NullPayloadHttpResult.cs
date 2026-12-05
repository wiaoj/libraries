using Microsoft.AspNetCore.Http;

namespace Wiaoj.Results.AspNetCore.Internal;

// TypedResults.Ok/Json skip writing when the value is null. An explicit Result success
// carrying null has a JSON payload, not an absent payload.
internal sealed class NullPayloadHttpResult(int statusCode) : Microsoft.AspNetCore.Http.IResult, IStatusCodeHttpResult {
    private static readonly byte[] JsonNull = "null"u8.ToArray();
    private static readonly NullPayloadHttpResult Ok = new(StatusCodes.Status200OK);

    int? IStatusCodeHttpResult.StatusCode => statusCode;

    internal static Microsoft.AspNetCore.Http.IResult ForStatus(int statusCode) =>
        statusCode == StatusCodes.Status200OK ? Ok : new NullPayloadHttpResult(statusCode);

    internal static Microsoft.AspNetCore.Http.IResult OkWithPayload<TValue>(TValue value) =>
        value is null ? Ok : TypedResults.Ok(value);

    public async Task ExecuteAsync(HttpContext context) {
        ArgumentNullException.ThrowIfNull(context);
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        try {
            await context.Response.Body.WriteAsync(JsonNull.AsMemory(), context.RequestAborted).ConfigureAwait(false);
        }
        catch(OperationCanceledException) when(context.RequestAborted.IsCancellationRequested) {
            // Same disconnected-request treatment as the framework's default JSON writer.
        }
    }
}
