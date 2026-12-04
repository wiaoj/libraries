using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Runtime.CompilerServices;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing.Http;

/// <summary>Routes requests to configured HTTP backends; leases end at headers by default.</summary>
public sealed class LoadBalancedHttpMessageHandler : DelegatingHandler {
    private readonly ILoadBalancer<Uri> _loadBalancer;
    private readonly LoadBalancedHttpOptions _options;
    private readonly ILogger _logger;

    public LoadBalancedHttpMessageHandler(ILoadBalancer<Uri> loadBalancer)
        : this(loadBalancer, LoadBalancedHttpOptions.Default) {
    }

    public LoadBalancedHttpMessageHandler(
        ILoadBalancer<Uri> loadBalancer,
        LoadBalancedHttpOptions options)
        : this(loadBalancer, options, NullLogger.Instance) {
    }

    /// <summary>Creates a handler that emits bounded diagnostic logs through the supplied factory.</summary>
    public LoadBalancedHttpMessageHandler(ILoadBalancer<Uri> loadBalancer, LoadBalancedHttpOptions options,
        ILoggerFactory loggerFactory)
        : this(loadBalancer, options, GetLogger(loggerFactory)) {
    }

    private static ILogger GetLogger(ILoggerFactory loggerFactory) {
        Preca.ThrowIfNull(loggerFactory);
        return LoadBalancedHttpTelemetry.Logger(loggerFactory);
    }

    private LoadBalancedHttpMessageHandler(ILoadBalancer<Uri> loadBalancer, LoadBalancedHttpOptions options, ILogger logger) {
        Preca.ThrowIfNull(loadBalancer);
        Preca.ThrowIfNull(options);

        _loadBalancer = loadBalancer;
        _options = options;
        _logger = logger;
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) {
        throw new NotSupportedException("Load-balanced HTTP requests must use SendAsync.");
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken) {
        Preca.ThrowIfNull(request);
        HttpTelemetryOutcome telemetry = HttpTelemetryOutcome.LocalFailure;
        try {
            // A pre-canceled invocation is still a new attempt, not the previous request's route.
            LoadBalancedHttpRequestExtensions.ClearSelectedEndpoint(request);
            cancellationToken.ThrowIfCancellationRequested();

            LoadBalancingContext context = _options.ContextFactory?.Invoke(request) ?? default;
            cancellationToken.ThrowIfCancellationRequested();
            if(!_loadBalancer.TryAcquire(in context, out ILoadBalancerLease<Uri>? lease)) {
                cancellationToken.ThrowIfCancellationRequested();
                telemetry = HttpTelemetryOutcome.PolicyDenied;
                throw new HttpRequestException(
                    $"No eligible endpoints available in load balancer '{_loadBalancer.PolicyName}'.");
            }

            HttpResponseMessage? response = null;
            bool transferred = false;
            try {
                Uri? originalUri = request.RequestUri;
                try {
                    cancellationToken.ThrowIfCancellationRequested();
                    request.RequestUri = ResolveTargetUri(lease.Endpoint, originalUri);
                    cancellationToken.ThrowIfCancellationRequested();
                    LoadBalancedHttpRequestExtensions.SetSelectedEndpoint(request, lease.EndpointId);
                    try {
                        cancellationToken.ThrowIfCancellationRequested();
                        response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
                    } catch(HttpRequestException error) when(error.HttpRequestError == HttpRequestError.ConnectionError) {
                        telemetry = HttpTelemetryOutcome.BackendFailure;
                        Observe(lease, EndpointObservation.BackendFailure, cancellationToken);
                        throw;
                    }

                    EndpointObservation? outcome = ClassifyResponseObservation(response.StatusCode);
                    telemetry = response.StatusCode == HttpStatusCode.TooManyRequests ? HttpTelemetryOutcome.RateLimited :
                        outcome == EndpointObservation.BackendFailure ? HttpTelemetryOutcome.BackendFailure :
                        outcome == EndpointObservation.Responded ? HttpTelemetryOutcome.Responded : HttpTelemetryOutcome.UnobservedResponse;
                    if(outcome is { } observation)
                        Observe(lease, observation, cancellationToken);

                    if(_options.HoldLeaseThroughResponseBody && CanHaveResponseBody(request.Method, response.StatusCode) &&
                        response.Content.Headers.ContentLength != 0) {
                        response.Content = new LeaseBoundHttpContent(response.Content, lease);
                        transferred = true;
                    }
                } finally {
                    try {
                        request.RequestUri = originalUri;
                    } finally {
                        if(!transferred)
                            lease.Dispose();
                    }
                }
            } catch {
                response?.Dispose();
                throw;
            }

            return response;
        } finally {
            LoadBalancedHttpTelemetry.Report(_logger, cancellationToken.IsCancellationRequested
                ? HttpTelemetryOutcome.Canceled : telemetry);
        }
    }

