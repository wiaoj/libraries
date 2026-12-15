using Wiaoj.Http;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text;
using Wiaoj.Primitives.Buffers;
using Wiaoj.Webhooks.Diagnostics;
using Wiaoj.Webhooks.Retries;
using Wiaoj.Webhooks.Security;

namespace Wiaoj.Webhooks.Internal;

/// <summary>
/// Default <see cref="IWebhookDeliverer"/> implementation that delivers webhooks over HTTP/HTTPS.
/// </summary>
/// <remarks>
/// Delegates the raw HTTP request dispatching to <see cref="HttpWebhookSender"/> and translates the resulting
/// <see cref="HttpResponseMessage"/> (including status codes, bounded body inspection, and <c>Retry-After</c> headers)
/// into a strongly-typed <see cref="WebhookDeliveryResult"/>.
/// </remarks>
internal sealed class HttpWebhookDeliverer : IWebhookDeliverer, IAuthorizedWebhookTransport {
    private readonly IWebhookAuthorizationPreparation _authorization;
    private readonly HttpWebhookSender _sender;
    private readonly WebhookSecurityOptions _securityOptions;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<HttpWebhookDeliverer> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpWebhookDeliverer"/> class.
    /// </summary>
    /// <param name="sender">The low-level HTTP sender used to perform the request.</param>
    /// <param name="securityOptions">The security and outbound hardening options.</param>
    /// <param name="timeProvider">The time provider used for timestamp and date calculations.</param>
    /// <param name="logger">The logger instance.</param>
    /// <exception cref="ArgumentNullException">Thrown when any required parameter is <see langword="null"/>.</exception>
    public HttpWebhookDeliverer(
        HttpWebhookSender sender,
        IOptions<WebhookSecurityOptions> securityOptions,
        TimeProvider timeProvider,
        ILogger<HttpWebhookDeliverer> logger)
        : this(sender, securityOptions, timeProvider, logger, NoWebhookAuthorization.Instance) { }

    public HttpWebhookDeliverer(HttpWebhookSender sender, IOptions<WebhookSecurityOptions> securityOptions,
        TimeProvider timeProvider, ILogger<HttpWebhookDeliverer> logger, IWebhookAuthorizationPreparation authorization) {
        this._authorization = authorization;
        Preca.ThrowIfNull(sender);
        Preca.ThrowIfNull(securityOptions);
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(logger);

        this._sender = sender;
        this._securityOptions = securityOptions.Value;
        this._timeProvider = timeProvider;
        this._logger = logger;
    }

    public bool AcceptsAuthorization => !this._sender.HasConflictingDefaults;

    public Task<WebhookDeliveryResult> DeliverAsync(WebhookDeliveryContext context, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        // The protected path must run inside the pipeline with its normal middleware.
        return this._authorization.IsRequired(context.Endpoint.Id)
            ? Task.FromResult(Preparation.InvalidTransport)
            : this.DispatchAsync(context, PreparedRequestAuthorization.None, cancellationToken);
    }

