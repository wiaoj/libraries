namespace Wiaoj.Resilience;

/// <summary>
/// Defines the delay progression strategy used between retry attempts.
/// </summary>
public enum RetryBackoffType {
    /// <summary>Waits the exact configured <see cref="RetryOptions.Delay"/> between every attempt.</summary>
    Constant = 0,

    /// <summary>Increases the delay linearly with each attempt (<c>Delay * attempt</c>).</summary>
    Linear = 1,

    /// <summary>Doubles the delay with each attempt (<c>Delay * 2^(attempt - 1)</c>).</summary>
    Exponential = 2
}