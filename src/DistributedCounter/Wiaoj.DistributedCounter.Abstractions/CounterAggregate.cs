namespace Wiaoj.DistributedCounter;

/// <summary>Summarizes a set of distinct counter names returned by a batched read.</summary>
/// <remarks>Missing counters contribute zero. All values are zero when <see cref="Count"/> is zero.</remarks>
/// <param name="Count">The number of distinct requested counter names, including missing counters.</param>
/// <param name="Sum">The exact sum, checked against the signed 64-bit range.</param>
/// <param name="Minimum">The smallest value, or zero for an empty input.</param>
/// <param name="Maximum">The largest value, or zero for an empty input.</param>
public readonly record struct CounterAggregate(int Count, CounterValue Sum, CounterValue Minimum, CounterValue Maximum);