    public async Task<WebhookDeliveryResult> DispatchAsync(WebhookDeliveryContext context, PreparedRequestAuthorization authorization,
        CancellationToken cancellationToken) {
        if(!authorization.Permits(context.TargetUrl) || (authorization.IsAuthenticated && !this.AcceptsAuthorization))
            return Preparation.InvalidTransport;
        IReadOnlyDictionary<string, string> headers = context.GetHeaders();

        try {
            using HttpResponseMessage response = await this._sender.SendAsync(
                context.TargetUrl,
                context.Utf8Payload,
                headers,
                cancellationToken, authorization).ConfigureAwait(false);

            authorization.Observe(response);
            string responseBody = authorization.IsAuthenticated ? string.Empty : await ReadBoundedResponseBodyAsync(
                response.Content,
                this._securityOptions.MaxResponseBodyBytes,
                cancellationToken).ConfigureAwait(false);

            int statusCode = (int)response.StatusCode;

            if(response.IsSuccessStatusCode) {
                return WebhookDeliveryResult.Success(statusCode, responseBody);
            }

            TimeSpan? retryAfter = RetryAfter.GetDelay(response.Headers, this._timeProvider);

            return HttpStatusClassifier.IsTransient(statusCode)
                ? WebhookDeliveryResult.Transient($"HTTP request failed with status code {statusCode}.", statusCode, retryAfter)
                : WebhookDeliveryResult.Permanent($"HTTP request permanently rejected with status code {statusCode}.", statusCode, PermanentFailureReason.DestinationRejected);
        }
        catch(OperationCanceledException) when(!cancellationToken.IsCancellationRequested) {
            this._logger.LogHttpRequestTimedOut(context.TargetUrl, context.Endpoint.Id);
            return WebhookDeliveryResult.Timeout($"Request to '{context.TargetUrl}' timed out.");
        }
        catch(Exception ex) when(authorization.IsAuthenticated && ex is not (OutOfMemoryException or AccessViolationException)) {
            cancellationToken.ThrowIfCancellationRequested();
            if(ex.TryGetSsrfRefusal(out _)) {
                Activity.Current?.SetTag("webhook.ssrf_blocked", true);
                WebhookMeter.SsrfBlockedCount.Add(1, new TagList { { "webhook.endpoint_id", context.Endpoint.Id.Value } });
                return WebhookDeliveryResult.Permanent("Blocked webhook destination.", PermanentFailureReason.InvalidDestination);
            }

            if(ex is HttpRequestException http) {
                int? statusCode = (int?)http.StatusCode;
                if(!HttpStatusClassifier.IsTransient(statusCode))
                    return WebhookDeliveryResult.Permanent("Webhook transport rejected delivery.", statusCode, PermanentFailureReason.DestinationRejected);
                Exception? cause = http.HttpRequestError == HttpRequestError.NameResolutionError
                    || http.InnerException is System.Net.Sockets.SocketException {
                        SocketErrorCode: System.Net.Sockets.SocketError.HostNotFound or System.Net.Sockets.SocketError.NoData
                    }
                    ? new HttpRequestException(HttpRequestError.NameResolutionError, "Webhook destination name resolution failed.")
                    : null;
                return WebhookDeliveryResult.NetworkFailure("Webhook transport failed.", statusCode, cause);
            }
            return new WebhookDeliveryResult.TransientFailure("Webhook transport failed.", TransientFailureReason.NetworkGlitch);
        }
        catch(Exception ex) when(ex.TryGetSsrfRefusal(out Exception? ssrfEx)) {
            Activity? activity = Activity.Current;
            if(activity is not null) {
                activity.SetTag("webhook.ssrf_blocked", true);
                activity.AddEvent(new ActivityEvent("webhook.ssrf_blocked", tags: new ActivityTagsCollection {
                    { "webhook.target_url", context.TargetUrl.ToString() },
                    { "webhook.endpoint_id", context.Endpoint.Id.Value },
                    { "error.message", ssrfEx.Message }
                }));
            }

            TagList ssrfTags = new() {
                { "webhook.endpoint_id", context.Endpoint.Id.Value }
            };
            WebhookMeter.SsrfBlockedCount.Add(1, ssrfTags);

            return WebhookDeliveryResult.Permanent(
                $"SSRF protection blocked destination: {ssrfEx.Message}",
                PermanentFailureReason.InvalidDestination);
        }
        catch(HttpRequestException ex) {
            int? statusCode = (int?)ex.StatusCode;
            return HttpStatusClassifier.IsTransient(statusCode)
                ? WebhookDeliveryResult.NetworkFailure($"HTTP network failure: {ex.Message}", statusCode, ex)
                : WebhookDeliveryResult.Permanent($"HTTP client error: {ex.Message}", statusCode, PermanentFailureReason.DestinationRejected);
        }
    }

    private static async Task<string> ReadBoundedResponseBodyAsync(HttpContent content, int maxBytes, CancellationToken ct) {
        using Stream stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using AsyncValueBuffer<byte> buffer = new(maxBytes);

        int totalBytesRead = 0;
        while(totalBytesRead < maxBytes) {
            int read = await stream.ReadAsync(buffer.Slice(totalBytesRead, maxBytes - totalBytesRead), ct).ConfigureAwait(false);
            if(read == 0) break;
            totalBytesRead += read;
        }

        if(totalBytesRead == 0) return string.Empty;

        string body = Encoding.UTF8.GetString(buffer.Span[..totalBytesRead]);

        Memory<byte> peekBuffer = new byte[1];
        int peekRead = await stream.ReadAsync(peekBuffer, ct).ConfigureAwait(false);
        return peekRead > 0 ? $"{body} [truncated...]" : body;
    }
}