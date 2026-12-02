namespace Wiaoj.Http;
/// <summary>Parsing work completed or was rejected by a caller-configured limit. Tolerant list parsers skip malformed elements.</summary>
public enum HttpParseStatus { Success, LimitExceeded }
public enum HttpParseMode { Strict, Tolerant }
