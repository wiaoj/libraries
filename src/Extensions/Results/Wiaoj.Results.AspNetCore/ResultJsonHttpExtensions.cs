using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Wiaoj.Results.AspNetCore.Internal;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.Results;
#pragma warning restore IDE0130

/// <summary>Converts results to HTTP responses using explicitly supplied JSON metadata.</summary>
/// <remarks>
/// Supply source-generated metadata in trimmed or Native AOT applications. The problem metadata
/// must resolve the runtime types of extension values, including <see cref="ResultProblemViolation"/>
/// arrays for multi-error results. The adapter does not install a fallback resolver.
/// </remarks>
public static class ResultJsonHttpExtensions {
    private const string ProblemJsonContentType = "application/problem+json";

    /// <summary>Writes a JSON value on success or an RFC 9457 problem on failure.</summary>
    /// <remarks>A successful <see cref="Success"/> marker instead produces an empty 204 response.</remarks>
    public static Microsoft.AspNetCore.Http.IResult ToJsonHttpResult<TValue>(
        this Result<TValue> result,
        JsonTypeInfo<TValue> valueTypeInfo,
        JsonTypeInfo<ProblemDetails> problemTypeInfo) =>
        result.ToJsonHttpResult(valueTypeInfo, problemTypeInfo,
            typeof(TValue) == typeof(Success) ? StatusCodes.Status204NoContent : StatusCodes.Status200OK,
            instance: null);

    /// <summary>
    /// Writes typed JSON with an explicit success status, or a mapped RFC 9457 problem with the provided instance.
    /// </summary>
    /// <remarks>A 204 response or a successful <see cref="Success"/> marker has no body.</remarks>
    public static Microsoft.AspNetCore.Http.IResult ToJsonHttpResult<TValue>(
        this Result<TValue> result,
        JsonTypeInfo<TValue> valueTypeInfo,
        JsonTypeInfo<ProblemDetails> problemTypeInfo,
        int onSuccessStatusCode,
        string? instance) {
        ArgumentNullException.ThrowIfNull(valueTypeInfo);
        ArgumentNullException.ThrowIfNull(problemTypeInfo);

        if(result.IsFailure) {
            return WriteProblem(result.ToTypedProblemDetails(instance), problemTypeInfo);
        }

        if(typeof(TValue) == typeof(Success) || onSuccessStatusCode == StatusCodes.Status204NoContent) {
            return TypedResults.StatusCode(onSuccessStatusCode);
        }

        TValue value = result.Value;
        return value is null
            ? NullPayloadHttpResult.ForStatus(onSuccessStatusCode)
            : TypedResults.Json(value, valueTypeInfo, statusCode: onSuccessStatusCode);
    }

    /// <summary>
    /// Returns an empty 204 response on success or writes an RFC 9457 problem without needing marker metadata.
    /// </summary>
    public static Microsoft.AspNetCore.Http.IResult ToJsonHttpResult(
        this Result<Success> result,
        JsonTypeInfo<ProblemDetails> problemTypeInfo) {
        ArgumentNullException.ThrowIfNull(problemTypeInfo);

        return result.IsSuccess
            ? TypedResults.NoContent()
            : WriteProblem(result.ToTypedProblemDetails(instance: null), problemTypeInfo);
    }

    /// <summary>Writes a non-generic success as 204, or a problem with explicit metadata.</summary>
    public static Microsoft.AspNetCore.Http.IResult ToJsonHttpResult(
        this Result result,
        JsonTypeInfo<ProblemDetails> problemTypeInfo) {
        ArgumentNullException.ThrowIfNull(problemTypeInfo);
        return result.IsSuccess
            ? TypedResults.NoContent()
            : WriteProblem(result.ToTypedProblemDetails(instance: null), problemTypeInfo);
    }

    private static Microsoft.AspNetCore.Http.IResult WriteProblem(
        ProblemDetails problem,
        JsonTypeInfo<ProblemDetails> problemTypeInfo) =>
        new TypedProblemHttpResult(problem, problemTypeInfo);

    private sealed class TypedProblemHttpResult(ProblemDetails problem,
        JsonTypeInfo<ProblemDetails> problemTypeInfo) : Microsoft.AspNetCore.Http.IResult {
        public async Task ExecuteAsync(HttpContext httpContext) {
            ArgumentNullException.ThrowIfNull(httpContext);
            CancellationToken cancellationToken = httpContext.RequestAborted;
            cancellationToken.ThrowIfCancellationRequested();

            // Resolve and serialize the full extension graph before committing the response.
            // A missing runtime shape or a failing converter must not publish half a problem.
            using MemoryStream buffer = new();
            await JsonSerializer.SerializeAsync(buffer, problem, problemTypeInfo, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            HttpResponse response = httpContext.Response;
            response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
            response.ContentType = ProblemJsonContentType;
            buffer.Position = 0;
            await buffer.CopyToAsync(response.Body, cancellationToken).ConfigureAwait(false);
        }
    }
}
