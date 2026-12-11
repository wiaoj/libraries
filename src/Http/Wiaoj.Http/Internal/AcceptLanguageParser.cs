using System.Globalization;
using Wiaoj.Http.Internal;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http;

public readonly record struct AcceptLanguageRange(string Range, double Quality) {
    public bool IsWildcard => Range == HttpSyntax.Wildcard;
}

/// <summary>Parses language preferences in stable quality order; q=0 exclusions are retained.</summary>
internal static class AcceptLanguageParser {
    private const string QualityPrefix = "q=";
    private readonly record struct Scored(AcceptLanguageRange Range, int Order);
    private readonly struct QualityComparer : IComparer<Scored> {
        public int Compare(Scored a, Scored b) {
            int quality = b.Range.Quality.CompareTo(a.Range.Quality);
            return quality != 0 ? quality : a.Order.CompareTo(b.Order);
        }
    }
    public static IReadOnlyList<AcceptLanguageRange> Parse(string? headerValue) => Parse(headerValue.AsSpan(),HttpInputLimits.Unlimited);
    public static IReadOnlyList<AcceptLanguageRange> Parse(string? headerValue, HttpInputLimits limits) => Parse(headerValue.AsSpan(),limits);
    public static IReadOnlyList<AcceptLanguageRange> Parse(ReadOnlySpan<char> headerValue) => Parse(headerValue,HttpInputLimits.Unlimited);
    public static IReadOnlyList<AcceptLanguageRange> Parse(ReadOnlySpan<char> headerValue, HttpInputLimits limits) {
        if(TryParse(headerValue,out var result,limits)==HttpParseStatus.LimitExceeded) throw new ArgumentException("HTTP input exceeds configured limits.",nameof(headerValue));
        return result;
    }
    public static HttpParseStatus TryParse(ReadOnlySpan<char> headerValue, out IReadOnlyList<AcceptLanguageRange> result) => TryParse(headerValue,out result,HttpInputLimits.Unlimited);
    public static HttpParseStatus TryParse(ReadOnlySpan<char> headerValue, out IReadOnlyList<AcceptLanguageRange> result, HttpInputLimits limits) =>
        ReadCore(headerValue, out result, limits, HttpParseMode.Tolerant, out _);
    internal static HttpParseStatus ReadCore(ReadOnlySpan<char> headerValue, out IReadOnlyList<AcceptLanguageRange> result,
        HttpInputLimits limits, HttpParseMode mode, out int invalidItems) {
        invalidItems = 0;
        ArgumentNullException.ThrowIfNull(limits);
        result = Array.Empty<AcceptLanguageRange>();
        if(!limits.Allows(headerValue.Length, 0)) return HttpParseStatus.LimitExceeded;
        if(mode == HttpParseMode.Strict) foreach(char character in headerValue)
            if(character != '\t' && (character < ' ' || character > '~')) return HttpParseStatus.Invalid;
        if(headerValue.IsWhiteSpace()) return HttpParseStatus.Success;
        int items = 0;
        InlineBuffer<Scored> storage = default;
        var scored = new ValueList<Scored>(storage);
        try {
            foreach(var entry in headerValue.Split(HttpSyntax.ListSeparator)) {
                if(!limits.Allows(headerValue.Length, ++items)) return HttpParseStatus.LimitExceeded;
                var text = mode == HttpParseMode.Strict ? headerValue[entry].Trim(HttpSyntax.OptionalWhitespace) : headerValue[entry].Trim();
                int separator = text.IndexOf(HttpSyntax.ParameterSeparator);
                var range = separator < 0 ? text : mode == HttpParseMode.Strict ? text[..separator].Trim(HttpSyntax.OptionalWhitespace) : text[..separator].Trim();
                double quality = 1d;
                if(range.IsEmpty) {
                    if(text.IsEmpty) continue;
                    if(mode == HttpParseMode.Strict) return HttpParseStatus.Invalid;
                    invalidItems++; continue;
                }
                if(separator >= 0 && !TryReadQuality(text[(separator + 1)..], out quality, mode)) {
                    if(mode == HttpParseMode.Strict) return HttpParseStatus.Invalid;
                    invalidItems++; continue;
                }
                string normalized;
                if(range.SequenceEqual(HttpSyntax.Wildcard)) normalized = HttpSyntax.Wildcard;
                else {
                    if(!LanguageTag.TryParse(range, out var tag)) {
                        if(mode == HttpParseMode.Strict) return HttpParseStatus.Invalid;
                        invalidItems++; continue;
                    }
                    normalized = tag.Value;
                }
                scored.Add(new(new(normalized, quality), scored.Count));
            }
            if(scored.Count == 0) return HttpParseStatus.Success;
            scored.AsSpan().Sort(new QualityComparer());
            var ranges = new AcceptLanguageRange[scored.Count];
            for(int i = 0; i < ranges.Length; i++) ranges[i] = scored[i].Range;
            result = ranges;
            return HttpParseStatus.Success;
        } finally { scored.Dispose(); }
    }
    private static bool TryReadQuality(ReadOnlySpan<char> parameters, out double quality, HttpParseMode mode) {
        quality = 1d;
        bool seenQuality = false;
        foreach(var parameter in parameters.Split(HttpSyntax.ParameterSeparator)) {
            var text = mode == HttpParseMode.Strict ? parameters[parameter].Trim(HttpSyntax.OptionalWhitespace) : parameters[parameter].Trim();
            if(!text.StartsWith(QualityPrefix, StringComparison.OrdinalIgnoreCase)) {
                if(mode == HttpParseMode.Strict) return false;
                continue;
            }
            if(mode == HttpParseMode.Strict && seenQuality) return false;
            seenQuality = true;
            if(!double.TryParse(text[QualityPrefix.Length..].Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double parsed)
                || !double.IsFinite(parsed) || parsed is < 0d or > 1d) return false;
            if(mode == HttpParseMode.Strict) {
                var digits = text[QualityPrefix.Length..];
                if(!digits.SequenceEqual(digits.Trim())) return false;
                if(digits.IsEmpty || digits[0] is not ('0' or '1') || digits.Length > 5
                    || (digits.Length > 1 && digits[1] != '.')) return false;
                for(int i=2;i<digits.Length;i++) if(!char.IsAsciiDigit(digits[i]) || (digits[0] == '1' && digits[i] != '0')) return false;
            }
            quality = parsed;
        }
        return true;
    }
}
