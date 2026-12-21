using System.Runtime.CompilerServices;

namespace Wiaoj.RateLimiting.Internal;

/// <summary>
/// Bounded stack storage for one resolved rule tree. Most policies have few scopes, so the common
/// buffer stays small; a policy has at most 64 scopes.
/// </summary>
[InlineArray(8)]
internal struct SmallPartitionKeyBuffer {
    private string? _element;
}
