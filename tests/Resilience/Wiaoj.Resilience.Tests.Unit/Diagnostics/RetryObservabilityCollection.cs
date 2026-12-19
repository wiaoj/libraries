using Xunit;

namespace Wiaoj.Resilience.Tests.Unit.Diagnostics;

// These tests listen process-wide for Meter measurements. Retry metrics no longer carry a
// per-operation key, so the collection must run alone for the exact counts to be deterministic.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RetryObservabilityCollection {
    public const string Name = "RetryObservability";
}
