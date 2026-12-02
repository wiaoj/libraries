namespace Wiaoj.Http.Internal;

internal static class HeaderFormatting {
    internal static bool TryCopy(string value, Span<char> destination, out int charsWritten) {
        charsWritten = 0;
        if(!value.AsSpan().TryCopyTo(destination)) return false;
        charsWritten = value.Length;
        return true;
    }
}
