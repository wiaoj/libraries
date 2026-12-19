using Wiaoj.Preconditions;

namespace Wiaoj.DistributedCounter;

/// <summary>Fluent assertion extensions for <see cref="IDistributedCounter"/>.</summary>
public static class DistributedCounterAssertionExtensions {
    /// <summary>
    /// Asserts that the specified counter has the expected current value.
    /// </summary>
    /// <param name="counter">The counter instance to inspect.</param>
    /// <param name="expectedValue">The expected value.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    public static async ValueTask ShouldHaveValueAsync(
        this IDistributedCounter counter,
        long expectedValue,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(counter);

        CounterValue actual = await counter.GetValueAsync(cancellationToken);
        if(actual.Value != expectedValue) {
            throw new InvalidOperationException($"Expected counter '{counter.Key.Value}' to have value {expectedValue}, but got {actual.Value}.");
        }
    }
}
