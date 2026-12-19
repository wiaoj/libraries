using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using System.Diagnostics.Metrics;
using Wiaoj.DistributedCounter;
using Xunit;

namespace Wiaoj.Resilience.Tests.Unit.Diagnostics;

/// <summary>
/// Pins the emitted instrument names to the OpenTelemetry naming convention: lowercase, dot-separated
/// namespaces, snake_case within a segment, and no Prometheus-style ".total" suffix (exporters append
/// their own). These names are a public contract — dashboards and alerts break silently when they drift.
/// </summary>
[Collection(ResilienceTracingCollection.Name)]
[Trait("Category", "Unit")]
[Trait("Feature", "Resilience")]
[Trait("Component", "Tracing")]
public sealed class ResilienceInstrumentNamingTests {

    private const string MeterName = "Wiaoj.Resilience";

    /// <summary>
    /// Drives one decision through the public API so the static metrics class is initialized and its
    /// instruments exist, then reports what the meter has published.
    /// </summary>
    private static async Task<IReadOnlyList<string>> PublishedInstrumentNamesAsync() {
        ServiceCollection services = new();
        services.AddDistributedCounter(c => c.UseInMemory());
        using ServiceProvider provider = services.BuildServiceProvider();
        IDistributedCounterFactory counterFactory = provider.GetRequiredService<IDistributedCounterFactory>();

        ConsecutiveFailuresCircuitBreaker breaker = new(
            counterFactory,
            new CircuitBreakerOptions(),
            TimeProvider.System,
            NullLogger<ConsecutiveFailuresCircuitBreaker>.Instance);

        await breaker.TryAcquireAsync("instrument-naming-probe", TestContext.Current.CancellationToken);

        List<string> observed = [];

        using MeterListener listener = new() {
            InstrumentPublished = (instrument, _) => {
                if(instrument.Meter.Name == MeterName) {
                    lock(observed) {
                        observed.Add(instrument.Name);
                    }
                }
            }
        };

        listener.Start();
        return observed;
    }

    [Fact]
    public async Task Meter_PublishesTheExpectedInstrumentNames() {
        IReadOnlyList<string> observed = await PublishedInstrumentNamesAsync();

        Assert.Contains("circuit_breaker.decisions", observed);
        Assert.Contains("circuit_breaker.trips", observed);
        Assert.Contains("circuit_breaker.successes", observed);
        Assert.Contains("circuit_breaker.failures", observed);
        Assert.DoesNotContain("circuit_breaker.state", observed);
    }

    [Fact]
    public async Task Meter_AggregatesTwoHostsWithoutIdentifyingKeysOrReplayingDisabledHistory() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const string breakerName = "meter-contract";
        using ServiceProvider firstHost = BuildHost();
        using ServiceProvider secondHost = BuildHost();
        ICircuitBreaker first = firstHost.GetRequiredService<ICircuitBreakerFactory>().Create(breakerName);
        ICircuitBreaker second = secondHost.GetRequiredService<ICircuitBreakerFactory>().Create(breakerName);

        Assert.True((await first.TryAcquireAsync("unobserved-first", ct)).IsAllowed);
        Assert.True((await second.TryAcquireAsync("unobserved-second", ct)).IsAllowed);

        List<(string Name, long Value, KeyValuePair<string, object?>[] Tags)> observed = [];
        List<string> observables = [];
        using MeterListener listener = new() {
            InstrumentPublished = (instrument, currentListener) => {
                if(instrument.Meter.Name != MeterName) {
                    return;
                }

                if(instrument.IsObservable) {
                    observables.Add(instrument.Name);
                }

                currentListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            observed.Add((instrument.Name, value, tags.ToArray())));
        listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) =>
            observed.Add((instrument.Name, value, tags.ToArray())));
        listener.Start();
        listener.RecordObservableInstruments();

        Assert.Empty(observables);
        Assert.Empty(observed);

        await UseAsync(first, "private-first-key");
        await UseAsync(second, "private-second-key");

        Assert.All(observed, item => Assert.Equal(1L, item.Value));
        AssertInstrument("circuit_breaker.decisions", 4,
            ("resilience.strategy", "ConsecutiveFailures"),
            ("resilience.circuit_state", nameof(CircuitState.Closed)),
            ("resilience.decision", "allowed"),
            ("resilience.circuit_state", nameof(CircuitState.Open)),
            ("resilience.decision", "denied"));
        Assert.Equal(2, observed.Count(item => item.Name == "circuit_breaker.decisions" &&
            item.Tags.Contains(new KeyValuePair<string, object?>("resilience.decision", "denied"))));
        AssertInstrument("circuit_breaker.trips", 2,
            ("resilience.strategy", "ConsecutiveFailures"),
            ("resilience.trip_reason", "ConsecutiveFailuresThresholdExceeded"));
        AssertInstrument("circuit_breaker.successes", 2,
            ("resilience.strategy", "ConsecutiveFailures"),
            ("resilience.recovered", false));
        AssertInstrument("circuit_breaker.failures", 4, ("resilience.strategy", "ConsecutiveFailures"));
        Assert.Equal(12, observed.Count);

        static ServiceProvider BuildHost() {
            ServiceCollection services = new();
            services.AddLogging();
            services.AddDistributedCounter(counter => counter.UseInMemory());
            services.AddSingleton<TimeProvider>(new FakeTimeProvider());
            services.AddWiaojResilience(resilience => resilience.AddConsecutiveBreaker(breakerName, options => {
                options.FailureThreshold = 2;
                options.BreakDuration = TimeSpan.FromMinutes(1);
            }));
            return services.BuildServiceProvider();
        }

        async Task UseAsync(ICircuitBreaker breaker, string key) {
            Assert.True((await breaker.TryAcquireAsync(key, ct)).IsAllowed);
            await breaker.OnSuccessAsync(key, ct);
            await breaker.OnFailureAsync(key, ct);
            await breaker.OnFailureAsync(key, ct);
            Assert.False((await breaker.TryAcquireAsync(key, ct)).IsAllowed);
        }

        void AssertInstrument(string name, int count, params (string Key, object Value)[] allowedTags) {
            KeyValuePair<string, object?>[][] measurements = observed.Where(item => item.Name == name)
                .Select(item => item.Tags).ToArray();
            Assert.Equal(count, measurements.Length);
            foreach(KeyValuePair<string, object?>[] tags in measurements) {
                Assert.Equal(allowedTags.Select(tag => tag.Key).Distinct().Order(), tags.Select(tag => tag.Key).Order());
                Assert.All(tags, tag => Assert.Contains(allowedTags, allowed => allowed.Key == tag.Key && Equals(allowed.Value, tag.Value)));
            }
        }
    }

    [Fact]
    public async Task Meter_PublishesNoInstrumentThatDeviatesFromTheConvention() {
        IReadOnlyList<string> observed = await PublishedInstrumentNamesAsync();

        Assert.NotEmpty(observed);

        foreach(string name in observed) {
            Assert.Equal(name.ToLowerInvariant(), name);
            Assert.StartsWith("circuit_breaker.", name);
            Assert.False(
                name.EndsWith(".total", StringComparison.Ordinal),
                $"'{name}' carries a Prometheus-style .total suffix; OTel exporters append their own.");
        }
    }
}
