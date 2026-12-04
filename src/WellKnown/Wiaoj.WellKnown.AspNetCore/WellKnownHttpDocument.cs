using Microsoft.AspNetCore.Http;
using System.Globalization;

namespace Wiaoj.WellKnown;

/// <summary>Writes a completed metadata document to an ASP.NET Core response.</summary>
internal static class WellKnownHttpDocument {
    /// <summary>Writes <paramref name="body"/> as a 200 <c>application/json</c> response cached for <paramref name="cacheDuration"/>.</summary>
    public static Task WriteAsync(HttpContext context, byte[] body, TimeSpan cacheDuration) {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/json";
        context.Response.Headers.CacheControl = cacheDuration > TimeSpan.Zero
            ? $"public, max-age={((long)cacheDuration.TotalSeconds).ToString(CultureInfo.InvariantCulture)}"
            : "no-cache";

        // Buffered: a metadata document is a few hundred bytes, and the length can then be sent.
        context.Response.ContentLength = body.Length;
        return context.Response.Body.WriteAsync(body, context.RequestAborted).AsTask();
    }
}
