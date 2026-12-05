namespace Wiaoj.Resilience;

/// <summary>Records an explicit caller decision about replaying the operation concurrently.</summary>
public enum HedgeReplaySafety {
    /// <summary>No replay safety decision was supplied. Hedging cannot start.</summary>
    Unspecified,

    /// <summary>The operation is safe to execute against both endpoints, including concurrently.</summary>
    ReplaySafe,
}
