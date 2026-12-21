using Wiaoj.Resilience.Http;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.Primitives;
using Wiaoj.Resilience.Http.Diagnostics;
using Wiaoj.Resilience.Diagnostics;
using Wiaoj.Resilience.Tests.Unit.Helpers;

namespace Wiaoj.Resilience.Tests.Unit.Diagnostics;

[Collection(RetryObservabilityCollection.Name)]
public sealed class RetryObservabilityTests {
    [Fact]
    public async Task CoreRetry_ShouldEmitRetryMetricsAndTraceEvents() {
        string key = $"obs-core-{Guid.NewGuid():N}";
        long attempts = 0;
        long recoveries = 0;
        List<Activity> capturedActivities = [];

        using MeterListener meterListener = new();
        meterListener.InstrumentPublished = (instrument, listener) => {
            if(instrument.Meter.Name == RetryMetrics.MeterName) {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) => {
            if(instrument.Name == "retry.attempts") {
                Interlocked.Add(ref attempts, measurement);
            }
            else if(instrument.Name == "retry.recoveries") {
                Interlocked.Add(ref recoveries, measurement);
            }
        });
        meterListener.Start();

        using ActivityListener activityListener = new() {
            ShouldListenTo = source => source.Name == RetryTracing.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => {
                if(Equals(activity.GetTagItem("resilience.key"), key)) {
                    lock(capturedActivities) {
                        capturedActivities.Add(activity);
                    }
                }
            }
        };
        ActivitySource.AddActivityListener(activityListener);

        FakeTimeProvider fakeTime = new();
        RetryStrategy strategy = new(new RetryOptions {
            MaxRetryAttempts = 2,
            Delay = TimeSpan.FromMilliseconds(50),
            Jitter = Percentage.Zero
        }, fakeTime);

        int calls = 0;
        int result = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            strategy.ExecuteAsync(key, _ => {
                calls++;
                if(calls <= 2) {
                    throw new TimeoutException("transient");
                }

                return ValueTask.FromResult(1);
            }));

        Assert.Equal(1, result);
        Assert.Equal(2, attempts);
        Assert.Equal(1, recoveries);

