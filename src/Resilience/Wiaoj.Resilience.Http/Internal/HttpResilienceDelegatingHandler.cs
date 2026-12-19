namespace Wiaoj.Resilience.Http.Internal;

internal sealed class HttpResilienceDelegatingHandler : DelegatingHandler {
    private readonly HttpPipelineDelegate _pipeline;

    internal int RetryOwnerCount { get; }

    public HttpResilienceDelegatingHandler(
        IReadOnlyList<Func<HttpPipelineDelegate, HttpPipelineDelegate>> middlewares,
        int retryOwnerCount) {
        Preca.ThrowIfNull(middlewares);

        HttpPipelineDelegate current = this.SendCoreAsync;
        for(int i = middlewares.Count - 1; i >= 0; i--) {
            current = middlewares[i](current);
        }

        this._pipeline = current;
        this.RetryOwnerCount = retryOwnerCount;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
        return this._pipeline(request, cancellationToken).AsTask();
    }

    private ValueTask<HttpResponseMessage> SendCoreAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
        return new ValueTask<HttpResponseMessage>(base.SendAsync(request, cancellationToken));
    }
}