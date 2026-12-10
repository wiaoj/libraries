using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.RateLimiting;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[CollectionDefinition("Load balancing telemetry", DisableParallelization = true)]
public sealed class TelemetryCollection;

[Collection("Load balancing telemetry")]
public sealed class TelemetryTests {
    private const string CoreName = "Wiaoj.LoadBalancing";
    private const string HttpName = "Wiaoj.LoadBalancing.Http";
    private const string PrivateText = "never-export-fixture-private";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void CallerExclusionCountsReachLogsTracesAndMetricsWithoutExportingIds() {
        using var capture = new Capture();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(capture);
        EndpointId id = EndpointId.From(PrivateText);
        services.AddLoadBalancing(builder => builder.AddPool<string>([new(id, PrivateText)],
            _ => new RendezvousHashPolicy<string>()));
        using var provider = services.BuildServiceProvider();
        var selector = provider.GetRequiredService<ILoadBalancerDiagnostics<string>>();
        LoadBalancingContext context = new() { SessionKey = PrivateText, Excluded = ImmutableHashSet.Create(id) };

        Assert.Equal(1, selector.Preview(context).Excluded);
        Assert.Empty(capture.Spans);
        Assert.Empty(capture.Logs);
        Assert.Empty(capture.Measurements);
        Assert.False(selector.TryAcquire(context, out _, out var excluded));
        Assert.Equal(1, excluded.Excluded);
        Activity span = Assert.Single(capture.Spans);
        Assert.Equal(1, span.GetTagItem("load_balancing.excluded"));
        var log = Assert.Single(capture.Logs);
        Assert.Equal(2100, log.Event.Id);
        Assert.Contains("NoEligibleBackends", log.Message);
        Assert.Contains("1 endpoints excluded by the caller", log.Message);
        Assert.Equal(1, capture.Sum("selection.exclusions", "caller"));

        provider.GetRequiredService<IEndpointPool<string>>().UpdateEndpoints([]);
        Assert.False(selector.TryAcquire(context, out _, out var empty));
        Assert.Equal(LoadBalancingDecisionReason.NoBackends, empty.Reason);
        Assert.Equal(0, empty.Excluded);
        var emptyLog = Assert.Single(capture.Logs, record => record.Event.Id == 2100 && record.Message.Contains("NoBackends"));
        Assert.Contains("0 endpoints excluded by the caller", emptyLog.Message);
        Assert.Equal(1, capture.Sum("selection.exclusions", "caller"));
        Assert.Equal(1, capture.Sum("selection.attempts", "NoEligibleBackends"));
        Assert.Equal(1, capture.Sum("selection.attempts", "NoBackends"));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Logs.Select(record => record.Message)));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Spans.SelectMany(activity => activity.TagObjects).Select(tag => tag.Value)));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Measurements.Select(sample => sample.Tag)));
    }

    [Fact]
    public async Task DiagnosticsReflectRealLeaseCountsOutcomesTransitionsAndTraceCorrelationWithoutSensitiveData() {
        var clock = new ManualTime();
        using var capture = new Capture();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(capture);
        var id = EndpointId.From(PrivateText);
        services.AddLoadBalancing(builder => builder.AddKeyedPool<Uri>(PrivateText,
            [new(id, new Uri($"https://{PrivateText}.example.test/"))], _ => new RoundRobinPolicy<Uri>(),
            options => options.Pool = new() {
                TimeProvider = clock,
                PassiveHealth = new() { FailureThreshold = 1, Cooldown = TimeSpan.FromSeconds(2) }
            }));
        using var provider = services.BuildServiceProvider();
        var pool = provider.GetRequiredKeyedService<IEndpointPool<Uri>>(PrivateText);
        var balancer = provider.GetRequiredKeyedService<ILoadBalancer<Uri>>(PrivateText);
        using var parent = new Activity("test-parent").SetIdFormat(ActivityIdFormat.W3C).Start();

        Assert.True(balancer.TryAcquire(new() { SessionKey = PrivateText }, out var lease));
        Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
        Assert.Equal(1, capture.ActiveLeases());
        Activity selection = Assert.Single(capture.Spans);
        Assert.Equal(parent.SpanId, selection.ParentSpanId);
        var selectionLog = Assert.Single(capture.Logs, record => record.Event.Id == 2100);
        Assert.Equal(selection.TraceId, selectionLog.TraceId);
        Assert.Equal(selection.SpanId, selectionLog.SpanId);
        Assert.Equal(LogLevel.Debug, selectionLog.Level);

        lease.Dispose();
        lease.Dispose();
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
        Assert.Equal(0, capture.ActiveLeases());

        using var inner = new Backend();
        using var handler = new LoadBalancedHttpMessageHandler(balancer, new(), capture) { InnerHandler = inner };
        using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
        await ExpectResponse(HttpStatusCode.ServiceUnavailable);
        await Assert.ThrowsAsync<HttpRequestException>(() => Send(Cancellation).AsTask());
        clock.Advance(TimeSpan.FromSeconds(2));
        await ExpectResponse(HttpStatusCode.OK);
        await ExpectResponse(HttpStatusCode.TooManyRequests);

        using var preCanceled = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        preCanceled.Cancel();
        long acquiredBeforeCancellation = capture.Sum("leases.events", "reserved");
        int sendsBeforeCancellation = inner.Calls;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Send(preCanceled.Token).AsTask());
        Assert.Equal(acquiredBeforeCancellation, capture.Sum("leases.events", "reserved"));
        Assert.Equal(sendsBeforeCancellation, inner.Calls);

        using var canceledDuringTransport = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        inner.BeforeReply = canceledDuringTransport.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Send(canceledDuringTransport.Token).AsTask());
        Assert.Equal(sendsBeforeCancellation + 1, inner.Calls);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
        Assert.True(await pool.DrainAsync(id, Cancellation));
        Assert.True(pool.SetEnabled(id, true));

        Assert.Equal(5, capture.Sum("leases.events", "reserved"));
        Assert.Equal(5, capture.Sum("leases.events", "released"));
        Assert.Equal(5, capture.Measurements.Count(sample => sample.Name.EndsWith("leases.duration")));
        Assert.Equal(1, capture.Sum("selection.attempts", "NoEligibleBackends"));
        Assert.Equal(1, capture.Sum("selection.exclusions", "cooling"));
        foreach(string outcome in new[] { "BackendFailure", "PolicyDenied", "Responded", "RateLimited" })
            Assert.Equal(1, capture.Sum("http.attempts", outcome));
        Assert.Equal(2, capture.Sum("http.attempts", "Canceled"));
        var warning = Assert.Single(capture.Logs, record => record.Level == LogLevel.Warning);
        Assert.Equal(2102, warning.Event.Id);
        Assert.Contains("CooldownEntered", warning.Message);
        Assert.Contains(capture.Logs, record => record.Level == LogLevel.Information && record.Message.Contains("Recovered"));
        Assert.Contains(capture.Logs, record => record.Level == LogLevel.Information && record.Message.Contains("DrainStarted"));
        Assert.All(capture.Spans, span => Assert.Equal("load_balancing.select", span.OperationName));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Logs.Select(record => record.Message)));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Measurements.Select(record => record.Tag)));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Spans.SelectMany(span => span.Tags).Select(tag => tag.Value)));

        async Task ExpectResponse(HttpStatusCode status) {
            inner.Status = status;
            using var response = await Send();
            Assert.Equal(status, response.StatusCode);
        }

        async ValueTask<HttpResponseMessage> Send(CancellationToken cancellationToken = default) {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://logical.example.test/{PrivateText}?fixture={PrivateText}");
            return await invoker.SendAsync(request, cancellationToken);
        }
    }

    [Fact]
    public async Task SharedWorkOwnsOneSpanAndSelectionWithoutLeakingWorkKeyOrCancelingOtherWaiters() {
        using var capture = new Capture();
        var workStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(capture);
        services.AddLoadBalancing(builder => {
            builder.AddPool<string>([new(EndpointId.From("worker"), "worker")], _ => new RoundRobinPolicy<string>());
            builder.AddCoalescingExecutor<string, string, int>(async (_, key, token) => {
                workStarted.TrySetResult();
                await release.Task.WaitAsync(token);
                Assert.Equal(PrivateText, key);
                return 42;
            }, 1, TimeSpan.FromMinutes(1));
        });
        await using var provider = services.BuildServiceProvider();
        using var caller = new CancellationTokenSource();
        var executor = provider.GetRequiredService<ICoalescingExecutor<string, int>>();
        try {
            Task<CoalescingResult<int>> owner = executor.ExecuteAsync(PrivateText, Cancellation);
            await workStarted.Task.WaitAsync(Cancellation);
            Task<CoalescingResult<int>> joined = executor.ExecuteAsync(PrivateText, caller.Token);
            Assert.Equal(1, capture.ActiveLeases());
            Assert.Equal(CoalescingStatus.CapacityReached, (await executor.ExecuteAsync("other", Cancellation)).Status);
            caller.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => joined);
            await capture.CallerCancellation.Task.WaitAsync(Cancellation);
            Assert.Equal(1, capture.ActiveLeases());
            release.TrySetResult();
            Assert.Equal(42, (await owner.WaitAsync(Cancellation)).Value);
            await capture.SharedSpanStopped.Task.WaitAsync(Cancellation);
            Assert.Equal(0, capture.ActiveLeases());
            var work = Assert.Single(capture.Spans, s => s.OperationName == "load_balancing.coalesced_work");
            var selection = Assert.Single(capture.Spans, s => s.OperationName == "load_balancing.select");
            Assert.Equal(work.SpanId, selection.ParentSpanId);
            foreach(string outcome in new[] { "OwnerStarted", "Joined", "CapacityReached", "CallerCanceled", "Succeeded" })
                Assert.Equal(1, capture.Sum("coalescing.events", outcome));
            Assert.DoesNotContain(PrivateText, string.Join('|', capture.Logs.Select(record => record.Message)));
        } finally {
            release.TrySetResult();
        }
    }

    [Theory]
    [InlineData(ActivitySamplingResult.None)]
    [InlineData(ActivitySamplingResult.PropagationData)]
    [InlineData(ActivitySamplingResult.AllData)]
    public void SamplingAndLogFilteringDoNotDisableSelectionMetrics(ActivitySamplingResult sampling) {
        using var capture = new Capture(sampling, LogLevel.Information);
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(capture);
        EndpointId id = EndpointId.From(PrivateText);
        services.AddLoadBalancing(builder => builder.AddPool<string>([new(id, PrivateText)], _ => new RoundRobinPolicy<string>()));
        using var provider = services.BuildServiceProvider();
        var selector = provider.GetRequiredService<ILoadBalancer<string>>();
        Assert.False(selector.TryAcquire(new() { Excluded = ImmutableHashSet.Create(id) }, out _));
        Assert.Empty(capture.Logs);
        Assert.Equal(1, capture.Sum("selection.attempts", "NoEligibleBackends"));
        Assert.Equal(1, capture.Sum("selection.exclusions", "caller"));
        if(sampling == ActivitySamplingResult.None) {
            Assert.Empty(capture.Spans);
        } else {
            var span = Assert.Single(capture.Spans);
            if(sampling == ActivitySamplingResult.PropagationData)
                Assert.Empty(span.TagObjects);
            else {
                Assert.Equal(1, span.GetTagItem("load_balancing.excluded"));
                foreach(string field in new[] { "disabled", "draining", "saturated", "cooling", "unready", "filtered" })
                    Assert.Equal(0, span.GetTagItem("load_balancing." + field));
            }
        }
        provider.GetRequiredService<IEndpointPool<string>>().SetEnabled(id, false);
        Assert.Equal(LogLevel.Information, Assert.Single(capture.Logs).Level);
    }

    [Fact]
    public async Task QuotaReportsOneFinalOutcomeAndOwnsItsSelectionChildren() {
        using var capture = new Capture();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(capture);
        EndpointId first = EndpointId.From(PrivateText), second = EndpointId.From("second");
        services.AddLoadBalancing(builder => {
            builder.AddPool<string>([new(first, "first"), new(second, "second")], _ => new FirstPolicy());
            builder.AddEndpointRateLimiting<string>(1, TimeSpan.FromHours(1));
        });
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<IEndpointRateLimitedLoadBalancer<string>>();
        using(var initial = (await quota.AcquireAsync(new() { Excluded = ImmutableHashSet.Create(second) }, Cancellation)).Lease)
            Assert.Equal(first, initial?.EndpointId);
        using(var fallback = (await quota.AcquireAsync(default, Cancellation)).Lease)
            Assert.Equal(second, fallback?.EndpointId);
        Assert.Equal(EndpointQuotaOutcome.QuotaDenied, (await quota.AcquireAsync(default, Cancellation)).Outcome);
        Assert.Equal(EndpointQuotaOutcome.NoEligibleEndpoint,
            (await quota.AcquireAsync(new() { Excluded = ImmutableHashSet.Create(first, second) }, Cancellation)).Outcome);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => quota.AcquireAsync(default, canceled.Token).AsTask());

        var attempts = capture.Spans.Where(span => span.OperationName == "load_balancing.quota.acquire").ToArray();
        Assert.Equal(5, attempts.Length);
        Assert.Equal(new[] { "Acquired", "Acquired", "QuotaDenied", "NoEligibleEndpoint", "Canceled" },
            attempts.Select(span => span.GetTagItem("load_balancing.outcome")));
        Assert.Equal(2, attempts[1].GetTagItem("load_balancing.selection_attempts"));
        Assert.Equal(1, attempts[1].GetTagItem("load_balancing.quota_denials"));
        Assert.Equal(true, attempts[2].GetTagItem("load_balancing.has_retry_after"));
        Assert.Equal(0, attempts[4].GetTagItem("load_balancing.selection_attempts"));
        Assert.All(attempts, span => Assert.Equal(ActivityStatusCode.Unset, span.Status));
        Assert.All(capture.Spans.Where(span => span.OperationName == "load_balancing.select"),
            span => Assert.Contains(attempts, parent => parent.SpanId == span.ParentSpanId));
        Assert.Equal(5, capture.Logs.Count(log => log.Event.Id == 2107 && log.Level == LogLevel.Debug));
        Assert.All(provider.GetRequiredService<IEndpointPool<string>>().Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Logs.Select(log => log.Message)));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Spans.SelectMany(span => span.TagObjects).Select(tag => tag.Value)));
    }

    [Theory]
    [InlineData("operation_cancel", "OperationCanceled", "operation", "operation")]
    [InlineData("operation_fault", "Failed", "operation", null)]
    [InlineData("context_fault", "Failed", "context_factory", null)]
    [InlineData("acquire_fault", "Failed", "acquire", null)]
    [InlineData("policy_fault", "Failed", "acquire", null)]
    public async Task SharedWorkDistinguishesFaultPhaseAndOperationCancellation(string scenario, string outcome,
        string phase, string? cancellationReason) {
        using var capture = new Capture();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(capture);
        services.AddLoadBalancing(builder => {
            builder.AddPool<string>([new(EndpointId.From("worker"), "worker")], _ =>
                scenario == "policy_fault" ? new ThrowingPolicy() : new RoundRobinPolicy<string>(), options => {
                if(scenario == "acquire_fault")
                    options.Selector = new() { Filter = static (IEndpointState<string> _, in LoadBalancingContext _) =>
                        throw new FormatException(PrivateText) };
            });
            builder.AddCoalescingExecutor<int, string, int>((_, _, _) => scenario == "operation_cancel"
                ? ValueTask.FromException<int>(new OperationCanceledException(PrivateText))
                : ValueTask.FromException<int>(new FormatException(PrivateText)), 1, TimeSpan.FromMinutes(1),
                _ => scenario == "context_fault" ? throw new FormatException(PrivateText) : default);
        });
        await using var provider = services.BuildServiceProvider();
        using var parent = new Activity("external-parent").SetIdFormat(ActivityIdFormat.W3C).Start();
        parent.SetTag("external", "untouched");
        var executor = provider.GetRequiredService<ICoalescingExecutor<int, int>>();
        Task<CoalescingResult<int>> run = executor.ExecuteAsync(1, Cancellation);
        if(scenario == "operation_cancel")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        else
            Assert.Equal(PrivateText, (await Assert.ThrowsAsync<FormatException>(() => run)).Message);
        await capture.SharedSpanStopped.Task.WaitAsync(Cancellation);
        Assert.Equal(scenario == "operation_cancel", run.IsCanceled);
        var work = Assert.Single(capture.Spans, span => span.OperationName == "load_balancing.coalesced_work");
        Assert.Equal(outcome, work.GetTagItem("load_balancing.outcome"));
        Assert.Equal(phase, work.GetTagItem("load_balancing.failure_phase"));
        Assert.Equal(cancellationReason, work.GetTagItem("load_balancing.cancellation_reason"));
        Assert.Equal(scenario == "operation_cancel" ? ActivityStatusCode.Unset : ActivityStatusCode.Error, work.Status);
        Assert.Equal(parent.SpanId, work.ParentSpanId);
        Assert.Equal(ActivityStatusCode.Unset, parent.Status);
        Assert.Equal("external", Assert.Single(parent.TagObjects).Key);
        if(scenario is "acquire_fault" or "policy_fault") {
            var selection = Assert.Single(capture.Spans, span => span.OperationName == "load_balancing.select");
            Assert.Equal("Faulted", selection.GetTagItem("load_balancing.outcome"));
            Assert.Equal(scenario == "acquire_fault" ? "filter" : "policy", selection.GetTagItem("load_balancing.failure_phase"));
            Assert.Equal(ActivityStatusCode.Error, selection.Status);
        }
        Assert.All(provider.GetRequiredService<IEndpointPool<string>>().Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Logs.Select(log => log.Message)));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Spans.SelectMany(span => span.TagObjects).Select(tag => tag.Value)));
    }

    [Fact]
    public async Task ShutdownDoesNotEndTheOwnerSpanUntilItsIgnoringOperationReleasesTheLease() {
        using var capture = new Capture();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(capture);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        services.AddLoadBalancing(builder => {
            builder.AddPool<string>([new(EndpointId.From("worker"), "worker")], _ => new RoundRobinPolicy<string>());
            builder.AddCoalescingExecutor<int, string, int>(async (_, _, _) => {
                entered.TrySetResult();
                await release.Task;
                return 1;
            }, 1, TimeSpan.FromMinutes(1));
        });
        await using var provider = services.BuildServiceProvider();
        var executor = provider.GetRequiredService<ICoalescingExecutor<int, int>>();
        Task<CoalescingResult<int>> run = executor.ExecuteAsync(1, Cancellation);
        await entered.Task.WaitAsync(Cancellation);
        Task shutdown = ((IAsyncDisposable)executor).DisposeAsync().AsTask();
        try {
            Assert.False(run.IsCompleted);
            Assert.False(shutdown.IsCompleted);
            Assert.False(capture.SharedSpanStopped.Task.IsCompleted);
            Assert.Equal(1, capture.ActiveLeases());
        } finally {
            release.TrySetResult();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await shutdown.WaitAsync(Cancellation);
        await capture.SharedSpanStopped.Task.WaitAsync(Cancellation);
        var work = Assert.Single(capture.Spans, span => span.OperationName == "load_balancing.coalesced_work");
        Assert.Equal("Stopped", work.GetTagItem("load_balancing.outcome"));
        Assert.Equal("shutdown", work.GetTagItem("load_balancing.cancellation_reason"));
        Assert.Equal(ActivityStatusCode.Unset, work.Status);
        Assert.Equal(0, capture.ActiveLeases());
    }

    [Fact]
    public void EquivalentRefreshPublishesASnapshotWithoutAConfigurationTransition() {
        using var capture = new Capture();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(capture);
        EndpointId first = EndpointId.From("first"), second = EndpointId.From("second");
        EndpointDefinition<string>[] definitions = [new(first, "first"), new(second, "second")];
        services.AddLoadBalancing(builder => builder.AddPool(definitions, _ => new RoundRobinPolicy<string>()));
        using var provider = services.BuildServiceProvider();
        var pool = provider.GetRequiredService<IEndpointPool<string>>();
        var before = pool.Endpoints;
        pool.UpdateEndpoints([new(first, new string("first".ToCharArray())), new(second, "second")]);
        Assert.NotSame(before, pool.Endpoints);
        Assert.Empty(capture.Logs);
        Assert.Equal(0, capture.Sum("endpoint.transitions", "ConfigurationUpdated"));
        pool.UpdateEndpoints([new(second, "second"), new(first, "first")]);
        pool.UpdateEndpoints([new(second, "second") { Weight = 2 }, new(first, "first")]);
        pool.UpdateEndpoints([new(second, "second") { Weight = 2, MaxInFlight = 1 }, new(first, "first")]);
        pool.UpdateEndpoints([new(second, "replacement") { Weight = 2, MaxInFlight = 1 }, new(first, "first")]);
        pool.UpdateEndpoints([new(second, "replacement", isEnabled: false) { Weight = 2, MaxInFlight = 1 }, new(first, "first")]);
        Assert.Equal(5, capture.Sum("endpoint.transitions", "ConfigurationUpdated"));
        Assert.Equal(5, capture.Logs.Count(log => log.Event.Id == 2101));
    }

    [Fact]
    public void ThrowingLogAndActivityListenersDoNotAlterAdmissionOrLeaseRelease() {
        using var capture = new Capture(throwOnLog: true, throwOnStop: true);
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(capture);
        services.AddLoadBalancing(builder => builder.AddPool<string>([new(EndpointId.From("worker"), "worker")],
            _ => new RoundRobinPolicy<string>()));
        using var provider = services.BuildServiceProvider();
        var selector = provider.GetRequiredService<ILoadBalancer<string>>();
        Assert.True(selector.TryAcquire(default, out var lease));
        lease.Dispose();
        Assert.Equal(0, Assert.Single(provider.GetRequiredService<IEndpointPool<string>>().Endpoints).InFlight);
        Assert.Equal(0, capture.ActiveLeases());
        Assert.Equal(1, capture.Sum("selection.attempts", "Selected"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThrowingActivityCallbacksRestoreCallerScopeAndKeepQuotaFallbackSelectionsAsSiblings(bool throwAtStart) {
        using var capture = new Capture(throwOnSelectionStart: throwAtStart, throwOnSelectionStop: !throwAtStart);
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(capture);
        EndpointId first = EndpointId.From("first"), second = EndpointId.From("second");
        services.AddLoadBalancing(builder => {
            builder.AddPool<string>([new(first, "first"), new(second, "second")], _ => new FirstPolicy());
            builder.AddEndpointRateLimiting<string>(1, TimeSpan.FromHours(1));
        });
        using var provider = services.BuildServiceProvider();
        using var parent = new Activity("external-quota-parent").SetIdFormat(ActivityIdFormat.W3C).Start();
        var quota = provider.GetRequiredService<IEndpointRateLimitedLoadBalancer<string>>();
        using(var initial = (await quota.AcquireAsync(new() { Excluded = ImmutableHashSet.Create(second) }, Cancellation)).Lease)
            Assert.Equal(first, initial?.EndpointId);
        Assert.Same(parent, Activity.Current);
        using(var fallback = (await quota.AcquireAsync(default, Cancellation)).Lease)
            Assert.Equal(second, fallback?.EndpointId);
        Assert.Same(parent, Activity.Current);

        var quotaSpans = capture.Spans.Where(span => span.OperationName == "load_balancing.quota.acquire").ToArray();
        Assert.Equal(2, quotaSpans.Length);
        Assert.All(quotaSpans, span => Assert.Equal(parent.SpanId, span.ParentSpanId));
        var selections = capture.Spans.Where(span => span.OperationName == "load_balancing.select").ToArray();
        Assert.Equal(3, selections.Length);
        Assert.Single(selections, span => span.ParentSpanId == quotaSpans[0].SpanId);
        Assert.Equal(2, selections.Count(span => span.ParentSpanId == quotaSpans[1].SpanId));
        Assert.All(selections, span => Assert.Contains(quotaSpans, owner => owner.SpanId == span.ParentSpanId));
        Assert.All(provider.GetRequiredService<IEndpointPool<string>>().Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public async Task QuotaFaultReportsOneFinalErrorSpanAndPreservesTheOriginalException() {
        using var capture = new Capture();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(capture);
        var failure = new FormatException(PrivateText);
        services.AddLoadBalancing(builder => {
            builder.AddPool<string>([new(EndpointId.From("worker"), "worker")], _ => new ThrowingPolicy(failure));
            builder.AddEndpointRateLimiting<string>(1, TimeSpan.FromHours(1));
        });
        using var provider = services.BuildServiceProvider();
        var quota = provider.GetRequiredService<IEndpointRateLimitedLoadBalancer<string>>();
        Assert.Same(failure, await Assert.ThrowsAsync<FormatException>(() => quota.AcquireAsync(default, Cancellation).AsTask()));
        var attempt = Assert.Single(capture.Spans, span => span.OperationName == "load_balancing.quota.acquire");
        Assert.Equal("Faulted", attempt.GetTagItem("load_balancing.outcome"));
        Assert.Equal(1, attempt.GetTagItem("load_balancing.selection_attempts"));
        Assert.Equal(0, attempt.GetTagItem("load_balancing.quota_denials"));
        Assert.Equal(ActivityStatusCode.Error, attempt.Status);
        var selection = Assert.Single(capture.Spans, span => span.OperationName == "load_balancing.select");
        Assert.Equal(attempt.SpanId, selection.ParentSpanId);
        Assert.Equal("policy", selection.GetTagItem("load_balancing.failure_phase"));
        Assert.Single(capture.Logs, log => log.Event.Id == 2107 && log.Message.Contains("Faulted"));
        Assert.All(provider.GetRequiredService<IEndpointPool<string>>().Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Logs.Select(log => log.Message)));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Spans.SelectMany(span => span.TagObjects).Select(tag => tag.Value)));
    }

    private sealed class FirstPolicy : ILoadBalancingPolicy<string> {
        public string Name => "first";
        public IEndpointState<string>? Select(ReadOnlySpan<IEndpointState<string>> candidates, in LoadBalancingContext context) =>
            candidates.IsEmpty ? null : candidates[0];
    }

    private sealed class ThrowingPolicy(Exception? failure = null) : ILoadBalancingPolicy<string> {
        public string Name => "never-export-dynamic-policy-name";
        public IEndpointState<string>? Select(ReadOnlySpan<IEndpointState<string>> candidates, in LoadBalancingContext context) =>
            throw failure ?? new FormatException(PrivateText);
    }

    private sealed class Capture : ILoggerFactory {
        private readonly ActivityListener _activities;
        private readonly MeterListener _meter;
        public ConcurrentQueue<Activity> Spans { get; } = new();
        public ConcurrentQueue<(string Name, double Value, string? Tag)> Measurements { get; } = new();
        public ConcurrentQueue<(EventId Event, LogLevel Level, string Message, ActivityTraceId TraceId, ActivitySpanId SpanId)> Logs { get; } = new();
        public TaskCompletionSource CallerCancellation { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SharedSpanStopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly LogLevel _minimumLevel;
        private readonly bool _throwOnLog;
        public Capture(ActivitySamplingResult sampling = ActivitySamplingResult.AllData, LogLevel minimumLevel = LogLevel.Trace,
            bool throwOnLog = false, bool throwOnStop = false, bool throwOnSelectionStart = false,
            bool throwOnSelectionStop = false) {
            _minimumLevel = minimumLevel;
            _throwOnLog = throwOnLog;
            _activities = new() {
                ShouldListenTo = static source => source.Name == CoreName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => sampling,
                ActivityStarted = activity => {
                    if(throwOnSelectionStart && activity.OperationName == "load_balancing.select")
                        throw new InvalidOperationException("Synthetic start listener failure");
                },
                ActivityStopped = activity => {
                    Spans.Enqueue(activity);
                    if(activity.OperationName == "load_balancing.coalesced_work")
                        SharedSpanStopped.TrySetResult();
                    if(throwOnStop || (throwOnSelectionStop && activity.OperationName == "load_balancing.select"))
                        throw new InvalidOperationException("Synthetic listener failure");
                }
            };
            ActivitySource.AddActivityListener(_activities);
            _meter = new() {
                InstrumentPublished = static (instrument, listener) => {
                    if(instrument.Meter.Name is CoreName or HttpName)
                        listener.EnableMeasurementEvents(instrument);
                }
            };
            _meter.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
                Measurements.Enqueue((instrument.Name, value, tags.IsEmpty ? null : tags[0].Value?.ToString())));
            _meter.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
                Measurements.Enqueue((instrument.Name, value, tags.IsEmpty ? null : tags[0].Value?.ToString())));
            _meter.Start();
        }

        public long ActiveLeases() {
            _meter.RecordObservableInstruments();
            return (long)Measurements.Last(sample => sample.Name.EndsWith("leases.active")).Value;
        }

        public long Sum(string name, string tag) => (long)Measurements
            .Where(sample => sample.Name.EndsWith(name) && sample.Tag == tag).Sum(sample => sample.Value);

        public ILogger CreateLogger(string categoryName) => new Sink(this);
        public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();
        public void Dispose() { _activities.Dispose(); _meter.Dispose(); }

        private sealed class Sink(Capture owner) : ILogger {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= owner._minimumLevel;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> formatter) {
                string message = formatter(state, error);
                var activity = Activity.Current;
                owner.Logs.Enqueue((id, level, message, activity?.TraceId ?? default, activity?.SpanId ?? default));
                if(message.Contains("CallerCanceled", StringComparison.Ordinal))
                    owner.CallerCancellation.TrySetResult();
                if(owner._throwOnLog)
                    throw new InvalidOperationException("Synthetic logger failure");
            }
        }
    }

    private sealed class Backend : HttpMessageHandler {
        public HttpStatusCode Status { get; set; }
        public int Calls { get; private set; }
        public Action? BeforeReply { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            Calls++;
            BeforeReply?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(Status));
        }
    }

    private sealed class ManualTime : TimeProvider {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan span) => _ticks += span.Ticks;
    }
}
