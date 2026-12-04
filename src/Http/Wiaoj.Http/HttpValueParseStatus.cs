namespace Wiaoj.Http;

/// <summary>Distinguishes missing and malformed input, bounded-work rejection and valid unsupported features.</summary>
public enum HttpValueParseStatus { Success, Invalid, LimitExceeded, Unsupported, Absent }
