namespace Wiaoj.Resilience.Http.Internal;

internal delegate ValueTask<HttpResponseMessage> HttpPipelineDelegate(
    HttpRequestMessage request,
    CancellationToken cancellationToken);