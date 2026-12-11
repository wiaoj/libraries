using System.Collections.Frozen;

namespace Wiaoj.Http;

/// <summary>A reusable immutable language index. Build once; lookups do not allocate candidate strings.</summary>
public sealed class LanguageCatalog {
    private readonly FrozenDictionary<string, string> _languages;
    private readonly string[] _available;
    public LanguageCatalog(IEnumerable<string> languages) {
        ArgumentNullException.ThrowIfNull(languages);
        var index = new Dictionary<string, string>(languages.TryGetNonEnumeratedCount(out int count) ? count : 0, StringComparer.OrdinalIgnoreCase);
        foreach(string language in languages) {
            string canonical = LanguageTag.Parse(language).Value;
            index.TryAdd(canonical, canonical);
        }
        _available = index.Keys.ToArray();
        _languages = index.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
    public static LanguageCatalog Create(params ReadOnlySpan<string> languages) => new(languages.ToArray());
    public HttpResult<string> Negotiate(AcceptLanguage preferences, string? fallback = null) {
        ArgumentNullException.ThrowIfNull(preferences);
        return LanguageMatcher.TryNegotiate(preferences, _available, fallback, out var language)
            ? new HttpSuccess<string>(language) : new HttpNotAcceptable();
    }
    public HttpResult<string> Negotiate(string? acceptLanguage, string? fallback = null, HttpInputLimits? limits = null) {
        var read = AcceptLanguage.Read(acceptLanguage ?? "", limits, HttpParseMode.Tolerant);
        if(read is HttpLimitExceeded) return new HttpLimitExceeded();
        var selected = Negotiate(read.Value, fallback);
        return selected.TryGetValue(out var language) ? new HttpSuccess<string>(language, read.Diagnostics) : selected;
    }
    public int Count => _languages.Count;
    public bool TryLookup(LanguageTag requested, out string match) {
        var lookup = _languages.GetAlternateLookup<ReadOnlySpan<char>>();
        ReadOnlySpan<char> candidate = requested.Value;
        while(!candidate.IsEmpty) {
            if(lookup.TryGetValue(candidate, out match!)) return true;
            candidate = LanguageMatcher.Parent(candidate);
        }
        match = string.Empty;
        return false;
    }
}
