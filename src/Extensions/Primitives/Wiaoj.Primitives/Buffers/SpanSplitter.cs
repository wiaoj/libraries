using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Wiaoj.Primitives.Buffers;

/// <summary>
/// Strategy that locates the next separator in a span.
/// Implemented by small structs so that the JIT specializes <see cref="SpanSplitter{TSeparator}"/>
/// per separator kind and the search call is devirtualized and inlined.
/// </summary>
[Experimental("WIAOJ_SPNSPLTTR")]
public interface ISplitSeparator {
    /// <summary>Finds the first separator in <paramref name="span"/>.</summary>
    /// <param name="span">The span to search.</param>
    /// <param name="separatorLength">The length of the separator that was found.</param>
    /// <returns>The index of the separator, or -1 if none was found.</returns>
    int IndexOf(ReadOnlySpan<char> span, out int separatorLength);
}

/// <summary>Separator strategy for a single character.</summary>
/// <remarks>Creates a strategy that splits on <paramref name="separator"/>.</remarks>
[Experimental("WIAOJ_SPNSPLTTR")]
public readonly struct CharSeparator(char separator) : ISplitSeparator {
    private readonly char _separator = separator;

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int IndexOf(ReadOnlySpan<char> span, out int separatorLength) {
        separatorLength = 1;
        return span.IndexOf(this._separator);
    }
}

