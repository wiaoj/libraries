using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Wiaoj.Results.AspNetCore.Internal;

namespace Wiaoj.Results.AspNetCore.Tests.Unit;

[Trait("Category", "EndpointFilter")]
public sealed class ResultEndpointFilterTests {

    // Reads the ambient projection default through the filter path; same collection as the tests that assign it.
    [Collection("ProblemDetailsProjection")]
    public sealed class TheResultEndpointFilter {
        [Fact]
        public async Task InvokeAsync_WhenEndpointReturnsSuccessfulResult_ConvertsToOkResult() {
            // Arrange
            ResultEndpointFilter filter = new();
            EndpointFilterInvocationContext context = new DefaultEndpointFilterInvocationContext(new DefaultHttpContext());
            EndpointFilterDelegate next = _ => ValueTask.FromResult<object?>(Result.Success(100));

            // Act
            object? result = await filter.InvokeAsync(context, next);

            // Assert
            IValueHttpResult okResult = Assert.IsAssignableFrom<IValueHttpResult>(result);
            Assert.Equal(100, okResult.Value);
            Assert.Equal(StatusCodes.Status200OK, (result as IStatusCodeHttpResult)?.StatusCode);
        }

        [Fact]
        public async Task InvokeAsync_WhenSuccessFactoryReceivesNull_WritesJsonNullWith200() {
            ResultEndpointFilter filter = new();
            DefaultHttpContext http = new();
            using MemoryStream body = new();
            http.Response.Body = body;
            EndpointFilterInvocationContext context = new DefaultEndpointFilterInvocationContext(http);
            EndpointFilterDelegate next = _ => ValueTask.FromResult<object?>(Result.Success<string?>(null));

            Microsoft.AspNetCore.Http.IResult result = Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IResult>(
                await filter.InvokeAsync(context, next));
            await result.ExecuteAsync(http);

            Assert.Equal(StatusCodes.Status200OK, http.Response.StatusCode);
            Assert.Equal("application/json; charset=utf-8", http.Response.ContentType);
            Assert.Equal("null"u8.ToArray(), body.ToArray());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task InvokeAsync_WhenSuccessfulResultHasNoPayload_ConvertsToNoContentResult(bool externalResult) {
            ResultEndpointFilter filter = new();
            EndpointFilterInvocationContext context = new DefaultEndpointFilterInvocationContext(new DefaultHttpContext());
            EndpointFilterDelegate next = _ => ValueTask.FromResult<object?>(
                externalResult ? new ExternalSuccessResult() : Result.Success());

            Assert.IsType<NoContent>(await filter.InvokeAsync(context, next));
        }

        [Fact]
        public async Task InvokeAsync_WhenEndpointReturnsFailedResult_ConvertsToProblemResult() {
            // Arrange
            ResultEndpointFilter filter = new();
            EndpointFilterInvocationContext context = new DefaultEndpointFilterInvocationContext(new DefaultHttpContext());
            EndpointFilterDelegate next = _ => ValueTask.FromResult<object?>(Result.Failure<int>(Error.NotFound("User.NotFound", "User not found.")));

            // Act
            object? result = await filter.InvokeAsync(context, next);

            // Assert
            ProblemHttpResult problemResult = Assert.IsType<ProblemHttpResult>(result);
            Assert.Equal(StatusCodes.Status404NotFound, problemResult.StatusCode);
            Assert.Equal(nameof(ErrorType.NotFound), problemResult.ProblemDetails.Title);
            Assert.Equal(
                "User.NotFound",
                problemResult.ProblemDetails.Extensions[ResultProblemDetailsExtensions.CodeExtensionKey]);
        }

        [Fact]
        public async Task InvokeAsync_WhenEndpointReturnsNonResultObject_PassesThroughUnmodified() {
            // Arrange
            ResultEndpointFilter filter = new();
            EndpointFilterInvocationContext context = new DefaultEndpointFilterInvocationContext(new DefaultHttpContext());
            EndpointFilterDelegate next = _ => ValueTask.FromResult<object?>("plain-string-response");

            // Act
            object? result = await filter.InvokeAsync(context, next);

            // Assert
            Assert.Equal("plain-string-response", result);
        }

        private sealed class ExternalSuccessResult : Wiaoj.Results.IResult {
            public bool IsFailure => false;
            public bool IsSuccess => true;
            public Error FirstError => throw new InvalidOperationException("A successful result has no errors.");
            public IReadOnlyList<Error> Errors => [];
        }
    }
}