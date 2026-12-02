using System.Collections.Frozen;

namespace Wiaoj.Http;

/// <summary>A reusable immutable language index. Build once; lookups do not allocate candidate strings.</summary>
public sealed class LanguageCatalog {
    private readonly FrozenDictionary<string, string> _languages;
    public LanguageCatalog(IEnumerable<string> languages) {
        ArgumentNullException.ThrowIfNull(languages);
        var index = new Dictionary<string, string>(languages.TryGetNonEnumeratedCount(out int count) ? count : 0, StringComparer.OrdinalIgnoreCase);
        foreach(string language in languages) {
            string canonical = LanguageTag.Parse(language).Value;
            index.TryAdd(canonical, canonical);
        }
        _languages = index.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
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
