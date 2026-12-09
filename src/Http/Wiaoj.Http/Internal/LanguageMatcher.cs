namespace Wiaoj.Http;

/// <summary>
/// RFC 4647 §3.4 <b>lookup matching</b> — the fallback rule a label resolver needs.
/// </summary>
/// <remarks>
/// <para>
/// This is deliberately not filtering matching (<c>*</c> wildcards over subtags). Filtering would
/// answer a request for <c>tr-TR</c> with nothing when only <c>tr</c> exists, and a picker full of
/// untranslated text is worse than one honest fallback. Lookup walks the request's prefixes, which
/// is exactly what "serve Turkish to someone asking for Turkish (Turkey)" means.
/// </para>
/// <para>
/// Lookup is purely syntactic: it knows nothing about scripts. <c>zh-TW</c> falls back to <c>zh</c>, not to
/// <c>zh-Hant</c>, because that mapping is language data (likely subtags), not a protocol rule. A caller that
/// has such data resolves the request to a fuller tag first and then calls the matcher.
/// </para>
/// <para>
/// Pass a prebuilt set to the <see cref="IReadOnlySet{T}"/> overloads on a hot path: collection overloads scan without building a temporary set.
/// </para>
/// </remarks>
internal static class LanguageMatcher {
    public static bool TryLookup(LanguageTag requested, IReadOnlyCollection<string> availableTags, out string match) => TryLookup(requested, availableTags, null, out match);
    private static bool TryLookup(LanguageTag requested, IReadOnlyCollection<string> availableTags, IReadOnlyList<AcceptLanguageRange>? ranges, out string match) {
        ArgumentNullException.ThrowIfNull(availableTags);
        if(availableTags is string[] array) return TryLookupSpan(requested, array, ranges, out match);
        if(availableTags is List<string> list) return TryLookupSpan(requested, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list), ranges, out match);
        ReadOnlySpan<char> candidate = requested.Value;
        while(!candidate.IsEmpty) {
            if(ranges is not null && !IsAcceptable(candidate, ranges)) { candidate = Parent(candidate); continue; }
            foreach(string available in availableTags) {
                if(candidate.Equals(available, StringComparison.OrdinalIgnoreCase)) {
                    match = candidate.Length == requested.Value.Length ? requested.Value : candidate.ToString();
                    return true;
                }
            }
            candidate = Parent(candidate);
        }
        match = string.Empty;
        return false;
    }
    public static bool TryLookup(LanguageTag requested, IReadOnlySet<string> availableTags, out string match) => TryLookup(requested, availableTags, null, out match);
    private static bool TryLookup(LanguageTag requested, IReadOnlySet<string> availableTags, IReadOnlyList<AcceptLanguageRange>? ranges, out string match) {
        ArgumentNullException.ThrowIfNull(availableTags);
        ReadOnlySpan<char> candidate = requested.Value;
        while(!candidate.IsEmpty) {
            if(ranges is not null && !IsAcceptable(candidate, ranges)) { candidate = Parent(candidate); continue; }
            bool found;
            if(availableTags is HashSet<string> set && set.TryGetAlternateLookup<ReadOnlySpan<char>>(out var lookup)) found = lookup.Contains(candidate);
            else if(availableTags is System.Collections.Frozen.FrozenSet<string> frozen && frozen.TryGetAlternateLookup<ReadOnlySpan<char>>(out var frozenLookup)) found = frozenLookup.Contains(candidate);
            else found = availableTags.Contains(candidate.Length == requested.Value.Length ? requested.Value : candidate.ToString());
            if(found) { match = candidate.Length == requested.Value.Length ? requested.Value : candidate.ToString(); return true; }
            candidate = Parent(candidate);
        }
        match = string.Empty;
        return false;
    }
    private static bool TryLookupSpan(LanguageTag requested, ReadOnlySpan<string> available, IReadOnlyList<AcceptLanguageRange>? ranges, out string match) {
        ReadOnlySpan<char> candidate = requested.Value;
        while(!candidate.IsEmpty) {
            if(ranges is not null && !IsAcceptable(candidate, ranges)) { candidate = Parent(candidate); continue; }
            foreach(string value in available) if(candidate.Equals(value, StringComparison.OrdinalIgnoreCase)) {
                match = candidate.Length == requested.Value.Length ? requested.Value : candidate.ToString();
                return true;
            }
            candidate = Parent(candidate);
        }
        match = string.Empty; return false;
    }
    internal static ReadOnlySpan<char> Parent(ReadOnlySpan<char> candidate) {
        int last = candidate.LastIndexOf('-');
        if(last < 0) return default;
        candidate = candidate[..last];
        while(!candidate.IsEmpty) {
            last = candidate.LastIndexOf('-');
            if(candidate.Length - last - 1 != 1) break;
            // Validated primary subtags have at least two characters, so a singleton always has a preceding dash.
            candidate = candidate[..last];
        }
        return candidate;
    }
    public static bool TryLookupBest(IReadOnlyList<AcceptLanguageRange> ranges, IReadOnlyCollection<string> available, out string match) {
        foreach(var range in ranges) if(range.Quality is > 0 and <= 1 && !range.IsWildcard && LanguageTag.TryParse(range.Range, out var tag) && TryLookup(tag, available, ranges, out match)) return true;
        match = string.Empty; return false;
    }
    public static bool TryLookupBest(IReadOnlyList<AcceptLanguageRange> ranges, IReadOnlySet<string> available, out string match) {
        foreach(var range in ranges) if(range.Quality is > 0 and <= 1 && !range.IsWildcard && LanguageTag.TryParse(range.Range, out var tag) && TryLookup(tag, available, ranges, out match)) return true;
        match = string.Empty; return false;
    }
    /// <summary>Most specific basic range controls exclusions; a zero wins duplicate ties.
    /// Unmentioned candidates are allowed for lookup fallback. Wildcards are considered only here.</summary>
    public static bool IsAcceptable(string candidate, IReadOnlyList<AcceptLanguageRange> ranges) {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(ranges);
        return IsAcceptable(candidate.AsSpan(), ranges);
    }
    private static bool IsAcceptable(ReadOnlySpan<char> candidate, IReadOnlyList<AcceptLanguageRange> ranges) {
        int specificity = -1;
        bool allowed = true;
        foreach(var range in ranges) {
            if(!double.IsFinite(range.Quality) || range.Quality is < 0 or > 1) continue;
            if(range.Range is null) continue;
            int length = range.IsWildcard ? 0 : range.Range.Length;
            if(!range.IsWildcard && !(candidate.Equals(range.Range, StringComparison.OrdinalIgnoreCase)
                || (candidate.Length > length && candidate[length] == '-' && candidate[..length].Equals(range.Range, StringComparison.OrdinalIgnoreCase)))) continue;
            if(length > specificity) { specificity = length; allowed = range.Quality > 0; }
            else if(length == specificity && range.Quality == 0) allowed = false;
        }
        return allowed;
    }
    /// <summary>Lookup explicit ranges first, then use the caller's default for wildcard/no match,
    /// provided that default is not excluded. Returns false when no acceptable result exists.</summary>
    public static bool TryNegotiate(IReadOnlyList<AcceptLanguageRange> ranges, IReadOnlyCollection<string> available,
        string? defaultLanguage, out string match) {
        if(TryLookupBest(ranges, available, out match)) return true;
        if(defaultLanguage is not null && IsAcceptable(defaultLanguage, ranges)) {
            foreach(string value in available) if(value.Equals(defaultLanguage, StringComparison.OrdinalIgnoreCase)) { match = value; return true; }
        }
        match = string.Empty;
        return false;
    }
}
