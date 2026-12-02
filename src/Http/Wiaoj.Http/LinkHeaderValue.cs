using System.Collections;
using Wiaoj.Http.Internal;

namespace Wiaoj.Http;

/// <summary>A validated Link target/relation pair. Default is invalid.</summary>
public readonly struct LinkValue {
    private readonly string? _uri, _relation;
    private readonly int _formattedLength;
    public string Uri => _uri ?? string.Empty;
    public string Relation => _relation ?? string.Empty;
    public bool IsEmpty => _uri is null;
    public LinkValue(string uri, string relation) {
        _formattedLength = LinkHeader.GetFormattedLength(uri, relation);
        _uri = uri; _relation = relation;
    }
    public int GetFormattedLength() => IsEmpty ? throw new InvalidOperationException("A default link has no wire representation.") : _formattedLength;
    public bool TryFormat(Span<char> destination, out int charsWritten) {
        charsWritten = 0;
        if(IsEmpty || destination.Length < _formattedLength) return false;
        LinkHeader.WriteValidated(destination, Uri, Relation);
        charsWritten = _formattedLength; return true;
    }
    public override string ToString() => string.Create(GetFormattedLength(), this, static (output, value) => value.TryFormat(output, out _));
}

/// <summary>Immutable nonempty Link output. Input order and repeated relations are retained.</summary>
public sealed class LinkHeaderValue : IReadOnlyList<LinkValue> {
    private readonly LinkValue[] _links;
    private readonly string _formatted;
    private LinkHeaderValue(LinkValue[] links, int length) {
        _links = links;
        _formatted = string.Create(length, links, static (output, values) => {
            int offset = 0;
            foreach(var value in values) {
                if(offset > 0) { HttpSyntax.ListDelimiter.AsSpan().CopyTo(output[offset..]); offset += HttpSyntax.ListDelimiter.Length; }
                value.TryFormat(output[offset..], out int written); offset += written;
            }
        });
    }
    public static LinkHeaderValue Create(params ReadOnlySpan<LinkValue> links) => Create(HttpInputLimits.Unlimited, links);
    public static LinkHeaderValue Create(HttpInputLimits limits, params ReadOnlySpan<LinkValue> links) {
        ArgumentNullException.ThrowIfNull(limits);
        if(links.IsEmpty) throw new ArgumentException("At least one link is required.", nameof(links));
        long length = (links.Length - 1L) * HttpSyntax.ListDelimiter.Length;
        foreach(var link in links) {
            if(link.IsEmpty) throw new ArgumentException("A default link cannot be serialized.", nameof(links));
            length += link.GetFormattedLength();
        }
        if(!limits.Allows(length, links.Length) || length > int.MaxValue) throw new ArgumentException("HTTP output exceeds configured limits.", nameof(links));
        return new(links.ToArray(), (int)length);
    }
    public int Count => _links.Length;
    public LinkValue this[int index] => _links[index];
    public int GetFormattedLength() => _formatted.Length;
    public bool TryFormat(Span<char> destination, out int charsWritten) => HeaderFormatting.TryCopy(_formatted, destination, out charsWritten);
    public override string ToString() => _formatted;
    public IEnumerator<LinkValue> GetEnumerator() => ((IEnumerable<LinkValue>)_links).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
