using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Runtime.CompilerServices;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing.Http;

/// <summary>Routes requests to configured HTTP backends; leases end at headers by default.</summary>
public sealed class LoadBalancedHttpMessageHandler : DelegatingHandler, ILoadBalancingHttpRetryOwner {
    private readonly ILoadBalancer<Uri>? _loadBalancer;
    private readonly IAsyncLoadBalancer<Uri>? _asyncLoadBalancer;
    private readonly LoadBalancedHttpOptions _options;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;

    public LoadBalancedHttpMessageHandler(ILoadBalancer<Uri> loadBalancer)
        : this(loadBalancer, LoadBalancedHttpOptions.Default) {
    }

    public LoadBalancedHttpMessageHandler(
        ILoadBalancer<Uri> loadBalancer,
        LoadBalancedHttpOptions options)
        : this(loadBalancer, options, NullLogger.Instance, TimeProvider.System) {
    }

    /// <summary>Creates a handler that emits bounded diagnostic logs through the supplied factory.</summary>
    public LoadBalancedHttpMessageHandler(ILoadBalancer<Uri> loadBalancer, LoadBalancedHttpOptions options,
        ILoggerFactory loggerFactory)
        : this(loadBalancer, options, GetLogger(loggerFactory), TimeProvider.System) {
    }

    /// <summary>Creates a handler that admits each request through the asynchronous capacity path.</summary>
    /// <remarks>
    /// The optional retry policy is the single LoadBalancing retry owner for this pipeline. Only GET,
    /// HEAD and OPTIONS results are replay-safe. The lease ends when the operation returns, so
    /// <see cref="LoadBalancedHttpOptions.HoldLeaseThroughResponseBody"/> is not supported here.
    /// </remarks>
    public LoadBalancedHttpMessageHandler(IAsyncLoadBalancer<Uri> loadBalancer, LoadBalancedHttpOptions options,
        ILoggerFactory loggerFactory, TimeProvider? timeProvider = null)
        : this(loadBalancer, options, GetLogger(loggerFactory), timeProvider ?? TimeProvider.System) {
    }

    private static ILogger GetLogger(ILoggerFactory loggerFactory) {
        Preca.ThrowIfNull(loggerFactory);
        return LoadBalancedHttpTelemetry.Logger(loggerFactory);
    }

    private LoadBalancedHttpMessageHandler(ILoadBalancer<Uri> loadBalancer, LoadBalancedHttpOptions options,
        ILogger logger, TimeProvider clock) {
        Preca.ThrowIfNull(loadBalancer);
        Preca.ThrowIfNull(options);
        Preca.ThrowIf(options.RetryPolicy is not null,
            static () => new ArgumentException("RetryPolicy requires the asynchronous admission path.", nameof(options)));

        _loadBalancer = loadBalancer;
        _options = options;
        _logger = logger;
        _clock = clock;
    }

    private LoadBalancedHttpMessageHandler(IAsyncLoadBalancer<Uri> loadBalancer, LoadBalancedHttpOptions options,
        ILogger logger, TimeProvider clock) {
        Preca.ThrowIfNull(loadBalancer);
        Preca.ThrowIfNull(options);

        _asyncLoadBalancer = loadBalancer;
        _options = options;
        _logger = logger;
        _clock = clock;
    }

