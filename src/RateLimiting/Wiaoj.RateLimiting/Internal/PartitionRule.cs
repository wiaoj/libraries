namespace Wiaoj.RateLimiting.Internal;

/// <summary>One node of a flattened partition policy tree.</summary>
/// <typeparam name="TRequest">The request being partitioned.</typeparam>
/// <typeparam name="TSettings">The settings carried by the node.</typeparam>
/// <param name="Parent">Index of the parent rule; the root is zero.</param>
/// <param name="Select">Selector for a child key, or null when the node inherits its parent key.</param>
/// <param name="Settings">Settings for the node, if it has any.</param>
/// <param name="Condition">Predicate that decides whether the subtree participates.</param>
/// <param name="SubtreeEnd">Exclusive end index of the subtree when <paramref name="Condition"/> is set.</param>
internal sealed record PartitionRule<TRequest, TSettings>(
    int Parent,
    IPartitionSelector<TRequest>? Select,
    TSettings? Settings,
    Func<TRequest, bool>? Condition,
    int SubtreeEnd = 0)
    where TSettings : class;
