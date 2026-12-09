using System.Diagnostics.CodeAnalysis;
using System.Text;
using Wiaoj.Preconditions;

namespace Wiaoj.Http;

/// <summary>An authentication challenge with either token68 credentials or named parameters.</summary>
public sealed class AuthenticationChallenge {
    internal AuthenticationChallenge(string scheme, string? token68, AuthenticationChallengeParameter[] parameters, int end) {
        this.Scheme = scheme;
        this.Token68 = token68;
        this.Parameters = Array.AsReadOnly(parameters);
        this.End = end;
    }

    /// <summary>The authentication scheme as written.</summary>
    public string Scheme { get; }

    /// <summary>The opaque token68 credentials, or null if none were supplied.</summary>
    public string? Token68 { get; }

    /// <summary>The parameters in wire order, with quoted values unescaped. Repeated names are kept for caller policy.</summary>
    public IReadOnlyList<AuthenticationChallengeParameter> Parameters { get; }

    internal int End { get; }
}

/// <summary>An authentication parameter with its decoded value.</summary>
/// <param name="Name">The case-insensitive parameter name as written.</param>
/// <param name="Value">The token or unescaped quoted-string value.</param>
public readonly record struct AuthenticationChallengeParameter(string Name, string Value);

/// <summary>Reads and edits RFC 9110 authentication challenge field values without interpreting their schemes.</summary>
public static class AuthenticationChallenges {
    public static IReadOnlyList<AuthenticationChallenge> Parse(string fieldValue, HttpInputLimits? limits = null) =>
        Read(fieldValue, limits).GetValueOrThrow();

    public static IReadOnlyList<AuthenticationChallenge> Parse(IEnumerable<string> fieldValues, HttpInputLimits? limits = null) =>
        Read(fieldValues, limits).GetValueOrThrow();

    public static HttpReadResult<IReadOnlyList<AuthenticationChallenge>> Read(string? fieldValue, HttpInputLimits? limits = null) =>
        fieldValue is null ? default : Read(new[] { fieldValue }, limits);

    public static HttpReadResult<IReadOnlyList<AuthenticationChallenge>> Read(IEnumerable<string>? fieldValues, HttpInputLimits? limits = null) {
        if(fieldValues is null) return default;
        limits ??= HttpInputLimits.Unlimited;
        if(ReferenceEquals(limits, HttpInputLimits.Unlimited)) return ReadCore(fieldValues);
        var lines = new List<string>();
        long characters = 0, items = 0;
        foreach(var line in fieldValues) {
            characters += line?.Length ?? 0;
            if(!limits.Allows(characters, items)) return HttpReadResult<IReadOnlyList<AuthenticationChallenge>>.Failure(HttpReadStatus.LimitExceeded);
            var scanner = new Wiaoj.Http.Internal.HeaderListScanner(line, Wiaoj.Http.Internal.HeaderListSyntax.Quoted);
            while(scanner.MoveNext()) if(!limits.Allows(characters, ++items)) return HttpReadResult<IReadOnlyList<AuthenticationChallenge>>.Failure(HttpReadStatus.LimitExceeded);
            lines.Add(line!);
        }
        return ReadCore(lines);
    }

    private static HttpReadResult<IReadOnlyList<AuthenticationChallenge>> ReadCore(IEnumerable<string> fieldValues) =>
        TryRead(fieldValues, out var value) ? HttpReadResult<IReadOnlyList<AuthenticationChallenge>>.Success(value.AsReadOnly())
            : HttpReadResult<IReadOnlyList<AuthenticationChallenge>>.Failure(HttpReadStatus.Invalid);

    // Do not manufacture a quoted value from an unterminated quote on a previous physical field.
    private const char FieldBoundary = '\n';

    /// <summary>Parses all field values in wire order. Returns false without partial results for malformed framing or syntax.</summary>
    public static bool TryParse(string? fieldValue, [NotNullWhen(true)] out IReadOnlyList<AuthenticationChallenge>? challenges,
        HttpInputLimits? limits = null) => Read(fieldValue, limits).TryGetValue(out challenges);

