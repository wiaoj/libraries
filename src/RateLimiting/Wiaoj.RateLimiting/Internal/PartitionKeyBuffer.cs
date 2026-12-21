using System.Runtime.CompilerServices;

namespace Wiaoj.RateLimiting.Internal;

/// <summary>Stack storage for a resolved rule tree at the maximum rule count.</summary>
[InlineArray(PartitionKey.MaxRules)]
internal struct PartitionKeyBuffer {
    private string? _element;
}
