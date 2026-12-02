using System.Runtime.CompilerServices;

namespace Wiaoj.Http.Internal;

// Bounded, GC-tracked stack storage also supports elements containing object references.
// ValueList<T> owns any pooled overflow; this storage must never escape its caller.
[InlineArray(16)]
internal struct InlineBuffer<T> {
    private T _element0;
}