    int ILoadBalancingHttpRetryOwner.RetryOwnerCount =>
        _asyncLoadBalancer is not null && _options.RetryPolicy is { MaxAttempts: > 1 } ? 1 : 0;

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) {
        throw new NotSupportedException("Load-balanced HTTP requests must use SendAsync.");
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken) {
        Preca.ThrowIfNull(request);
        if(_asyncLoadBalancer is not null)
            return await SendAdmittedAsync(request, cancellationToken).ConfigureAwait(false);

        HttpTelemetryOutcome telemetry = HttpTelemetryOutcome.LocalFailure;
        ILoadBalancer<Uri> loadBalancer = _loadBalancer ??
            throw new InvalidOperationException("The synchronous admission path has no selector.");
        try {
            // A pre-canceled invocation is still a new attempt, not the previous request's route.
            LoadBalancedHttpRequestExtensions.ClearSelectedEndpoint(request);
            cancellationToken.ThrowIfCancellationRequested();

            LoadBalancingContext context = _options.ContextFactory?.Invoke(request) ?? default;
            cancellationToken.ThrowIfCancellationRequested();
            if(!loadBalancer.TryAcquire(in context, out ILoadBalancerLease<Uri>? lease)) {
                cancellationToken.ThrowIfCancellationRequested();
                telemetry = HttpTelemetryOutcome.PolicyDenied;
                throw new HttpRequestException(
                    $"No eligible endpoints available in load balancer '{loadBalancer.PolicyName}'.");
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

    private async Task<HttpResponseMessage> SendAdmittedAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
        if(_options.HoldLeaseThroughResponseBody)
            throw new NotSupportedException("Holding the lease through the response body requires the synchronous-selector path.");
        HttpTelemetryOutcome telemetry = HttpTelemetryOutcome.LocalFailure;
        try {
            LoadBalancedHttpRequestExtensions.ClearSelectedEndpoint(request);
            cancellationToken.ThrowIfCancellationRequested();
            LoadBalancingContext context = _options.ContextFactory?.Invoke(request) ?? default;
            cancellationToken.ThrowIfCancellationRequested();

            var recording = new RecordingAsyncLoadBalancer(_asyncLoadBalancer!);
            var executor = new LoadBalancingExecutor<Uri>(recording, _clock);
            var attemptId = new LoadBalancingAttemptId($"http-{Guid.NewGuid():N}");
            Uri? originalUri = request.RequestUri;
            int attempt = 0;
            LoadBalancingExecutionResult<HttpResponseMessage> result;
            if(_options.RetryPolicy is { } retryPolicy) {
                result = await executor.ExecuteOwnedOnceAsync(context, attemptId, _options.ExecutionTimeout,
                    (endpoint, token) => SendAdmittedOnceAsync(endpoint, recording,
                        ++attempt == 1 ? request : CloneRequest(request), request, originalUri, token),
                    static response => {
                        response.Dispose();
                        return ValueTask.CompletedTask;
                    }, retryPolicy, cancellationToken).ConfigureAwait(false);
            } else {
                result = await executor.ExecuteOwnedOnceAsync(context, attemptId, _options.ExecutionTimeout,
                    (endpoint, token) => SendAdmittedOnceAsync(endpoint, recording, request, request,
                        originalUri, token),
                    static response => {
                        response.Dispose();
                        return ValueTask.CompletedTask;
                    }, cancellationToken).ConfigureAwait(false);
            }

            if(result.Status == LoadBalancingExecutionStatus.DeadlineExceeded) {
                telemetry = HttpTelemetryOutcome.DeadlineExceeded;
                throw new LoadBalancingHttpExecutionException(result.Status, admissionDenial: null,
                    "The load-balanced HTTP operation exceeded its total deadline.");
            }
            if(result.Status != LoadBalancingExecutionStatus.Completed) {
                telemetry = HttpTelemetryOutcome.AdmissionDenied;
                throw new LoadBalancingHttpExecutionException(result.Status, result.AdmissionDenial,
                    $"Load-balanced HTTP admission was denied: {result.AdmissionDenial}.");
            }

            telemetry = ClassifyTelemetry(result.Value.StatusCode);
            return result.Value;
        } finally {
            LoadBalancedHttpTelemetry.Report(_logger, cancellationToken.IsCancellationRequested
                ? HttpTelemetryOutcome.Canceled : telemetry);
        }
    }

    private async ValueTask<LoadBalancingWorkResult<HttpResponseMessage>> SendAdmittedOnceAsync(
        Uri endpoint, RecordingAsyncLoadBalancer recording, HttpRequestMessage outgoing,
        HttpRequestMessage callerRequest, Uri? originalUri, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        outgoing.RequestUri = ResolveTargetUri(endpoint, originalUri);
        LoadBalancedHttpRequestExtensions.SetSelectedEndpoint(outgoing, recording.EndpointId);
        if(!ReferenceEquals(outgoing, callerRequest))
            LoadBalancedHttpRequestExtensions.SetSelectedEndpoint(callerRequest, recording.EndpointId);
        HttpResponseMessage response;
        try {
            cancellationToken.ThrowIfCancellationRequested();
            response = await base.SendAsync(outgoing, cancellationToken).ConfigureAwait(false);
        } finally {
            outgoing.RequestUri = originalUri;
        }

        EndpointObservation? observation = ClassifyResponseObservation(response.StatusCode);
        LoadBalancingReplaySafety replaySafety =
            outgoing.Content is null &&
            (callerRequest.Method == HttpMethod.Get || callerRequest.Method == HttpMethod.Head ||
             callerRequest.Method == HttpMethod.Options)
                ? LoadBalancingReplaySafety.ReplaySafe
                : LoadBalancingReplaySafety.NotReplayable;
        return new LoadBalancingWorkResult<HttpResponseMessage>(response, observation, replaySafety);
    }

    private static HttpRequestMessage CloneRequest(HttpRequestMessage request) {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri) {
            Version = request.Version,
            VersionPolicy = request.VersionPolicy,
            Content = request.Content
        };
        foreach(var header in request.Headers)
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        foreach(var option in request.Options)
            clone.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
        return clone;
    }

    private static HttpTelemetryOutcome ClassifyTelemetry(HttpStatusCode status) =>
        status == HttpStatusCode.TooManyRequests ? HttpTelemetryOutcome.RateLimited :
        status is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout
            ? HttpTelemetryOutcome.BackendFailure
            : status < HttpStatusCode.InternalServerError ? HttpTelemetryOutcome.Responded :
            HttpTelemetryOutcome.UnobservedResponse;

    private sealed class RecordingAsyncLoadBalancer(IAsyncLoadBalancer<Uri> inner) : IAsyncLoadBalancer<Uri> {
        public EndpointId EndpointId { get; private set; }

        public async ValueTask<EndpointLeaseResult<Uri>> AcquireAsync(
            LoadBalancingContext context, LoadBalancingAttemptId attemptId,
            CancellationToken cancellationToken = default) {
            EndpointLeaseResult<Uri> result =
                await inner.AcquireAsync(context, attemptId, cancellationToken).ConfigureAwait(false);
            if(result.Value is EndpointLeaseGranted<Uri> granted)
                EndpointId = granted.Lease.EndpointId;
            return result;
        }
    }

    private static void Observe(ILoadBalancerLease<Uri> lease, EndpointObservation outcome, CancellationToken cancellationToken) {
        if(!cancellationToken.IsCancellationRequested)
            lease.TryRecordObservation(outcome);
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
        Preca.ThrowIf(!IsValidBackendBaseUri(baseEndpoint), static () => new ArgumentException(
            "The configured backend must be an absolute HTTP or HTTPS base URI without credentials, a query, or a fragment.",
            nameof(baseEndpoint)));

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
            Preca.ThrowIf(!KeepsConfiguredOrigin(logicalUri, baseEndpoint), static () => new ArgumentException(
                "A relative request URI cannot change the configured backend authority.", nameof(requestUri)));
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
