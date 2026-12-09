using System.Collections.Immutable;

namespace Wiaoj.Http;

/// <summary>
/// A BCP 47 language tag (RFC 5646) held in its canonical case form, so that two tags that mean
/// the same thing compare equal without a special comparer.
/// </summary>
/// <remarks>
/// <para>
/// Canonicalization is <b>case normalization only</b> (RFC 5646 §2.1.1): primary subtag, extlangs, variants,
/// extensions and private use lowercase, script titlecase, region uppercase. Redundant subtags are neither
/// added nor removed — adding <c>-US</c> to <c>en</c> would claim a fact the input did not state.
/// </para>
/// <para>
/// A tag is accepted when it is <b>well-formed</b> per the RFC 5646 §2.1 grammar, in order: a 2–3 letter
/// language, up to three extlangs, one script, one region, any number of distinct variants, extensions
/// (<c>-u-</c>, <c>-t-</c> ...; each singleton at most once) and finally private use (<c>-x-</c>). Grandfathered
/// tags and 4–8 letter primary subtags are outside this parser's supported subset. Subtags are limited
/// to 8 characters; the 35-character total limit is this library's compatibility restriction.
/// </para>
/// <para>
/// <c>default(LanguageTag)</c> is the empty tag (<see cref="IsEmpty"/>) and is safe to use.
/// Separators other than <c>-</c> (e.g. <c>tr_TR</c>) are not accepted here: tolerant input is a caller's contract.
/// </para>
/// </remarks>
public readonly struct LanguageTag : IEquatable<LanguageTag>
{
    private const int MaxTagLength = 35;
    private const int MaxSubtagCount = (MaxTagLength + 1) / 2;
    private const int MaxSubtagLength = 8;
    private const char Separator = '-';

    private readonly string? _value;

    private LanguageTag(string canonicalValue)
    {
        this._value = canonicalValue;
    }

    /// <summary>Gets the canonical tag, e.g. <c>tr-TR</c>; empty for <c>default</c>.</summary>
    public string Value => this._value ?? string.Empty;

    /// <summary>Gets a value indicating whether this is <c>default(LanguageTag)</c>.</summary>
    public bool IsEmpty => this._value is null;

    /// <summary>Gets the canonical subtags, primary first. Immutable, so it can never disagree with <see cref="Value"/>.</summary>
    public ImmutableArray<string> Subtags => this.IsEmpty ? [] : [.. this.Value.Split(Separator)];

    /// <summary>Gets the primary subtag, e.g. <c>tr</c>; empty for the empty tag.</summary>
    public string PrimarySubtag => this.IsEmpty ? string.Empty : this.Value[..(this.Value.IndexOf(Separator) is int index && index >= 0 ? index : this.Value.Length)];

    /// <summary>Gets a value indicating whether this is the <c>und</c> (undetermined) tag.</summary>
    public bool IsUndetermined => this.Value.AsSpan().StartsWith("und", StringComparison.Ordinal) && (this.Value.Length == 3 || this.Value[3] == Separator);

    /// <summary>Parses a tag, returning <see langword="false"/> when it is not a well-formed BCP 47 tag.</summary>
    public static bool TryParse(string? value, out LanguageTag tag)
    => TryParse(value.AsSpan(), out tag);

    public static bool TryParse(ReadOnlySpan<char> value, out LanguageTag tag) {
        tag = default;

        if(value.IsEmpty || value.Length > MaxTagLength) {
            return false;
        }

        Span<Range> parts = stackalloc Range[MaxSubtagCount];
        int partCount = value.Split(parts, Separator, StringSplitOptions.None);
        Span<char> canonical = stackalloc char[value.Length];
        value.CopyTo(canonical);

        // Rank of the last consumed component, so that components can only appear in grammar order.
        const int RankLanguage = 0, RankExtlang = 1, RankScript = 2, RankRegion = 3, RankVariant = 4;
        var rank = RankLanguage;
        var extlangs = 0;
        var inExtension = false;      // inside the subtags of an extension singleton
        var inPrivateUse = false;     // after -x-
        var subtagsSinceSingleton = 0; // an extension or private-use singleton needs at least one subtag
        ulong seenSingletons = 0;

        for(var i = 0; i < partCount; i++) {
            var part = value[parts[i]];
            var target = canonical[parts[i]];

            if(!IsValidSubtag(part)) {
                return false;
            }

            if(i == 0) {
                if(!IsAllLetters(part) || part.Length is < 2 or > 3) {
                    return false;
                }

                part.ToLowerInvariant(target);
                continue;
            }

            // Private use: everything after -x- is free-form (1–8 alphanumerics), always lowercase.
            if(inPrivateUse) {
                part.ToLowerInvariant(target);
                subtagsSinceSingleton++;
                continue;
            }

            // A singleton starts an extension (or private use), from any position.
            if(part.Length == 1) {
                if(inExtension && subtagsSinceSingleton == 0) {
                    return false; // singleton directly after a singleton
                }

                var lower = char.ToLowerInvariant(part[0]);

                if(lower == 'x') {
                    inPrivateUse = true;
                    inExtension = false;
                } else {
                    var bit = SingletonBit(lower);

                    if((seenSingletons & bit) != 0) {
                        return false; // a singleton may appear at most once
                    }

                    seenSingletons |= bit;
                    inExtension = true;
                }

                target[0] = lower;
                subtagsSinceSingleton = 0;
                continue;
            }

            // Inside an extension: subtags are 2–8 alphanumerics, always lowercase.
            if(inExtension) {
                part.ToLowerInvariant(target);
                subtagsSinceSingleton++;
                continue;
            }

            if(part.Length == 3 && IsAllLetters(part)) {
                if(rank > RankExtlang || extlangs >= 3) {
                    return false;
                }

                part.ToLowerInvariant(target);
                extlangs++;
                rank = RankExtlang;
                continue;
            }

            if(part.Length == 4 && IsAllLetters(part)) {
                if(rank >= RankScript) {
                    return false;
                }

                part.ToLowerInvariant(target);
                target[0] = char.ToUpperInvariant(target[0]);
                rank = RankScript;
                continue;
            }

            if((part.Length == 2 && IsAllLetters(part)) || (part.Length == 3 && IsAllDigits(part))) {
                if(rank >= RankRegion) {
                    return false;
                }

                part.ToUpperInvariant(target);
                rank = RankRegion;
                continue;
            }

            // Variant: 5–8 alphanumerics, or 4 starting with a digit (RFC 5646 §2.1: "1996" is a valid variant).
            if(part.Length is >= 5 and <= 8 || (part.Length == 4 && char.IsAsciiDigit(part[0]))) {
                var variant = part;

                for(var k = 0; k < i; k++) {
                    if(rank == RankVariant && value[parts[k]].Equals(variant, StringComparison.OrdinalIgnoreCase)) {
                        return false; // a variant may appear at most once
                    }
                }

                variant.ToLowerInvariant(target);
                rank = RankVariant;
                continue;
            }

            return false;
        }

        // "en-u" and "en-x" are not tags: the singleton needs at least one subtag.
        if((inExtension || inPrivateUse) && subtagsSinceSingleton == 0) {
            return false;
        }

        tag = new LanguageTag(new string(canonical));
        return true;
    }

    /// <summary>Parses a tag or throws.</summary>
    /// <exception cref="FormatException">The value is not a well-formed BCP 47 tag.</exception>
    public static HttpReadResult<LanguageTag> Read(string? value, HttpInputLimits? limits = null) {
        if(value is null) return default;
        if(!(limits ?? HttpInputLimits.Unlimited).Allows(value.Length, 1)) return HttpReadResult<LanguageTag>.Failure(HttpReadStatus.LimitExceeded);
        return TryParse(value, out var tag) ? HttpReadResult<LanguageTag>.Success(tag) : HttpReadResult<LanguageTag>.Failure(HttpReadStatus.Invalid);
    }
    public static LanguageTag Parse(string value)
    {
        if(!TryParse(value, out var tag)) {
            throw new FormatException($"'{value}' is not a well-formed BCP 47 language tag.");
        }

        return tag;
    }

    /// <summary>
    /// Yields this tag and each prefix formed by dropping the last subtag, longest first —
    /// the candidate walk that RFC 4647 §3.4 lookup matching performs. A prefix that would end in a
    /// singleton (<c>en-u</c>, <c>en-x</c>) is skipped as well: it is not a tag, so it could never match.
    /// </summary>
    public IEnumerable<LanguageTag> FallbackChain() {
        if(IsEmpty) yield break;
        yield return this;
        int length = Value.Length;
        while((length = LanguageMatcher.Parent(Value.AsSpan(0, length)).Length) > 0) {
            yield return new LanguageTag(Value[..length]);
        }
    }

    public bool Equals(LanguageTag other) => string.Equals(this.Value, other.Value, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is LanguageTag other && this.Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(this.Value);

    public override string ToString() => this.Value;

    public static bool operator ==(LanguageTag left, LanguageTag right) => left.Equals(right);

    public static bool operator !=(LanguageTag left, LanguageTag right) => !left.Equals(right);

    private static ulong SingletonBit(char lower) => 1UL << (char.IsAsciiDigit(lower) ? lower - '0' : 10 + (lower - 'a'));

    private static bool IsValidSubtag(ReadOnlySpan<char> value)
    {
        if(value.Length is < 1 or > MaxSubtagLength) {
            return false;
        }

        foreach(var c in value) {
            if(!char.IsAsciiLetterOrDigit(c)) {
                return false;
            }
        }

        return true;
    }

    private static bool IsAllLetters(ReadOnlySpan<char> value)
    {
        foreach(var c in value) {
            if(!char.IsAsciiLetter(c)) {
                return false;
            }
        }

        return value.Length > 0;
    }

    private static bool IsAllDigits(ReadOnlySpan<char> value)
    {
        foreach(var c in value) {
            if(!char.IsAsciiDigit(c)) {
                return false;
            }
        }

        return value.Length > 0;
    }
}