    public static bool TryParse(IEnumerable<string>? fieldValues, [NotNullWhen(true)] out IReadOnlyList<AuthenticationChallenge>? challenges,
        HttpInputLimits? limits = null) => Read(fieldValues, limits).TryGetValue(out challenges);

    /// <summary>
    /// Adds a quoted parameter to each matching challenge that lacks the exact name. Existing token68 challenges cannot
    /// carry parameters. A challenge with repeated names is left intact. A new challenge is appended only if the scheme is absent. Returns false for malformed field
    /// values; the caller should leave the original fields unchanged.
    /// </summary>
    public static bool TryAddParameter(IReadOnlyList<string> fieldValues, string scheme, string name, string value,
        [NotNullWhen(true)] out string[]? edited) {
        Preca.ThrowIfNull(fieldValues);
        ValidateToken(scheme, nameof(scheme));
        ValidateToken(name, nameof(name));
        Preca.ThrowIfNull(value);
        foreach(char c in value) {
            if(!IsQuotedPairChar(c)) throw new ArgumentException("Invalid authentication parameter character.", nameof(value));
        }

        edited = null;
        if(!TryRead(fieldValues, out List<AuthenticationChallenge>? challenges)) return false;

        string parameter = $"{name}=\"{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
        string[] values = [.. fieldValues];
        int field = 0;
        int fieldStart = 0;
        int copied = 0;
        StringBuilder? newField = null;
        bool found = false;
        foreach(AuthenticationChallenge challenge in challenges) {
            if(!challenge.Scheme.Equals(scheme, StringComparison.OrdinalIgnoreCase)) continue;
            found = true;
            if(challenge.Token68 is not null) continue;

            HashSet<string> parameterNames = new(StringComparer.OrdinalIgnoreCase);
            bool hasRepeatedName = challenge.Parameters.Any(p => !parameterNames.Add(p.Name));
            if(hasRepeatedName || parameterNames.Contains(name)) continue;

            while(challenge.End > fieldStart + values[field].Length) {
                int length = values[field].Length;
                if(newField is not null) {
                    newField.Append(values[field].AsSpan(copied));
                    values[field] = newField.ToString();
                    newField = null;
                    copied = 0;
                }
                fieldStart += length + 1;
                field++;
            }

            int insert = challenge.End - fieldStart;
            newField ??= new();
            newField.Append(values[field].AsSpan(copied, insert - copied));
            newField.Append(challenge.Parameters.Count == 0 ? " " : ", ");
            newField.Append(parameter);
            copied = insert;
        }

        if(newField is not null) {
            newField.Append(values[field].AsSpan(copied));
            values[field] = newField.ToString();
        }

        edited = found ? values : [.. values, $"{scheme} {parameter}"];
        return true;
    }

    private static bool TryRead(IEnumerable<string> fieldValues, [NotNullWhen(true)] out List<AuthenticationChallenge>? challenges) {
        challenges = null;
        StringBuilder joined = new();
        bool first = true;
        foreach(string line in fieldValues) {
            if(line is null || line.AsSpan().ContainsAny('\r', '\n')) return false;
            if(!first) joined.Append(FieldBoundary);
            joined.Append(line);
            first = false;
        }

        string input = joined.ToString();
        List<AuthenticationChallenge> results = [];
        int position = 0;
        SkipDelimiters(input, ref position);
        while(position < input.Length) {
            int schemeStart = position;
            if(!ReadToken(input, ref position)) return false;
            int end = position;
            string scheme = input[schemeStart..end];
            bool hasCredentialSpace = position < input.Length && input[position] == ' ';
            SkipWhitespace(input, ref position);
            string? token68 = null;
            List<AuthenticationChallengeParameter> parameters = [];
            bool hasLeadingEmptyParameters = false;
            if(hasCredentialSpace && position < input.Length && IsDelimiter(input[position])) {
                int afterEmptyMembers = position;
                SkipDelimiters(input, ref afterEmptyMembers);
                if(StartsParameter(input, afterEmptyMembers)) {
                    position = afterEmptyMembers;
                    hasLeadingEmptyParameters = true;
                }
            }

            if(position < input.Length && !IsDelimiter(input[position])) {
                if(!hasCredentialSpace) return false;
                if(!hasLeadingEmptyParameters && TryReadToken68(input, ref position, out token68)) {
                    end = position;
                    SkipWhitespace(input, ref position);
                }
                else {
                    while(true) {
                        if(!ReadParameter(input, ref position, out AuthenticationChallengeParameter parameter)) return false;
                        parameters.Add(parameter);
                        end = position;
                        SkipWhitespace(input, ref position);
                        if(position == input.Length) break;
                        if(!IsDelimiter(input[position])) return false;

                        int next = position;
                        SkipDelimiters(input, ref next);
                        if(!StartsParameter(input, next)) break;
                        position = next;
                    }
                }
            }

            results.Add(new(scheme, token68, [.. parameters], end));
            SkipDelimiters(input, ref position);
        }

        challenges = results;
        return true;
    }

