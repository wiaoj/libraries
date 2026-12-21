using Wiaoj.Primitives;

namespace Wiaoj.RateLimiting;

/// <summary>One retained request debit in a sliding-window log.</summary>
/// <param name="Timestamp">When the debit was admitted.</param>
/// <param name="Cost">Units charged by the debit.</param>
internal readonly record struct LogEntry(MonotonicTimestamp Timestamp, int Cost);
