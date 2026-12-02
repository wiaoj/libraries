using Microsoft.AspNetCore.Http;

namespace Wiaoj.Http.AspNetCore;

public static class HeaderDictionaryExtensions {
    /// <summary>Merges missing Vary fields. An already sufficient header is left untouched without allocating.</summary>
    public static void AppendVary(this IHeaderDictionary headers, params ReadOnlySpan<string> fields) {
        if(fields.IsEmpty) return;
        var existing = headers.Vary;
        bool allFound = true;
        foreach(string field in fields) {
            var trimmed = field.AsSpan().Trim();
            if(!VaryList.IsValidFieldName(trimmed)) throw new ArgumentException("Invalid HTTP field name.", nameof(fields));
            bool found = false;
            for(int i = 0; i < existing.Count; i++) if(VaryList.HeaderContains(existing[i], trimmed)) { found = true; break; }
            allFound &= found;
        }
        if(!allFound) headers.Vary = VaryList.Merge(existing.ToString(), fields).ToString();
    }
}
