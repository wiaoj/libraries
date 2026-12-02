namespace Wiaoj.Http;

/// <summary>Distinguishes malformed input, bounded-work rejection and valid unsupported features.</summary>
public enum HttpValueParseStatus { Success, Invalid, LimitExceeded, Unsupported }
