using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Primitives;
using Wiaoj.Resilience.Http;
using Wiaoj.Resilience.Http.Diagnostics;
using Wiaoj.Resilience.Tests.Unit.Helpers;

namespace Wiaoj.Resilience.Tests.Unit.Diagnostics;

public sealed class HttpRetrySuppressionTracingTests {
    [Fact]
    public async Task Concurrent_executions_distinguish_suppressed_retries_from_actual_attempts() {
        var cases = new[] {
            (Name: "response-denied", ThrowsFromTransport: false, Admission: Admission.NotAdmitted),
            (Name: "response-budget-error", ThrowsFromTransport: false, Admission: Admission.Error),
            (Name: "exception-denied", ThrowsFromTransport: true, Admission: Admission.NotAdmitted),
            (Name: "exception-budget-error", ThrowsFromTransport: true, Admission: Admission.Error),
            (Name: "admitted", ThrowsFromTransport: false, Admission: Admission.Allowed)
        };
        string prefix = "budget-observation-" + Guid.NewGuid().ToString("N");
        var stopped = new ConcurrentDictionary<string, Activity>(StringComparer.Ordinal);
        using var listener = new ActivityListener {
            ShouldListenTo = static source => source.Name == HttpResilienceTracing.SourceName,
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => {
                if(activity.GetTagItem(HttpResilienceTracing.Tags.Key) is string key &&
                    key.StartsWith(prefix, StringComparison.Ordinal)) {
                    stopped[key] = activity;
                }
            }
        };
        ActivitySource.AddActivityListener(listener);

        CancellationToken ct = TestContext.Current.CancellationToken;
        var enterTransport = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseTransport = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int initialSends = 0;
        Task[] calls = cases.Select(async scenario => {
            var transportFailure = new HttpRequestException("original transport failure");
            var budget = new SampleBudget(scenario.Admission);
            var transport = new StubHttpMessageHandler(async (_, attempt, token) => {
                if(attempt == 1) {
                    if(Interlocked.Increment(ref initialSends) == cases.Length) {
                        enterTransport.TrySetResult();
                    }

                    await releaseTransport.Task.WaitAsync(token);
                    if(scenario.ThrowsFromTransport) {
                        throw transportFailure;
                    }
                }

                return new HttpResponseMessage(attempt == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
            });
            string key = prefix + ":" + scenario.Name;
            var services = new ServiceCollection();
            services.AddHttpClient(scenario.Name, client => client.BaseAddress = new Uri("http://127.0.0.1"))
                .ConfigurePrimaryHttpMessageHandler(() => transport)
                .AddWiaojResilienceHandler("budget-test", key, pipeline => pipeline.AddRetry(options => {
                    options.Delay = TimeSpan.Zero;
                    options.Jitter = Percentage.Zero;
                    options.MaxRetryAttempts = 1;
                    options.UseRetryBudget(budget);
                }));
            using ServiceProvider provider = services.BuildServiceProvider();
            using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(scenario.Name);

            if(scenario.ThrowsFromTransport) {
                Assert.Same(transportFailure, await Assert.ThrowsAsync<HttpRequestException>(() =>
                    client.GetAsync("/raw-target-not-in-suppression-dimensions", ct)));
            } else {
                using HttpResponseMessage response = await client.GetAsync("/raw-target-not-in-suppression-dimensions", ct);
                Assert.Equal(scenario.Admission == Admission.Allowed ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, response.StatusCode);
            }

            Assert.Equal(1, budget.Calls);
            Activity activity = stopped[key];
            const string suppressed = "http.retry.suppressed";
            Assert.Equal(scenario.Admission == Admission.Allowed ? 2 : 1, transport.CallCount);
            if(scenario.Admission == Admission.Allowed) {
                Assert.Single(activity.Events, item => item.Name == "http.retry.attempt");
                Assert.DoesNotContain(activity.Events, item => item.Name == suppressed);
            } else {
                Assert.DoesNotContain(activity.Events, item => item.Name == "http.retry.attempt");
                ActivityEvent observed = Assert.Single(activity.Events, item => item.Name == suppressed);
                KeyValuePair<string, object?> reason = Assert.Single(observed.Tags);
                Assert.Equal("resilience.suppression_reason", reason.Key);
                Assert.Equal(scenario.Admission == Admission.Error ? "budget_admission_error" : "budget_not_admitted", reason.Value);
            }
        }).ToArray();

        try {
            await enterTransport.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        } finally {
            releaseTransport.TrySetResult();
            await Task.WhenAll(calls).WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.Equal(cases.Length, stopped.Count);
    }

    private enum Admission { Allowed, NotAdmitted, Error }

    private sealed class SampleBudget(Admission outcome) : IRetryBudget {
        public int Calls { get; private set; }

        public ValueTask<bool> TrySpendAsync(CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            this.Calls++;
            return outcome == Admission.Error
                ? ValueTask.FromException<bool>(new TimeoutException("budget provider detail not safe to emit"))
                : ValueTask.FromResult(outcome == Admission.Allowed);
        }
    }
}