        Activity activity = Assert.Single(capturedActivities);
        Assert.Equal(RetryTracing.ExecuteActivityName, activity.OperationName);
        Assert.Equal(RetryTracing.Outcomes.Recovered, activity.GetTagItem(RetryTracing.Tags.Outcome));
        Assert.Equal(2, activity.GetTagItem(RetryTracing.Tags.Attempts));
        Assert.Equal(2, activity.Events.Count(e => e.Name == RetryTracing.AttemptEventName));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CoreRetry_WhenBudgetDenies_ShouldEmitNoAttemptEventOrMetric(bool resultOverload) {
        // CoreRetry_ShouldEmitRetryMetricsAndTraceEvents covers an admitted retry only.
        string key = $"obs-denied-{Guid.NewGuid():N}";
        long attempts = 0;
        List<Activity> capturedActivities = [];

        using MeterListener meterListener = new();
        meterListener.InstrumentPublished = (instrument, listener) => {
            if(instrument.Meter.Name == RetryMetrics.MeterName) {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) => {
            if(instrument.Name == "retry.attempts") {
                Interlocked.Add(ref attempts, measurement);
            }
        });
        meterListener.Start();

        using ActivityListener activityListener = new() {
            ShouldListenTo = source => source.Name == RetryTracing.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => {
                if(Equals(activity.GetTagItem("resilience.key"), key)) {
                    lock(capturedActivities) {
                        capturedActivities.Add(activity);
                    }
                }
            }
        };
        ActivitySource.AddActivityListener(activityListener);

        RetryOptions options = new() { MaxRetryAttempts = 3, Delay = TimeSpan.Zero, Jitter = Percentage.Zero };
        options.UseRetryBudget(new DenyingBudget());
        RetryStrategy strategy = new(options, new FakeTimeProvider());
        InvalidOperationException original = new("transient");
        int calls = 0;

        if(resultOverload) {
            int result = await strategy.ExecuteAsync(key, _ => {
                calls++;
                return ValueTask.FromResult(7);
            }, _ => true);
            Assert.Equal(7, result);
        } else {
            Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() =>
                strategy.ExecuteAsync(key, _ => {
                    calls++;
                    return ValueTask.FromException<int>(original);
                }).AsTask()));
        }

        Assert.Equal(1, calls);
        Assert.Equal(0, attempts);
        Activity activity = Assert.Single(capturedActivities);
        Assert.DoesNotContain(activity.Events, e => e.Name == RetryTracing.AttemptEventName);
    }

    private sealed class DenyingBudget : IRetryBudget {
        public ValueTask<bool> TrySpendAsync(CancellationToken cancellationToken) => ValueTask.FromResult(false);
    }

    [Fact]
    public async Task HttpRetry_ShouldEmitHttpMetricsAndExhaustedTrace() {
        string key = $"obs-http-{Guid.NewGuid():N}";
        long attempts = 0;
        long exhausted = 0;
        List<Activity> capturedActivities = [];

        using MeterListener meterListener = new();
        meterListener.InstrumentPublished = (instrument, listener) => {
            if(instrument.Meter.Name == HttpResilienceMetrics.MeterName) {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) => {
            if(instrument.Name == "http.resilience.retry.attempts") {
                Interlocked.Add(ref attempts, measurement);
            }
            else if(instrument.Name == "http.resilience.retry.exhausted") {
                Interlocked.Add(ref exhausted, measurement);
            }
        });
        meterListener.Start();

        using ActivityListener activityListener = new() {
            ShouldListenTo = source => source.Name == HttpResilienceTracing.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => {
                if(Equals(activity.GetTagItem("resilience.key"), key)) {
                    lock(capturedActivities) {
                        capturedActivities.Add(activity);
                    }
                }
            }
        };
        ActivitySource.AddActivityListener(activityListener);

        FakeTimeProvider fakeTime = new();
        StubHttpMessageHandler stub = new((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(fakeTime);
        services.AddHttpClient("obs-client", c => c.BaseAddress = new Uri("http://localhost"))
            .ConfigurePrimaryHttpMessageHandler(() => stub)
            .AddWiaojResilienceHandler("obs-pipeline", key, pipeline => {
                pipeline.AddRetry(o => {
                    o.MaxRetryAttempts = 2;
                    o.Delay = TimeSpan.FromMilliseconds(50);
                    o.Jitter = Percentage.Zero;
                });
            });

        using ServiceProvider sp = services.BuildServiceProvider();
        HttpClient client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("obs-client");

        HttpResponseMessage response = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            new ValueTask<HttpResponseMessage>(client.GetAsync("/health")));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(2, attempts);
        Assert.Equal(1, exhausted);

        Activity activity = Assert.Single(capturedActivities);
        Assert.Equal(HttpResilienceTracing.ExecuteActivityName, activity.OperationName);
        Assert.Equal(HttpResilienceTracing.Outcomes.Failure, activity.GetTagItem(HttpResilienceTracing.Tags.Outcome));
        Assert.Equal(503, activity.GetTagItem("http.response.status_code"));
        Assert.Equal("obs-pipeline", activity.GetTagItem(HttpResilienceTracing.Tags.Pipeline));
    }

    [Fact]
    public async Task HttpRetry_WhenRequestIsNotEligibleForRetry_ShouldNotEmitRetryActivityOrMetrics() {
        string key = $"obs-skip-{Guid.NewGuid():N}";
        List<Activity> capturedActivities = [];

        using ActivityListener activityListener = new() {
            ShouldListenTo = source => source.Name == HttpResilienceTracing.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => {
                if(Equals(activity.GetTagItem("resilience.key"), key)) {
                    capturedActivities.Add(activity);
                }
            }
        };
        ActivitySource.AddActivityListener(activityListener);

        FakeTimeProvider fakeTime = new();
        StubHttpMessageHandler stub = new((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(fakeTime);
        services.AddHttpClient("skip-client", c => c.BaseAddress = new Uri("http://localhost"))
            .ConfigurePrimaryHttpMessageHandler(() => stub)
            .AddWiaojResilienceHandler("skip-pipeline", key, pipeline => {
                pipeline.AddRetry(o => o.DisableForUnsafeHttpMethods());
            });

        using ServiceProvider sp = services.BuildServiceProvider();
        HttpClient client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("skip-client");

        HttpResponseMessage response = await client.PostAsync("/submit", new StringContent("{}"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Empty(capturedActivities);
    }

}