namespace Wiaoj.Http;

public enum PreconditionHeader { IfMatch, IfNoneMatch, IfUnmodifiedSince, IfModifiedSince }

/// <summary>A transport-independent view of header lines. A present empty header has one empty value.</summary>
public interface IPreconditionHeaders {
    int GetCount(PreconditionHeader header);
    string? GetValue(PreconditionHeader header, int index);
}