    private static bool StartsParameter(string input, int position) {
        if(!ReadToken(input, ref position)) return false;
        SkipWhitespace(input, ref position);
        return position < input.Length && input[position] == '=';
    }

    private static bool ReadParameter(string input, ref int position, out AuthenticationChallengeParameter parameter) {
        parameter = default;
        int start = position;
        if(!ReadToken(input, ref position)) return false;
        string name = input[start..position];
        SkipWhitespace(input, ref position);
        if(position == input.Length || input[position++] != '=') return false;
        SkipWhitespace(input, ref position);
        if(position == input.Length) return false;

        if(input[position] == '"') {
            if(!TryReadQuoted(input, ref position, out string? decoded)) return false;
            parameter = new(name, decoded);
            return true;
        }

        start = position;
        if(!ReadToken(input, ref position)) return false;
        parameter = new(name, input[start..position]);
        return true;
    }

    private static bool TryReadQuoted(string input, ref int position, [NotNullWhen(true)] out string? value) {
        value = null;
        StringBuilder decoded = new();
        position++;
        while(position < input.Length) {
            char c = input[position++];
            if(c == '"') {
                value = decoded.ToString();
                return true;
            }
            if(c == '\\') {
                if(position == input.Length) return false;
                c = input[position++];
            }
            if(!IsQuotedPairChar(c)) return false;
            decoded.Append(c);
        }

        return false;
    }

    private static bool TryReadToken68(string input, ref int position, out string? value) {
        value = null;
        int end = position;
        while(end < input.Length && (char.IsAsciiLetterOrDigit(input[end]) || input[end] is '-' or '.' or '_' or '~' or '+' or '/')) end++;
        if(end == position) return false;
        while(end < input.Length && input[end] == '=') end++;

        int delimiter = end;
        SkipWhitespace(input, ref delimiter);
        if(delimiter < input.Length && !IsDelimiter(input[delimiter])) return false;

        value = input[position..end];
        position = end;
        return true;
    }

    private static void SkipWhitespace(string input, ref int position) {
        while(position < input.Length && input[position] is ' ' or '\t') position++;
    }

    private static void SkipDelimiters(string input, ref int position) {
        while(position < input.Length && (input[position] is ' ' or '\t' || IsDelimiter(input[position]))) position++;
    }

    private static bool IsDelimiter(char value) => value is ',' or FieldBoundary;
    private static bool IsQuotedPairChar(char value) => value == '\t' || value is >= ' ' and <= '~' or >= '\u0080' and <= '\u00ff';

    private static bool ReadToken(string input, ref int position) {
        int start = position;
        while(position < input.Length && IsTokenChar(input[position])) position++;
        return position > start;
    }

    private static bool IsTokenChar(char value) =>
        char.IsAsciiLetterOrDigit(value) || value is '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.' or '^' or '_' or '\u0060' or '|' or '~';

    private static void ValidateToken(string value, string name) {
        if(string.IsNullOrEmpty(value) || !value.All(IsTokenChar)) throw new ArgumentException("Invalid HTTP token.", name);
    }
}
