using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http.Internal;

internal static class HeaderQuotedString {
    internal static HttpParseStatus TryRead(ReadOnlySpan<char> text, out string value, out int consumed) {
        value = string.Empty; consumed = 0;
        if(text.IsEmpty || text[0] != '"') return HttpParseStatus.Invalid;
        using var buffer = new ValueBuffer<char>(text.Length, stackalloc char[256]);
        int written = 0;
        for(int i = 1; i < text.Length; i++) {
            char c = text[i];
            if(c == '"') { value = new(buffer.Span[..written]); consumed = i + 1; return HttpParseStatus.Success; }
            if(c == '\\') { if(++i >= text.Length) return HttpParseStatus.Invalid; c = text[i]; }
            if(c < ' ' && c != '\t' || c == '\x7f') return HttpParseStatus.Invalid;
            if(c == '\t' || c > '~') return HttpParseStatus.Unsupported;
            buffer.Span[written++] = c;
        }
        return HttpParseStatus.Invalid;
    }
}