    private static void Observe(ILoadBalancerLease<Uri> lease, EndpointObservation outcome, CancellationToken cancellationToken) {
        if(!cancellationToken.IsCancellationRequested && lease is IEndpointObservation observer)
            observer.TryRecord(outcome);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static EndpointObservation? ClassifyResponseObservation(HttpStatusCode status) => status switch {
        HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout =>
            EndpointObservation.BackendFailure,
        < HttpStatusCode.InternalServerError => EndpointObservation.Responded,
        _ => null
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CanHaveResponseBody(HttpMethod method, HttpStatusCode status) =>
        method != HttpMethod.Head &&
        status is not (HttpStatusCode.NoContent or HttpStatusCode.ResetContent or HttpStatusCode.NotModified);

    private static bool IsValidBackendBaseUri(Uri endpoint) =>
        endpoint is { IsAbsoluteUri: true } &&
        (endpoint.Scheme == Uri.UriSchemeHttp || endpoint.Scheme == Uri.UriSchemeHttps) &&
        endpoint.Host.Length != 0 && HasNoEmbeddedCredentials(endpoint) &&
        endpoint.Query.Length == 0 && endpoint.Fragment.Length == 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasNoEmbeddedCredentials(Uri uri) => uri.UserInfo.Length == 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool KeepsConfiguredOrigin(Uri resolved, Uri backend) =>
        resolved.Scheme == backend.Scheme && resolved.Port == backend.Port &&
        string.Equals(resolved.IdnHost, backend.IdnHost, StringComparison.OrdinalIgnoreCase) &&
        HasNoEmbeddedCredentials(resolved);

    private static Uri ResolveTargetUri(Uri baseEndpoint, Uri? requestUri) {
        if(!IsValidBackendBaseUri(baseEndpoint)) {
            throw new ArgumentException(
                "The configured backend must be an absolute HTTP or HTTPS base URI without credentials, a query, or a fragment.",
                nameof(baseEndpoint));
        }

        if(requestUri is null)
            return baseEndpoint;

        bool isRelative = !requestUri.IsAbsoluteUri;
        Uri logicalUri = requestUri;
        if(isRelative) {
            ReadOnlySpan<char> reference = requestUri.OriginalString.AsSpan().Trim();
            bool keepsBasePath = reference.IsEmpty || reference[0] is '?' or '#';
            // Resolve a logical path against the origin, then add the mount once.
            // A reference without a path keeps the exact configured backend path.
            Uri resolutionBase = keepsBasePath ? baseEndpoint : new Uri(baseEndpoint, "/");
            logicalUri = new Uri(resolutionBase, requestUri);
            if(!KeepsConfiguredOrigin(logicalUri, baseEndpoint)) {
                throw new ArgumentException(
                    "A relative request URI cannot change the configured backend authority.", nameof(requestUri));
            }
            if(keepsBasePath)
                return logicalUri;
        }

        UriBuilder builder = new(baseEndpoint) {
            Path = baseEndpoint.AbsolutePath.TrimEnd('/') + logicalUri.AbsolutePath,
            Query = logicalUri.Query,
            Fragment = isRelative ? logicalUri.Fragment : string.Empty
        };

        return builder.Uri;
    }
}
