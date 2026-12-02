namespace Wiaoj.Http.Internal;

internal enum HeaderListSyntax { Quoted, Link }
internal ref struct HeaderListScanner(ReadOnlySpan<char> text, HeaderListSyntax syntax) {
    private readonly ReadOnlySpan<char> _text = text;
    private readonly HeaderListSyntax _syntax = syntax;
    private int _offset;
    internal ReadOnlySpan<char> Current { get; private set; }
    internal bool MoveNext() {
        if(_offset > _text.Length) return false;
        int start = _offset; bool quoted = false, escaped = false, target = false;
        while(_offset < _text.Length) {
            char c = _text[_offset++];
            if(escaped) { escaped = false; continue; }
            if(quoted && c == '\\') { escaped = true; continue; }
            if(!target && c == '"') { quoted = !quoted; continue; }
            if(!quoted && _syntax == HeaderListSyntax.Link) { if(c == '<') target = true; else if(c == '>') target = false; }
            if(c == ',' && !quoted && !target) { Current = _text[start..(_offset - 1)]; return true; }
        }
        Current = _text[start..]; _offset++; return true;
    }
}
