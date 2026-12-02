using System.Collections;
using Wiaoj.Http.Internal;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http;

/// <summary>A validated language preference. Default has no language and cannot be serialized.</summary>
public readonly struct AcceptLanguagePreference {
    private const string QualityPrefix = ";q=";
    private readonly string? _range;
    public string Range => _range ?? string.Empty;
    public HttpQuality Quality { get; }
    public bool IsEmpty => _range is null;
    public bool IsWildcard => _range == HttpSyntax.Wildcard;
    public AcceptLanguagePreference(LanguageTag language) : this(language, HttpQuality.One) { }
    public AcceptLanguagePreference(LanguageTag language, HttpQuality quality) {
        if(language.IsEmpty) throw new ArgumentException("A language tag is required.", nameof(language));
        _range = language.Value; Quality = quality;
    }
    private AcceptLanguagePreference(HttpQuality quality) { _range = HttpSyntax.Wildcard; Quality = quality; }
    public static AcceptLanguagePreference Wildcard() => new(HttpQuality.One);
    public static AcceptLanguagePreference Wildcard(HttpQuality quality) => new(quality);
    public int GetFormattedLength() {
        if(IsEmpty) throw new InvalidOperationException("A default preference has no wire representation.");
        return Range.Length + (Quality == HttpQuality.One ? 0 : QualityPrefix.Length + Quality.GetFormattedLength());
    }
    public bool TryFormat(Span<char> destination, out int charsWritten) {
        charsWritten = 0;
        if(IsEmpty || destination.Length < GetFormattedLength()) return false;
        Range.AsSpan().CopyTo(destination);
        int offset = Range.Length;
        if(Quality != HttpQuality.One) {
            QualityPrefix.AsSpan().CopyTo(destination[offset..]); offset += QualityPrefix.Length;
            Quality.TryFormat(destination[offset..], out int written); offset += written;
        }
        charsWritten = offset; return true;
    }
    public override string ToString() => string.Create(GetFormattedLength(), this, static (output, value) => value.TryFormat(output, out _));
}

/// <summary>Immutable, nonempty Accept-Language output, sorted by descending weight with stable ties.
/// Duplicates and q=0 exclusions are retained. Construction copies the input.</summary>
public sealed class AcceptLanguageValue : IReadOnlyList<AcceptLanguagePreference> {
    private readonly record struct OrderedPreference(AcceptLanguagePreference Value, int Order);
    private readonly struct PreferenceComparer : IComparer<OrderedPreference> {
        public int Compare(OrderedPreference a, OrderedPreference b) {
            int quality = b.Value.Quality.Thousandths.CompareTo(a.Value.Quality.Thousandths);
            return quality != 0 ? quality : a.Order.CompareTo(b.Order);
        }
    }
    private readonly AcceptLanguagePreference[] _preferences;
    private readonly string _formatted;
    private AcceptLanguageValue(AcceptLanguagePreference[] preferences, int length) {
        _preferences = preferences;
        _formatted = string.Create(length, preferences, static (output, values) => {
            int offset = 0;
            foreach(var value in values) {
                if(offset > 0) { HttpSyntax.ListDelimiter.AsSpan().CopyTo(output[offset..]); offset += HttpSyntax.ListDelimiter.Length; }
                value.TryFormat(output[offset..], out int written); offset += written;
            }
        });
    }
    public static AcceptLanguageValue Create(params ReadOnlySpan<AcceptLanguagePreference> preferences) => Create(HttpInputLimits.Unlimited, preferences);
    public static AcceptLanguageValue Create(HttpInputLimits limits, params ReadOnlySpan<AcceptLanguagePreference> preferences) {
        ArgumentNullException.ThrowIfNull(limits);
        if(preferences.IsEmpty) throw new ArgumentException("At least one preference is required. Remove the header to express absence.", nameof(preferences));
        long length = (preferences.Length - 1L) * HttpSyntax.ListDelimiter.Length;
        foreach(var preference in preferences) {
            if(preference.IsEmpty) throw new ArgumentException("A default preference cannot be serialized.", nameof(preferences));
            length += preference.GetFormattedLength();
        }
        if(!limits.Allows(length, preferences.Length) || length > int.MaxValue) throw new ArgumentException("HTTP output exceeds configured limits.", nameof(preferences));
        InlineBuffer<OrderedPreference> storage = default;
        var values = new ValueList<OrderedPreference>(storage);
        try {
            for(int i = 0; i < preferences.Length; i++) values.Add(new(preferences[i], i));
            values.AsSpan().Sort(new PreferenceComparer());
            var copy = new AcceptLanguagePreference[preferences.Length];
            for(int i = 0; i < copy.Length; i++) copy[i] = values[i].Value;
            return new(copy, (int)length);
        } finally { values.Dispose(); }
    }
    public int Count => _preferences.Length;
    public AcceptLanguagePreference this[int index] => _preferences[index];
    public int GetFormattedLength() => _formatted.Length;
    public bool TryFormat(Span<char> destination, out int charsWritten) => HeaderFormatting.TryCopy(_formatted, destination, out charsWritten);
    public override string ToString() => _formatted;
    public IEnumerator<AcceptLanguagePreference> GetEnumerator() => ((IEnumerable<AcceptLanguagePreference>)_preferences).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
