using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using System.Text;

namespace Wiaoj.Net;

internal static class OutboundHostPatterns {
    public static FrozenSet<string> Snapshot(IEnumerable<string> patterns) {
        HashSet<string> normalized = new(StringComparer.OrdinalIgnoreCase);

        foreach(string pattern in patterns) {
            if(pattern is null) {
                throw new ArgumentException("An allowed host pattern cannot be null.", "value");
            }

            bool wildcard = pattern.StartsWith("*.", StringComparison.Ordinal);
            string? name = Normalize(wildcard ? pattern[2..] : pattern);
            if(name is null || (wildcard && name.Length > 251)) {
                throw new ArgumentException("An allowed host pattern must be a DNS name or start with a single '*.' label.", "value");
            }

            normalized.Add(wildcard ? "*." + name : name);
        }

        return normalized.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    public static bool Matches(IReadOnlySet<string> patterns, string host) {
        if(patterns.Count == 0 || Normalize(host) is not { } name) {
            return false;
        }

        if(patterns.Contains(name)) {
            return true;
        }

        int dot = name.IndexOf('.');
        return dot >= 0 && patterns.Contains("*" + name[dot..]);
    }

    private static string? Normalize(string host) {
        // GetAscii canonicalizes internationalized names without invoking DNS.
        string ascii = host;
        if(!Ascii.IsValid(host)) {
            try {
                ascii = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(host);
            }
            catch(ArgumentException) {
                return null;
            }
        }

        ReadOnlySpan<char> name = ascii.AsSpan();
        if(name.Length > 0 && name[^1] == '.') {
            name = name[..^1];
        }

        if(name.IsEmpty || name.Length > 253 || IPAddress.TryParse(name, out _)) {
            return null;
        }

        // Validate the DNS labels even for ASCII input: no empty labels, punctuation or edge hyphens.
        int length = 0;
        foreach(char c in name) {
            if(c == '.') {
                if(length == 0) {
                    return null;
                }

                length = 0;
            }
            else {
                if(!(char.IsAsciiLetterOrDigit(c) || c == '-') || ++length > 63) {
                    return null;
                }
            }
        }

        if(length == 0 || name[0] == '-' || name[^1] == '-' ||
           name.Contains(".-", StringComparison.Ordinal) || name.Contains("-.", StringComparison.Ordinal)) {
            return null;
        }

        return name.Length == ascii.Length ? ascii : ascii[..^1];
    }
}
