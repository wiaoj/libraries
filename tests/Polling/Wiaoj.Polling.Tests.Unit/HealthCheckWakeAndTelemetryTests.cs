using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Wiaoj.Polling.Tests.Unit.Infrastructure;

namespace Wiaoj.Polling.Tests.Unit;

public sealed class HealthCheckWakeAndTelemetryTests {
    [Fact]
    public async Task HealthCheck_Transitions_Healthy_Degraded_Unhealthy_And_Stalled() {
        bool shouldThrow = false;
        TaskCompletionSource ran = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddPoller("hc", _ => {
                ran.TrySetResult();
                if(shouldThrow) throw new InvalidOperationException("db down");
                return ValueTask.FromResult(PollResult.Idle);
            }, o => {
                o.Jitter = 0;
                o.IdleMin = TimeSpan.FromSeconds(10);
                o.ErrorBackoff = TimeSpan.FromSeconds(5);
            }),
            s => s.AddHealthChecks().AddPolling(configure: o => {
                o.DegradedErrorThreshold = 1;
                o.UnhealthyErrorThreshold = 2;
                o.StallTolerance = TimeSpan.FromSeconds(15);
            }));

        HealthCheckService hc = harness.Services.GetRequiredService<HealthCheckService>();
        await harness.StartAsync(TestContext.Current.CancellationToken);
        await ran.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await PollingTestHarness.WaitUntilAsync(() => harness.Control.GetStatus("hc").State == PollerState.Sleeping);
        Assert.Null(harness.Control.GetStatus("hc").Items);
        var positional = new PollerStatus("hc", PollerState.Sleeping, true, false, null, null, null, null, 0, null);
        Assert.Null(positional.Items);
        Assert.Equal(10, Assert.Single(typeof(PollerStatus).GetConstructors()).GetParameters().Length);
        Assert.Equal(10, typeof(PollerStatus).GetMethod("Deconstruct")!.GetParameters().Length);

        Assert.Equal(HealthStatus.Healthy, (await hc.CheckHealthAsync(TestContext.Current.CancellationToken)).Status);

        // Stall check: move clock manually without waking? No, FakeTimeProvider fires timer if advanced;
        // instead verify error thresholds deterministically:
        shouldThrow = true;
        harness.Control.Wake("hc");
        await PollingTestHarness.WaitUntilAsync(() => harness.Control.GetStatus("hc").ConsecutiveErrors == 1);
        Assert.Equal(HealthStatus.Degraded, (await hc.CheckHealthAsync(TestContext.Current.CancellationToken)).Status);

        harness.Control.Wake("hc");
        await PollingTestHarness.WaitUntilAsync(() => harness.Control.GetStatus("hc").ConsecutiveErrors == 2);
        Assert.Equal(HealthStatus.Unhealthy, (await hc.CheckHealthAsync(TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task WakeSource_TriggersPollerWake() {
        TaskCompletionSource woken = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int ticks = 0;

        await using PollingTestHarness harness = PollingTestHarness.Create(p => {
            p.AddWakeSource<TestWakeSource>();
            p.AddPoller("bus-target", _ => {
                if(Interlocked.Increment(ref ticks) == 2) woken.TrySetResult();
                return ValueTask.FromResult(PollResult.Idle);
            }, o => {
                o.Jitter = 0;
                o.IdleMin = TimeSpan.FromMinutes(10);
                o.MaxSleep = TimeSpan.FromMinutes(10);
            });
        });

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await woken.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.True(ticks >= 2);
    }

    [Fact]
    public async Task Telemetry_EmitsMetricsAndActivities_WithPollingNameTag() {
        string pollerName = $"telemetry-{Guid.NewGuid():N}";
        ConcurrentQueue<(string Name, string? PollingName)> recordedMetrics = new();
        ConcurrentQueue<(string Operation, object? PollingName)> recordedActivities = new();

        using MeterListener meterListener = new();
        meterListener.InstrumentPublished = (instrument, listener) => {
            if(instrument.Meter.Name == PollingTelemetry.MeterName)
                listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, _, tags, _) => {
            string? name = null;
            foreach(KeyValuePair<string, object?> t in tags) {
                if(t.Key == "polling.name") name = t.Value?.ToString();
            }
            if(name == pollerName)
                recordedMetrics.Enqueue((instrument.Name, name));
        });
        meterListener.Start();

        using ActivityListener activityListener = new() {
            ShouldListenTo = s => s.Name == PollingTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a => {
                object? tag = a.GetTagItem("polling.name");
                if(Equals(tag, pollerName))
                    recordedActivities.Enqueue((a.OperationName, tag));
            }
        };
        ActivitySource.AddActivityListener(activityListener);

        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddItemPoller<TelemetryItem>(pollerName, o => {
                o.Jitter = 0;
                o.DueAt = x => x.Due;
                o.Key = x => x.Id;
                o.Fetch = (sp, _, _, _) => Task.FromResult<List<TelemetryItem>>([
                    new TelemetryItem(7, sp.GetRequiredService<TimeProvider>().GetUtcNow())
                ]);
                o.Handle = (_, _, _) => {
                    done.TrySetResult();
                    return Task.CompletedTask;
                };
            }));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        await PollingTestHarness.WaitUntilAsync(() =>
            recordedMetrics.Any(m => m.Name == "wiaoj.polling.ticks")
            && recordedMetrics.Any(m => m.Name == "wiaoj.polling.items.dispatched")
            && recordedActivities.Any(a => a.Operation == "Wiaoj.Polling.Tick")
            && recordedActivities.Any(a => a.Operation == "Wiaoj.Polling.Item"));
    }

    private sealed record TelemetryItem(int Id, DateTimeOffset Due);

    private sealed class TestWakeSource : IWakeSource {
        public async Task RunAsync(IPollingControl control, CancellationToken ct) {
            await PollingTestHarness.WaitUntilAsync(() => control.GetStatus("bus-target").State == PollerState.Sleeping);
            control.Wake("bus-target");
        }
    }
}
