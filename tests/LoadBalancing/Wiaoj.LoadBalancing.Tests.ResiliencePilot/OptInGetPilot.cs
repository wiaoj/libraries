using System.Net;
using Wiaoj.Primitives;
using Wiaoj.RateLimiting;
using Wiaoj.Resilience;
using RetryAfter = Wiaoj.Http.RetryAfter;

namespace Wiaoj.LoadBalancing.Tests.ResiliencePilot;

// Example application composition, not a production adapter or a general proxy.
internal sealed class OptInGetPilot {
    private const string Operation = "owned-pilot.get-work";
    private const string WorkPath = "work";
    internal const int MaxBodyBytes = 8 * 1024;

    private readonly ILoadBalancer<Uri> _selector;
    private readonly HttpClient _transport;
    private readonly IRateLimitAlgorithm _quota;
    private readonly TimeProvider _clock;
    private readonly RetryStrategy _retry;

    internal OptInGetPilot(ILoadBalancer<Uri> selector, HttpClient transport, IRateLimitAlgorithm quota,
        TimeProvider clock, IRetryBudget budget, TimeSpan retryDelay, bool retryTransientUnavailable) {
        _selector = selector;
        _transport = transport;
        _quota = quota;
        _clock = clock;
        var options = new RetryOptions {
            MaxRetryAttempts = retryTransientUnavailable ? 1 : 0,
            Delay = retryDelay,
            BackoffType = RetryBackoffType.Constant,
            Jitter = Percentage.Zero,
            ShouldRetry = static _ => false
        };
        options.UseRetryBudget(budget);
        _retry = new RetryStrategy(options, clock);
    }

    public ValueTask<GetResult> GetAsync(TimeSpan deadline, CancellationToken cancellationToken) =>
        ResiliencePipeline.Empty.ExecuteWithinAsync(Operation, GetUnderQuotaAsync, deadline, _clock, cancellationToken);

    private async ValueTask<GetResult> GetUnderQuotaAsync(CancellationToken cancellationToken) {
        // One trusted application scope, not a backend, URL parameter or request header.
        var quota = await _quota.TryAcquireAsync(Operation, 1, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if(!quota.IsAllowed)
            return new(GetOutcome.LogicalQuotaDenied, HttpStatusCode.TooManyRequests, quota.RetryAfter, [], null);

        return await _retry.ExecuteAsync(Operation, SendOnceAsync,
            static result => result.Outcome == GetOutcome.RetryableBackendUnavailable, cancellationToken);
    }

    private async ValueTask<GetResult> SendOnceAsync(CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        if(!_selector.TryAcquire(default, out var selected)) {
            cancellationToken.ThrowIfCancellationRequested();
            return new(GetOutcome.NoEligibleEndpoint, null, null, [], null);
        }

        using var lease = selected;
        cancellationToken.ThrowIfCancellationRequested();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(lease.Endpoint, WorkPath));
        using var response = await _transport.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        TimeSpan? retryAfter = RetryAfter.GetDelay(response.Headers, _clock);
        // A real 503 without explicit advice is the only result eligible for retry.
        // In particular, 429 never causes another selection.
        GetOutcome outcome = response.StatusCode == HttpStatusCode.ServiceUnavailable &&
                             !response.Headers.NonValidated.Contains("Retry-After")
            ? GetOutcome.RetryableBackendUnavailable
            : GetOutcome.BackendResponse;

        byte[] body = [];
        if(response.IsSuccessStatusCode) {
            await response.Content.LoadIntoBufferAsync(MaxBodyBytes, cancellationToken);
            body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }
        // The physical attempt, not the outer waiter, owns both disposables.
        return new(outcome, response.StatusCode, retryAfter, body, lease.EndpointId);
    }
}

internal enum GetOutcome { BackendResponse, RetryableBackendUnavailable, LogicalQuotaDenied, NoEligibleEndpoint }

internal sealed record GetResult(GetOutcome Outcome, HttpStatusCode? Status, TimeSpan? RetryAfter,
    byte[] Body, EndpointId? Endpoint);
