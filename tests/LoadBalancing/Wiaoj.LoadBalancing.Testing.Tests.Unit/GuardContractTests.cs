using System.Net;
using Xunit;

namespace Wiaoj.LoadBalancing.Testing.Tests.Unit;

public sealed class GuardContractTests {
    private static readonly KeyValuePair<string, string>[] Backends = [new("primary", "primary.example.test")];

    [Fact]
    public void NullBackendCollectionPrecedesInvalidObservationLimit() {
        Assert.Equal("hostsByLabel", Assert.Throws<ArgumentNullException>(() =>
            new SyntheticBackendHandler(null!, observationLimit: 0)).ParamName);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void ObservationLimitRejectsNonpositiveValuesBeforeEnumeratingBackends(int limit) {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SyntheticBackendHandler([], observationLimit: limit));
        Assert.Equal("observationLimit", error.ParamName);
        Assert.Equal(limit, error.ActualValue);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NullLabelOrHostKeepsItsNullExceptionContract(bool nullLabel) {
        KeyValuePair<string, string>[] backends = [new(nullLabel ? null! : "primary", null!)];
        Assert.Equal(nullLabel ? "label" : "host", Assert.Throws<ArgumentNullException>(() =>
            new SyntheticBackendHandler(backends)).ParamName);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(" ", "")]
    [InlineData("primary", "")]
    [InlineData("primary", "\t")]
    public void EmptyOrWhitespaceLabelPrecedesHostValidation(string label, string host) {
        Assert.Equal(string.IsNullOrWhiteSpace(label) ? "label" : "host", Assert.Throws<ArgumentException>(() =>
            new SyntheticBackendHandler([new KeyValuePair<string, string>(label, host)])).ParamName);
    }

    [Theory]
    [InlineData(199)]
    [InlineData(600)]
    public void InvalidStatusKeepsItsExpressionParameterAndPrecedesLifecycleValidation(int value) {
        using var backend = new SyntheticBackendHandler(Backends, observationLimit: 1);
        backend.Dispose();
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() =>
            backend.SetStatus("unknown", (HttpStatusCode)value));
        Assert.Equal("(int)status", error.ParamName);
        Assert.Equal(value, error.ActualValue);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(599)]
    public void StatusAcceptsInclusiveHttpBoundaries(int value) {
        using var backend = new SyntheticBackendHandler(Backends, observationLimit: 1);
        backend.SetStatus("primary", (HttpStatusCode)value);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(uint.MaxValue)]
    public void InvalidHoldTimeoutPrecedesLifecycleValidation(double milliseconds) {
        using var backend = new SyntheticBackendHandler(Backends);
        backend.Dispose();
        Assert.Equal("timeout", Assert.Throws<ArgumentOutOfRangeException>(() =>
            backend.Hold("unknown", TimeSpan.FromMilliseconds(milliseconds))).ParamName);
    }

    [Fact]
    public void HoldAcceptsMaximumTimerDelay() {
        using var backend = new SyntheticBackendHandler(Backends);
        using BackendHold hold = backend.Hold("primary", TimeSpan.FromMilliseconds(uint.MaxValue - 1));
    }
}
