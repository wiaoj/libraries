using System.Globalization;
using Wiaoj.Http.Internal;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http;

public readonly record struct AcceptLanguageRange(string Range, double Quality) {
    public bool IsWildcard => Range == HttpSyntax.Wildcard;
}

/// <summary>Parses language preferences in stable quality order; q=0 exclusions are retained.</summary>
public static class AcceptLanguageHeader {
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
    public static HttpParseStatus TryParse(ReadOnlySpan<char> headerValue, out IReadOnlyList<AcceptLanguageRange> result, HttpInputLimits limits) {
        ArgumentNullException.ThrowIfNull(limits);
        result = Array.Empty<AcceptLanguageRange>();
        if(!limits.Allows(headerValue.Length, 0)) return HttpParseStatus.LimitExceeded;
        if(headerValue.IsWhiteSpace()) return HttpParseStatus.Success;
        int items = 0;
        InlineBuffer<Scored> storage = default;
        var scored = new ValueList<Scored>(storage);
        try {
            foreach(var entry in headerValue.Split(HttpSyntax.ListSeparator)) {
                if(!limits.Allows(headerValue.Length, ++items)) return HttpParseStatus.LimitExceeded;
                var text = headerValue[entry].Trim();
                int separator = text.IndexOf(HttpSyntax.ParameterSeparator);
                var range = (separator < 0 ? text : text[..separator]).Trim();
                double quality = 1d;
                if(range.IsEmpty || (separator >= 0 && !TryReadQuality(text[(separator + 1)..], out quality))) continue;
                string normalized;
                if(range.SequenceEqual(HttpSyntax.Wildcard)) normalized = HttpSyntax.Wildcard;
                else {
                    if(!LanguageTag.TryParse(range, out var tag)) continue;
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
    private static bool TryReadQuality(ReadOnlySpan<char> parameters, out double quality) {
        quality = 1d;
        foreach(var parameter in parameters.Split(HttpSyntax.ParameterSeparator)) {
            var text = parameters[parameter].Trim();
            if(!text.StartsWith(QualityPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            if(!double.TryParse(text[QualityPrefix.Length..].Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double parsed)
                || !double.IsFinite(parsed) || parsed is < 0d or > 1d) return false;
            quality = parsed;
        }
        return true;
    }
}
