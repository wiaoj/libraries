namespace Wiaoj.Pagination.AspNetCore.Compatibility;

// Temporary .NET 10 copy of the strict EntityTag formatting and weak matching used by Pagination. See libraries#301.
internal static class PagingEntityTag {
    internal static int GetFormattedLength(int length, bool isWeak) => length + (isWeak ? 4 : 2);

    internal static bool TryFormat(ReadOnlySpan<char> opaque, bool isWeak, Span<char> destination, out int written) {
        written = 0;
        int length = GetFormattedLength(opaque.Length, isWeak);
        if(destination.Length < length || !IsValidOpaque(opaque)) return false;
        ReadOnlySpan<char> prefix = isWeak ? "W/\"" : "\"";
        opaque.CopyTo(destination[prefix.Length..]);
        prefix.CopyTo(destination);
        destination[length - 1] = '"';
        written = length;
        return true;
    }

    internal static bool Matches(string? condition, string currentTag) {
        if(string.IsNullOrWhiteSpace(condition) || !TryRead(currentTag, out var current)) return false;
        var text = condition.AsSpan();
        if(text.Trim(" \t").SequenceEqual("*")) return true;
        int start = 0;
        bool quoted = false;
        for(int i = 0; i < text.Length; i++) {
            if(text[i] == '"') quoted = !quoted;
            if(text[i] != ',' || quoted) continue;
            if(TryRead(text[start..i], out var opaque) && opaque.SequenceEqual(current)) return true;
            start = i + 1;
        }
        return TryRead(text[start..], out var last) && last.SequenceEqual(current);
    }

    private static bool TryRead(ReadOnlySpan<char> value, out ReadOnlySpan<char> opaque) {
        value = value.Trim(" \t");
        if(value.StartsWith("W/", StringComparison.Ordinal)) value = value[2..];
        opaque = default;
        if(value.Length < 2 || value[0] != '"' || value[^1] != '"') return false;
        value = value[1..^1];
        if(!IsValidOpaque(value)) return false;
        opaque = value;
        return true;
    }

    private static bool IsValidOpaque(ReadOnlySpan<char> value) {
        if(value.Length > 128) return false;
        foreach(char c in value) if(c is < '\x21' or '"' or '\x7f' or > '\xff') return false;
        return true;
    }
}