/// <summary>Separator strategy for any of a set of characters, backed by <see cref="SearchValues{Char}"/>.</summary>
[Experimental("WIAOJ_SPNSPLTTR")]
public readonly struct AnySeparator : ISplitSeparator {
    private readonly SearchValues<char> _searchValues;

    /// <summary>Creates a strategy that splits on any character contained in <paramref name="searchValues"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="searchValues"/> is <see langword="null"/>.</exception>
    public AnySeparator(SearchValues<char> searchValues) {
        Preca.ThrowIfNull(searchValues);
        this._searchValues = searchValues;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int IndexOf(ReadOnlySpan<char> span, out int separatorLength) {
        separatorLength = 1;
        return span.IndexOfAny(this._searchValues);
    }
}

/// <summary>
/// Separator strategy for a multi-character sequence.
/// An empty sequence never matches, so the whole input is returned as one entry.
/// </summary>
[Experimental("WIAOJ_SPNSPLTTR")]
public readonly ref struct SequenceSeparator : ISplitSeparator {
    private readonly ReadOnlySpan<char> _separator;

    /// <summary>Creates a strategy that splits on the exact sequence <paramref name="separator"/>.</summary>
    public SequenceSeparator(ReadOnlySpan<char> separator) {
        this._separator = separator;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int IndexOf(ReadOnlySpan<char> span, out int separatorLength) {
        separatorLength = this._separator.Length;
        return separatorLength == 0 ? -1 : span.IndexOf(this._separator);
    }
}

/// <summary>
/// A high-performance, zero-allocation splitter for <see cref="ReadOnlySpan{Char}"/>.
/// It uses the enumerator pattern, so it can be used in <c>foreach</c> loops without any heap allocations.
/// </summary>
/// <typeparam name="TSeparator">The separator strategy (<see cref="CharSeparator"/>, <see cref="AnySeparator"/>, <see cref="SequenceSeparator"/>).</typeparam>
/// <remarks>
/// Semantics follow <see cref="string.Split(char, StringSplitOptions)"/>:
/// an empty input yields a single empty entry (or nothing when empty entries are removed),
/// and a trailing separator yields a trailing empty entry.
/// <para>
/// Option order: entries are trimmed first (<see cref="StringSplitOptions.TrimEntries"/>),
/// then empty entries are removed (<see cref="StringSplitOptions.RemoveEmptyEntries"/>).
/// </para>
/// <para>
/// When <c>count</c> is specified, at most <c>count</c> entries are produced and the last one contains
/// the unsplit remainder of the input.
/// </para>
/// </remarks>
[Experimental("WIAOJ_SPNSPLTTR")]
public ref struct SpanSplitter<TSeparator> where TSeparator : struct, ISplitSeparator, allows ref struct {
    private readonly ReadOnlySpan<char> _original;
    private readonly TSeparator _separator;
    private readonly bool _removeEmptyEntries;
    private readonly bool _trimEntries;
    private readonly int _maxCount;

    // Start index of the next segment. A value greater than _original.Length means the enumeration is finished.
    private int _next;
    private int _yielded;
    private int _start;
    private int _end;

    /// <summary>Initializes a splitter.</summary>
    /// <param name="span">The span to split.</param>
    /// <param name="separator">The separator strategy.</param>
    /// <param name="options">Split options.</param>
    /// <param name="count">Maximum number of entries; the last one holds the remainder.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
    public SpanSplitter(ReadOnlySpan<char> span, TSeparator separator, StringSplitOptions options = StringSplitOptions.None, int count = int.MaxValue) {
        Preca.ThrowIfNegative(count);

        this._original = span;
        this._separator = separator;
        this._removeEmptyEntries = (options & StringSplitOptions.RemoveEmptyEntries) != 0;
        this._trimEntries = (options & StringSplitOptions.TrimEntries) != 0;
        this._maxCount = count;
        this._next = 0;
        this._yielded = 0;
        this._start = 0;
        this._end = 0;
    }

    /// <summary>Returns this instance as an enumerator for use in a <c>foreach</c> loop.</summary>
    public readonly SpanSplitter<TSeparator> GetEnumerator() {
        return this;
    }

    /// <summary>
    /// Gets the entry at the current position of the enumerator.
    /// Only valid after <see cref="MoveNext"/> returned <see langword="true"/>.
    /// </summary>
    public readonly SplitEntry Current => new(this._original[this._start..this._end], this._start, this._end);

    /// <summary>Advances the enumerator to the next segment of the span.</summary>
    /// <returns><see langword="true"/> if the enumerator was successfully advanced; otherwise, <see langword="false"/>.</returns>
    public bool MoveNext() {
        ReadOnlySpan<char> original = this._original;

        while(this._next <= original.Length) {
            // Entry limit reached (also covers count == 0).
            if(this._yielded >= this._maxCount) {
                this._next = original.Length + 1;
                return false;
            }

            int start = this._next;
            int end;

            if(this._yielded == this._maxCount - 1) {
                // Before taking the final remainder, discard empty fields between the previous
                // entry and this one. count == 1 must retain the complete input, as string.Split does.
                if(this._removeEmptyEntries && this._yielded > 0) {
                    start = this.SkipEmptyEntriesBeforeRemainder(original, start);
                }
                end = original.Length;
                this._next = original.Length + 1;
            } else {
                int index = this._separator.IndexOf(original[start..], out int separatorLength);
                if(index < 0) {
                    end = original.Length;
                    this._next = original.Length + 1;
                } else {
                    end = start + index;
                    this._next = end + separatorLength;
                }
            }

            if(this._trimEntries) {
                Trim(original, ref start, ref end);
            }

            if(this._removeEmptyEntries && start == end) {
                continue;
            }

            this._start = start;
            this._end = end;
            this._yielded++;
            return true;
        }

        return false;
    }

    private readonly int SkipEmptyEntriesBeforeRemainder(ReadOnlySpan<char> original, int start) {
        while(start < original.Length) {
            int index = this._separator.IndexOf(original[start..], out int separatorLength);
            if(index < 0) break;

            int candidateStart = start;
            int candidateEnd = start + index;
            if(this._trimEntries) Trim(original, ref candidateStart, ref candidateEnd);
            if(candidateStart != candidateEnd) break;

            start += index + separatorLength;
        }
        return start;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Trim(ReadOnlySpan<char> original, ref int start, ref int end) {
        while(start < end && char.IsWhiteSpace(original[start])) {
            start++;
        }
        while(end > start && char.IsWhiteSpace(original[end - 1])) {
            end--;
        }
    }
}

/// <summary>Represents one segment produced by <see cref="SpanSplitter{TSeparator}"/>.</summary>
[Experimental("WIAOJ_SPNSPLTTR")]
public readonly ref struct SplitEntry {
    /// <summary>Initializes a new entry.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public SplitEntry(ReadOnlySpan<char> value, int start, int end) {
        this.Value = value;
        this.Start = start;
        this.End = end;
    }

    /// <summary>The segment content.</summary>
    public ReadOnlySpan<char> Value { get; }

    /// <summary>Inclusive start index of the segment in the original span.</summary>
    public int Start { get; }

    /// <summary>Exclusive end index of the segment in the original span.</summary>
    public int End { get; }

    /// <summary>The segment length.</summary>
    public int Length => this.Value.Length;

    /// <summary><see langword="true"/> if the segment is empty.</summary>
    public bool IsEmpty => this.Value.IsEmpty;

    /// <summary>The segment bounds in the original span.</summary>
    public Range Range => new(this.Start, this.End);

    /// <summary>Deconstructs the entry into its value and bounds.</summary>
    public void Deconstruct(out ReadOnlySpan<char> value, out int start, out int end) {
        value = this.Value;
        start = this.Start;
        end = this.End;
    }

    /// <summary>Returns the segment content as a new string.</summary>
    public override string ToString() {
        return this.Value.ToString();
    }

    /// <summary>Implicitly converts an entry to its <see cref="ReadOnlySpan{Char}"/> value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator ReadOnlySpan<char>(SplitEntry entry) {
        return entry.Value;
    }
}

/// <summary>Extension methods that create a <see cref="SpanSplitter{TSeparator}"/> without allocating.</summary>
[Experimental("WIAOJ_SPNSPLTTR")]
public static class SpanSplitterExtensions {
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static StringSplitOptions ToOptions(bool removeEmptyEntries) {
        return removeEmptyEntries ? StringSplitOptions.RemoveEmptyEntries : StringSplitOptions.None;
    }

    #region ReadOnlySpan<char>

    /// <summary>Splits a span on a single character without any heap allocation.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<CharSeparator> SplitSpan(this ReadOnlySpan<char> span, char separator) {
        return new(span, new CharSeparator(separator));
    }

    /// <inheritdoc cref="SplitSpan(ReadOnlySpan{char}, char)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<CharSeparator> SplitSpan(this ReadOnlySpan<char> span, char separator, bool removeEmptyEntries) {
        return new(span, new CharSeparator(separator), ToOptions(removeEmptyEntries));
    }

    /// <inheritdoc cref="SplitSpan(ReadOnlySpan{char}, char)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<CharSeparator> SplitSpan(this ReadOnlySpan<char> span, char separator, StringSplitOptions options, int count = int.MaxValue) {
        return new(span, new CharSeparator(separator), options, count);
    }

    /// <summary>Splits a span on any of the given characters using optimized <see cref="SearchValues{Char}"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<AnySeparator> SplitSpan(this ReadOnlySpan<char> span, SearchValues<char> searchValues) {
        return new(span, new AnySeparator(searchValues));
    }

    /// <inheritdoc cref="SplitSpan(ReadOnlySpan{char}, SearchValues{char})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<AnySeparator> SplitSpan(this ReadOnlySpan<char> span, SearchValues<char> searchValues, bool removeEmptyEntries) {
        return new(span, new AnySeparator(searchValues), ToOptions(removeEmptyEntries));
    }

    /// <inheritdoc cref="SplitSpan(ReadOnlySpan{char}, SearchValues{char})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<AnySeparator> SplitSpan(this ReadOnlySpan<char> span, SearchValues<char> searchValues, StringSplitOptions options, int count = int.MaxValue) {
        return new(span, new AnySeparator(searchValues), options, count);
    }

    /// <summary>Splits a span on a multi-character separator sequence.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<SequenceSeparator> SplitSpan(this ReadOnlySpan<char> span, ReadOnlySpan<char> separator) {
        return new(span, new SequenceSeparator(separator));
    }

    /// <inheritdoc cref="SplitSpan(ReadOnlySpan{char}, ReadOnlySpan{char})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<SequenceSeparator> SplitSpan(this ReadOnlySpan<char> span, ReadOnlySpan<char> separator, bool removeEmptyEntries) {
        return new(span, new SequenceSeparator(separator), ToOptions(removeEmptyEntries));
    }

    /// <inheritdoc cref="SplitSpan(ReadOnlySpan{char}, ReadOnlySpan{char})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<SequenceSeparator> SplitSpan(this ReadOnlySpan<char> span, ReadOnlySpan<char> separator, StringSplitOptions options, int count = int.MaxValue) {
        return new(span, new SequenceSeparator(separator), options, count);
    }

    #endregion

    #region string?

    /// <summary>Splits a string on a single character without allocating new strings or arrays.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<CharSeparator> SplitSpan(this string? s, char separator) {
        return new(s.AsSpan(), new CharSeparator(separator));
    }

    /// <inheritdoc cref="SplitSpan(string?, char)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<CharSeparator> SplitSpan(this string? s, char separator, bool removeEmptyEntries) {
        return new(s.AsSpan(), new CharSeparator(separator), ToOptions(removeEmptyEntries));
    }

    /// <inheritdoc cref="SplitSpan(string?, char)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<CharSeparator> SplitSpan(this string? s, char separator, StringSplitOptions options, int count = int.MaxValue) {
        return new(s.AsSpan(), new CharSeparator(separator), options, count);
    }

    /// <summary>Splits a string on any of the given characters using optimized <see cref="SearchValues{Char}"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<AnySeparator> SplitSpan(this string? s, SearchValues<char> searchValues) {
        return new(s.AsSpan(), new AnySeparator(searchValues));
    }

    /// <inheritdoc cref="SplitSpan(string?, SearchValues{char})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<AnySeparator> SplitSpan(this string? s, SearchValues<char> searchValues, bool removeEmptyEntries) {
        return new(s.AsSpan(), new AnySeparator(searchValues), ToOptions(removeEmptyEntries));
    }

    /// <inheritdoc cref="SplitSpan(string?, SearchValues{char})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<AnySeparator> SplitSpan(this string? s, SearchValues<char> searchValues, StringSplitOptions options, int count = int.MaxValue) {
        return new(s.AsSpan(), new AnySeparator(searchValues), options, count);
    }

    /// <summary>Splits a string on a multi-character separator sequence.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<SequenceSeparator> SplitSpan(this string? s, ReadOnlySpan<char> separator) {
        return new(s.AsSpan(), new SequenceSeparator(separator));
    }

    /// <inheritdoc cref="SplitSpan(string?, ReadOnlySpan{char})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<SequenceSeparator> SplitSpan(this string? s, ReadOnlySpan<char> separator, bool removeEmptyEntries) {
        return new(s.AsSpan(), new SequenceSeparator(separator), ToOptions(removeEmptyEntries));
    }

    /// <inheritdoc cref="SplitSpan(string?, ReadOnlySpan{char})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<SequenceSeparator> SplitSpan(this string? s, ReadOnlySpan<char> separator, StringSplitOptions options, int count = int.MaxValue) {
        return new(s.AsSpan(), new SequenceSeparator(separator), options, count);
    }

    #endregion

    #region Span<char>

    // Extension receivers do not apply user-defined conversions, so Span<char> needs its own overloads.

    /// <inheritdoc cref="SplitSpan(ReadOnlySpan{char}, char)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<CharSeparator> SplitSpan(this Span<char> span, char separator) {
        return new(span, new CharSeparator(separator));
    }

    /// <inheritdoc cref="SplitSpan(ReadOnlySpan{char}, char)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<CharSeparator> SplitSpan(this Span<char> span, char separator, bool removeEmptyEntries) {
        return new(span, new CharSeparator(separator), ToOptions(removeEmptyEntries));
    }

    /// <inheritdoc cref="SplitSpan(ReadOnlySpan{char}, char)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<CharSeparator> SplitSpan(this Span<char> span, char separator, StringSplitOptions options, int count = int.MaxValue) {
        return new(span, new CharSeparator(separator), options, count);
    }

    /// <inheritdoc cref="SplitSpan(ReadOnlySpan{char}, SearchValues{char})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<AnySeparator> SplitSpan(this Span<char> span, SearchValues<char> searchValues) {
        return new(span, new AnySeparator(searchValues));
    }

    /// <inheritdoc cref="SplitSpan(ReadOnlySpan{char}, SearchValues{char})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<AnySeparator> SplitSpan(this Span<char> span, SearchValues<char> searchValues, bool removeEmptyEntries) {
        return new(span, new AnySeparator(searchValues), ToOptions(removeEmptyEntries));
    }

    /// <inheritdoc cref="SplitSpan(ReadOnlySpan{char}, SearchValues{char})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<AnySeparator> SplitSpan(this Span<char> span, SearchValues<char> searchValues, StringSplitOptions options, int count = int.MaxValue) {
        return new(span, new AnySeparator(searchValues), options, count);
    }

    /// <inheritdoc cref="SplitSpan(ReadOnlySpan{char}, ReadOnlySpan{char})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<SequenceSeparator> SplitSpan(this Span<char> span, ReadOnlySpan<char> separator) {
        return new(span, new SequenceSeparator(separator));
    }

    /// <inheritdoc cref="SplitSpan(ReadOnlySpan{char}, ReadOnlySpan{char})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<SequenceSeparator> SplitSpan(this Span<char> span, ReadOnlySpan<char> separator, bool removeEmptyEntries) {
        return new(span, new SequenceSeparator(separator), ToOptions(removeEmptyEntries));
    }

    /// <inheritdoc cref="SplitSpan(ReadOnlySpan{char}, ReadOnlySpan{char})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpanSplitter<SequenceSeparator> SplitSpan(this Span<char> span, ReadOnlySpan<char> separator, StringSplitOptions options, int count = int.MaxValue) {
        return new(span, new SequenceSeparator(separator), options, count);
    }

    #endregion
}