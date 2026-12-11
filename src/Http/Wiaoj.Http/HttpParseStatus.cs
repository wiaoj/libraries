namespace Wiaoj.Http;

// Internal scanner vocabulary. Public operations expose HttpResult<T> cases.
internal enum HttpParseStatus { Absent, Success, Invalid, Unsupported, LimitExceeded }
public enum HttpParseMode { Strict, Tolerant }
