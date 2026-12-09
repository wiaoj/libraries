namespace Wiaoj.Http;

/// <summary>Diagnostic status shared by HTTP readers. Default is absence, never success.</summary>
public enum HttpReadStatus { Absent, Success, Invalid, Unsupported, LimitExceeded }
public enum HttpParseMode { Strict, Tolerant }
