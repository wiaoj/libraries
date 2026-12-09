using System.Buffers;
using Wiaoj.Http.Internal;
using Wiaoj.Preconditions;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http;

/// <summary>An HTTP entity-tag, with explicit strong and weak comparison semantics.</summary>
public readonly struct EntityTag : IEquatable<EntityTag> {
    private const string WeakPrefix = "W/";
    private const string QuoteText = "\"";
    private const string WeakQuotedPrefix = WeakPrefix + QuoteText;
    private const int MaxOpaqueLength = 128;
    private readonly string? _opaqueTag;
    private EntityTag(string opaqueTag, bool weak) { _opaqueTag = opaqueTag; IsWeak = weak; }
    public string OpaqueTag => _opaqueTag ?? string.Empty;
    public bool IsWeak { get; }
    public bool IsEmpty => _opaqueTag is null;

    public static EntityTag Strong(string opaqueTag) => Create(opaqueTag, false);
    public static EntityTag Weak(string opaqueTag) => Create(opaqueTag, true);
    private static EntityTag Create(string value, bool weak) {
        Preca.ThrowIfNull(value);
        if(!IsValidOpaque(value)) throw new ArgumentException("Invalid entity-tag opaque value.", nameof(value));
        return new(value, weak);
    }

    public static bool TryParse(string? value, out EntityTag tag) => TryParse(value.AsSpan(),out tag,HttpParseMode.Strict);
    public static bool TryParse(string? value, out EntityTag tag, HttpParseMode mode) => TryParse(value.AsSpan(), out tag, mode);
    public static bool TryParse(ReadOnlySpan<char> value, out EntityTag tag) => TryParse(value,out tag,HttpParseMode.Strict);
    public static bool TryParse(ReadOnlySpan<char> value, out EntityTag tag, HttpParseMode mode) {
        if(!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        tag = default;
        if(!TryRead(value, out var opaque, out bool weak, mode)) return false;
        tag = new(opaque.ToString(), weak);
        return true;
    }
    public static EntityTag Parse(string value, HttpParseMode mode = HttpParseMode.Strict) =>
        Read(value, mode: mode).GetValueOrThrow();

    public static HttpResult<EntityTag> Read(string? value, HttpInputLimits? limits = null, HttpParseMode mode = HttpParseMode.Strict) =>
        ResponseHeaderReader.ReadEntityTag(value is null ? null : new[] { value }, limits ?? HttpInputLimits.Unlimited, mode);

    private static bool TryRead(ReadOnlySpan<char> value, out ReadOnlySpan<char> opaque, out bool weak, HttpParseMode mode) {
        value = value.Trim(HttpSyntax.OptionalWhitespace);
        weak = value.StartsWith(WeakPrefix, mode == HttpParseMode.Tolerant ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if(weak) value = value[WeakPrefix.Length..];
        opaque = default;
        if(value.Length < 2 || value[0] != HttpSyntax.Quote || value[^1] != HttpSyntax.Quote) return false;
        value = value[1..^1];
        if(!IsValidOpaque(value)) return false;
        opaque = value;
        return true;
    }
    private static bool IsValidOpaque(ReadOnlySpan<char> value) {
        if(value.Length > MaxOpaqueLength) return false;
        foreach(char c in value) if(c is < '\x21' or HttpSyntax.Quote or '\x7f' or > '\xff') return false;
        return true;
    }
    public static bool IsAny(string? condition) => IsWildcard(condition);

    private static bool IsWildcard(ReadOnlySpan<char> condition) =>
        condition.Trim(HttpSyntax.OptionalWhitespace).SequenceEqual(HttpSyntax.Wildcard);

    internal static IReadOnlyList<EntityTag> ParseList(string? condition) => ParseList(condition,HttpInputLimits.Unlimited,HttpParseMode.Strict);
    internal static IReadOnlyList<EntityTag> ParseList(string? condition, HttpParseMode mode) => ParseList(condition,HttpInputLimits.Unlimited,mode);
    internal static IReadOnlyList<EntityTag> ParseList(string? condition, HttpInputLimits limits) => ParseList(condition,limits,HttpParseMode.Strict);
    internal static IReadOnlyList<EntityTag> ParseList(string? condition, HttpInputLimits limits, HttpParseMode mode) {
        if(TryParseList(condition,out var result,limits,mode)==HttpParseStatus.LimitExceeded) throw new ArgumentException("HTTP input exceeds configured limits.",nameof(condition));
        return result;
    }
    internal static HttpParseStatus TryParseList(string? condition, out IReadOnlyList<EntityTag> result) => TryParseList(condition,out result,HttpInputLimits.Unlimited,HttpParseMode.Strict);
    internal static HttpParseStatus TryParseList(string? condition, out IReadOnlyList<EntityTag> result, HttpParseMode mode) => TryParseList(condition,out result,HttpInputLimits.Unlimited,mode);
    internal static HttpParseStatus TryParseList(string? condition, out IReadOnlyList<EntityTag> result, HttpInputLimits limits) => TryParseList(condition,out result,limits,HttpParseMode.Strict);
    internal static HttpParseStatus TryParseList(string? condition, out IReadOnlyList<EntityTag> result, HttpInputLimits limits, HttpParseMode mode) {
        ArgumentNullException.ThrowIfNull(limits);
        result = Array.Empty<EntityTag>();
        if(!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if(!ReferenceEquals(limits,HttpInputLimits.Unlimited) && (!limits.Allows(condition?.Length ?? 0, 0) || !limits.Allows(condition?.Length ?? 0, CountConditions(condition,limits.MaxItems)))) return HttpParseStatus.LimitExceeded;
        if(string.IsNullOrWhiteSpace(condition) || IsAny(condition)) return HttpParseStatus.Success;
        InlineBuffer<EntityTag> storage = default;
        var tags = new ValueList<EntityTag>(storage);
        try {
            var enumerator = new ConditionEnumerator(condition);
            while(enumerator.MoveNext()) if(TryParse(enumerator.Current, out var tag, mode)) tags.Add(tag);
            result = tags.AsSpan().ToArray();
            return HttpParseStatus.Success;
        } finally { tags.Dispose(); }
    }
    internal static bool IsValidCondition(ReadOnlySpan<char> condition) {
        if(IsWildcard(condition)) return true;
        bool found = false;
        var enumerator = new ConditionEnumerator(condition);
        while(enumerator.MoveNext()) {
            var item = enumerator.Current.Trim(HttpSyntax.OptionalWhitespace);
            if(item.IsEmpty) continue;
            if(!TryRead(item, out _, out _, HttpParseMode.Strict)) return false;
            found = true;
        }
        return found;
    }
    internal static int CountConditions(ReadOnlySpan<char> condition, int maxItems) {
        if(condition.IsWhiteSpace()) return 0;
        int count = 0;
        var enumerator = new ConditionEnumerator(condition);
        while(enumerator.MoveNext()) { count++; if(count > maxItems) break; }
        return count;
    }

    /// <summary>Scans a raw condition without allocating tags, substrings, or a list. Wildcard is caller policy.</summary>
    public static bool MatchesAnyCondition(ReadOnlySpan<char> condition, in EntityTag current) => MatchesCondition(condition, current, false);
    /// <summary>
    /// Tests an If-None-Match field against an existing representation's formatted entity-tag.
    /// Uses weak comparison and accepts a standalone wildcard, without allocating an entity-tag or list.
    /// Returns false if the current tag is invalid. For existence without an entity-tag, use the precondition evaluator.
    /// </summary>
    public static bool MatchesIfNoneMatch(ReadOnlySpan<char> condition, ReadOnlySpan<char> currentTag) {
        if(!TryRead(currentTag, out var currentOpaque, out _, HttpParseMode.Strict)) return false;
        return IsWildcard(condition) || MatchesOpaqueCondition(condition, currentOpaque, strong: false);
    }

    internal static bool MatchesCondition(ReadOnlySpan<char> condition, in EntityTag current, bool strong) =>
        !current.IsEmpty && (!strong || !current.IsWeak) && MatchesOpaqueCondition(condition, current.OpaqueTag, strong);

    private static bool MatchesOpaqueCondition(ReadOnlySpan<char> condition, ReadOnlySpan<char> currentOpaque, bool strong) {
        var enumerator = new ConditionEnumerator(condition);
        while(enumerator.MoveNext()) {
            if(TryRead(enumerator.Current, out var opaque, out bool weak, HttpParseMode.Strict)
                && (!strong || !weak) && opaque.SequenceEqual(currentOpaque)) return true;
        }
        return false;
    }
    public static bool AnyWeaklyMatches(IReadOnlyList<EntityTag> condition, in EntityTag current) {
        for(int i = 0; i < condition.Count; i++) if(condition[i].WeaklyMatches(current)) return true;
        return false;
    }
    public bool WeaklyMatches(in EntityTag other) => !IsEmpty && !other.IsEmpty && OpaqueTag == other.OpaqueTag;
    public bool StronglyMatches(in EntityTag other) => !IsWeak && !other.IsWeak && WeaklyMatches(other);
    public bool Equals(EntityTag other) => IsWeak == other.IsWeak && _opaqueTag == other._opaqueTag;
    public static bool operator ==(EntityTag left, EntityTag right) => left.Equals(right);
    public static bool operator !=(EntityTag left, EntityTag right) => !left.Equals(right);
    public override bool Equals(object? obj) => obj is EntityTag other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(_opaqueTag, IsWeak);
    public override string ToString() => IsEmpty ? throw new InvalidOperationException("A default entity-tag has no wire representation.") : string.Concat(GetPrefix(IsWeak), OpaqueTag, QuoteText);

    /// <summary>Returns the number of characters in this tag's wire representation.</summary>
    public int GetFormattedLength() => IsEmpty ? throw new InvalidOperationException("A default entity-tag has no wire representation.")
        : GetWireLength(OpaqueTag.Length, GetPrefix(IsWeak));

    /// <summary>Returns the buffer length required to format an opaque value of the given length.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The length is negative or exceeds the supported opaque length.</exception>
    public static int GetFormattedLength(int opaqueTagLength, bool isWeak) {
        ArgumentOutOfRangeException.ThrowIfNegative(opaqueTagLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(opaqueTagLength, MaxOpaqueLength);
        return GetWireLength(opaqueTagLength, GetPrefix(isWeak));
    }

    private static string GetPrefix(bool isWeak) => isWeak ? WeakQuotedPrefix : QuoteText;
    private static int GetWireLength(int opaqueTagLength, string prefix) => prefix.Length + opaqueTagLength + QuoteText.Length;

    public bool TryFormat(Span<char> destination, out int charsWritten) {
        if(IsEmpty) { charsWritten = 0; return false; }
        return TryFormatOpaque(OpaqueTag, IsWeak, destination, out charsWritten);
    }

    /// <summary>Formats a caller-provided opaque value without allocating a string.
    /// Returns false without changing the destination if the value is invalid or the buffer is too short.</summary>
    public static bool TryFormat(ReadOnlySpan<char> opaqueTag, bool isWeak, Span<char> destination, out int charsWritten) {
        if(!IsValidOpaque(opaqueTag)) { charsWritten = 0; return false; }
        return TryFormatOpaque(opaqueTag, isWeak, destination, out charsWritten);
    }

    private static bool TryFormatOpaque(ReadOnlySpan<char> opaqueTag, bool isWeak, Span<char> destination, out int charsWritten) {
        charsWritten = 0;
        string prefix = GetPrefix(isWeak);
        int length = GetWireLength(opaqueTag.Length, prefix);
        if(destination.Length < length) return false;
        // Copy the opaque value before writing the prefix, so overlapping spans are also supported.
        opaqueTag.CopyTo(destination[prefix.Length..]);
        prefix.AsSpan().CopyTo(destination);
        destination[length - 1] = HttpSyntax.Quote;
        charsWritten = length;
        return true;
    }

    private ref struct ConditionEnumerator(ReadOnlySpan<char> text) {
        private readonly ReadOnlySpan<char> _text = text;
        private int _offset;
        public ReadOnlySpan<char> Current { get; private set; }
        public bool MoveNext() {
            if(_offset > _text.Length) return false;
            if(_offset == _text.Length) { Current = default; _offset++; return true; }
            int start = _offset;
            bool quoted = false;
            while(_offset < _text.Length) {
                char c = _text[_offset++];
                if(c == HttpSyntax.Quote) quoted = !quoted;
                if(c == HttpSyntax.ListSeparator && !quoted) { Current = _text[start..(_offset - 1)]; return true; }
            }
            Current = _text[start..];
            _offset++;
            return true;
        }
    }
}
