#pragma warning disable WIAOJ_SPNSPLTTR // SpanSplitter is [Experimental]
#nullable enable

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Benchmarks.Primitives;

/// <summary>
/// Each category has its own baseline (string.Split), so Ratio is only ever compared within one scenario.
/// Every benchmark returns sum(lengths) + count; GlobalSetup checks aggregate work within each category.
/// The entry point separately runs entry-by-entry edge-case verification before starting measurements.
/// Run in Release, without a debugger attached.
/// </summary>
[MemoryDiagnoser]
[RankColumn]
[CategoriesColumn]
[HideColumns("Median")]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory, BenchmarkLogicalGroupRule.ByParams)]
public class SpanSplitterBenchmark {
    private const char Sep = ',';
    private const string SepAnyChars = ",;|";
    private const string SepSequence = ", ";

    /// <summary>Approximate input length in chars: a config value, a log line, a data block.</summary>
    [Params(64, 1_024, 16_384)]
    public int Length { get; set; }

    private string _single = null!;   // separators: ','
    private string _any = null!;      // separators: ',' ';' '|'
    private string _sequence = null!; // separator: ", "
    private string _trim = null!;     // ',' separated, tokens padded with spaces

    private char[] _anyArray = null!;
    private SearchValues<char> _anyValues = null!;

    [GlobalSetup]
    public void Setup() {
        this._anyArray = SepAnyChars.ToCharArray();
        this._anyValues = SearchValues.Create(SepAnyChars);

        this._single = Generate(this.Length, 1, _ => ",");
        this._any = Generate(this.Length, 2, r => SepAnyChars[r.Next(SepAnyChars.Length)].ToString());
        this._sequence = Generate(this.Length, 3, _ => SepSequence);
        this._trim = Generate(this.Length, 4, _ => ",", pad: true);

        // Correctness gate: all candidates of a category must agree.
        Check("Single", this.Single_StringSplit(), this.Single_DotNetSpan(), this.Single_Wiaoj(), this.Single_Branching());
        Check("SingleRemoveEmpty", this.RemoveEmpty_StringSplit(), this.RemoveEmpty_DotNetSpan(), this.RemoveEmpty_Wiaoj(), this.RemoveEmpty_Branching());
        Check("Any", this.Any_StringSplit(), this.Any_DotNetSpan(), this.Any_Wiaoj(), this.Any_Branching());
        Check("Sequence", this.Sequence_StringSplit(), this.Sequence_DotNetSpan(), this.Sequence_Wiaoj());
        Check("Trim", this.Trim_StringSplit(), this.Trim_Wiaoj());
    }

    /// <summary>
    /// Random token lengths 0..12 (0 produces empty entries, so RemoveEmptyEntries has real work to do).
    /// Seeded, so every run and every Params value is reproducible.
    /// </summary>
    private static string Generate(int length, int seed, Func<Random, string> separator, bool pad = false) {
        Random rnd = new(seed);
        StringBuilder sb = new(length + 16);
        while(sb.Length < length) {
            int tokenLength = rnd.Next(0, 13);
            if(pad && tokenLength > 0) sb.Append(' ', rnd.Next(0, 3));
            for(int i = 0; i < tokenLength; i++) sb.Append((char)('a' + rnd.Next(26)));
            if(pad && tokenLength > 0) sb.Append(' ', rnd.Next(0, 3));
            sb.Append(separator(rnd));
        }
        return sb.ToString();
    }

    private static void Check(string name, params int[] results) {
        if(results.Any(r => r != results[0]))
            throw new InvalidOperationException($"Result mismatch in '{name}': [{string.Join(", ", results)}]");
    }

    // =========================================================
    // SINGLE CHAR
    // =========================================================

    [Benchmark(Baseline = true, Description = "string.Split"), BenchmarkCategory("Single")]
    public int Single_StringSplit() {
        int sum = 0, count = 0;
        foreach(string p in this._single.Split(Sep)) { sum += p.Length; count++; }
        return sum + count;
    }

    [Benchmark(Description = "MemoryExtensions.Split"), BenchmarkCategory("Single")]
    public int Single_DotNetSpan() {
        int sum = 0, count = 0;
        ReadOnlySpan<char> span = this._single;
        foreach(Range r in span.Split(Sep)) { sum += span[r].Length; count++; }
        return sum + count;
    }

    [Benchmark(Description = "Wiaoj (generic)"), BenchmarkCategory("Single")]
    public int Single_Wiaoj() {
        int sum = 0, count = 0;
        ReadOnlySpan<char> span = this._single;
        foreach(SplitEntry e in span.SplitSpan(Sep)) { sum += e.Length; count++; }
        return sum + count;
    }

    [Benchmark(Description = "Wiaoj (branching)"), BenchmarkCategory("Single")]
    public int Single_Branching() {
        int sum = 0, count = 0;
        ReadOnlySpan<char> span = this._single;
        foreach(ReadOnlySpan<char> e in new BranchingSplitter(span, Sep, false)) { sum += e.Length; count++; }
        return sum + count;
    }

    // =========================================================
    // SINGLE CHAR + RemoveEmptyEntries
    // =========================================================

    [Benchmark(Baseline = true, Description = "string.Split"), BenchmarkCategory("SingleRemoveEmpty")]
    public int RemoveEmpty_StringSplit() {
        int sum = 0, count = 0;
        foreach(string p in this._single.Split(Sep, StringSplitOptions.RemoveEmptyEntries)) { sum += p.Length; count++; }
        return sum + count;
    }

    [Benchmark(Description = "MemoryExtensions.Split (manual skip)"), BenchmarkCategory("SingleRemoveEmpty")]
    public int RemoveEmpty_DotNetSpan() {
        int sum = 0, count = 0;
        ReadOnlySpan<char> span = this._single;
        foreach(Range r in span.Split(Sep)) {
            int len = span[r].Length;
            if(len == 0) continue;
            sum += len; count++;
        }
        return sum + count;
    }

    [Benchmark(Description = "Wiaoj (generic)"), BenchmarkCategory("SingleRemoveEmpty")]
    public int RemoveEmpty_Wiaoj() {
        int sum = 0, count = 0;
        ReadOnlySpan<char> span = this._single;
        foreach(SplitEntry e in span.SplitSpan(Sep, removeEmptyEntries: true)) { sum += e.Length; count++; }
        return sum + count;
    }

    [Benchmark(Description = "Wiaoj (branching)"), BenchmarkCategory("SingleRemoveEmpty")]
    public int RemoveEmpty_Branching() {
        int sum = 0, count = 0;
        ReadOnlySpan<char> span = this._single;
        foreach(ReadOnlySpan<char> e in new BranchingSplitter(span, Sep, true)) { sum += e.Length; count++; }
        return sum + count;
    }

    // =========================================================
    // ANY OF (SearchValues)
    // =========================================================

    [Benchmark(Baseline = true, Description = "string.Split(char[])"), BenchmarkCategory("Any")]
    public int Any_StringSplit() {
        int sum = 0, count = 0;
        foreach(string p in this._any.Split(this._anyArray)) { sum += p.Length; count++; }
        return sum + count;
    }

    [Benchmark(Description = "MemoryExtensions.SplitAny"), BenchmarkCategory("Any")]
    public int Any_DotNetSpan() {
        int sum = 0, count = 0;
        ReadOnlySpan<char> span = this._any;
        foreach(Range r in span.SplitAny(this._anyArray)) { sum += span[r].Length; count++; }
        return sum + count;
    }

    [Benchmark(Description = "Wiaoj (generic, SearchValues)"), BenchmarkCategory("Any")]
    public int Any_Wiaoj() {
        int sum = 0, count = 0;
        ReadOnlySpan<char> span = this._any;
        foreach(SplitEntry e in span.SplitSpan(this._anyValues)) { sum += e.Length; count++; }
        return sum + count;
    }

    [Benchmark(Description = "Wiaoj (branching, SearchValues)"), BenchmarkCategory("Any")]
    public int Any_Branching() {
        int sum = 0, count = 0;
        ReadOnlySpan<char> span = this._any;
        foreach(ReadOnlySpan<char> e in new BranchingSplitter(span, this._anyValues, false)) { sum += e.Length; count++; }
        return sum + count;
    }

    // =========================================================
    // SEQUENCE (multi-char separator)
    // =========================================================

    [Benchmark(Baseline = true, Description = "string.Split(string)"), BenchmarkCategory("Sequence")]
    public int Sequence_StringSplit() {
        int sum = 0, count = 0;
        foreach(string p in this._sequence.Split(SepSequence)) { sum += p.Length; count++; }
        return sum + count;
    }

    [Benchmark(Description = "MemoryExtensions.Split(span)"), BenchmarkCategory("Sequence")]
    public int Sequence_DotNetSpan() {
        int sum = 0, count = 0;
        ReadOnlySpan<char> span = this._sequence;
        ReadOnlySpan<char> sep = SepSequence;
        foreach(Range r in span.Split(sep)) { sum += span[r].Length; count++; }
        return sum + count;
    }

    [Benchmark(Description = "Wiaoj (generic)"), BenchmarkCategory("Sequence")]
    public int Sequence_Wiaoj() {
        int sum = 0, count = 0;
        ReadOnlySpan<char> span = this._sequence;
        ReadOnlySpan<char> sep = SepSequence;
        foreach(SplitEntry e in span.SplitSpan(sep)) { sum += e.Length; count++; }
        return sum + count;
    }

    // =========================================================
    // TrimEntries (no zero-alloc BCL equivalent)
    // =========================================================

    [Benchmark(Baseline = true, Description = "string.Split + TrimEntries"), BenchmarkCategory("Trim")]
    public int Trim_StringSplit() {
        int sum = 0, count = 0;
        foreach(string p in this._trim.Split(Sep, StringSplitOptions.TrimEntries)) { sum += p.Length; count++; }
        return sum + count;
    }

    [Benchmark(Description = "Wiaoj + TrimEntries"), BenchmarkCategory("Trim")]
    public int Trim_Wiaoj() {
        int sum = 0, count = 0;
        ReadOnlySpan<char> span = this._trim;
        foreach(SplitEntry e in span.SplitSpan(Sep, StringSplitOptions.TrimEntries)) { sum += e.Length; count++; }
        return sum + count;
    }
}

/// <summary>
/// The previous design: one non-generic type that checks <c>_searchValues is null</c> on every MoveNext.
/// Kept only to measure what the generic strategy actually buys.
/// </summary>
internal ref struct BranchingSplitter {
    private readonly ReadOnlySpan<char> _original;
    private readonly SearchValues<char>? _searchValues;
    private readonly char _separator;
    private readonly bool _removeEmpty;
    private int _next;
    private int _start;
    private int _end;

    public BranchingSplitter(ReadOnlySpan<char> span, char separator, bool removeEmpty) {
        this._original = span;
        this._separator = separator;
        this._searchValues = null;
        this._removeEmpty = removeEmpty;
        this._next = this._start = this._end = 0;
    }

    public BranchingSplitter(ReadOnlySpan<char> span, SearchValues<char> searchValues, bool removeEmpty) {
        this._original = span;
        this._separator = default;
        this._searchValues = searchValues;
        this._removeEmpty = removeEmpty;
        this._next = this._start = this._end = 0;
    }

    public readonly BranchingSplitter GetEnumerator() => this;

    public readonly ReadOnlySpan<char> Current => this._original.Slice(this._start, this._end - this._start);

    public bool MoveNext() {
        ReadOnlySpan<char> original = this._original;
        while(this._next <= original.Length) {
            ReadOnlySpan<char> rest = original.Slice(this._next);
            int index = this._searchValues is null
                ? rest.IndexOf(this._separator)
                : rest.IndexOfAny(this._searchValues);

            int start = this._next;
            int end;
            if(index < 0) {
                end = original.Length;
                this._next = end + 1;
            } else {
                end = start + index;
                this._next = end + 1;
            }

            if(this._removeEmpty && start == end) continue;

            this._start = start;
            this._end = end;
            return true;
        }
        return false;
    }
}

/// <summary>
/// Compares SpanSplitter output entry-by-entry with string.Split on edge cases.
/// Call <see cref="Run"/> once before BenchmarkRunner.Run; it throws with a list of all mismatches.
/// </summary>
public static class SpanSplitterVerification {
    private static readonly string[] Inputs = [
        "", ",", ",,", ",,,", "a", "a,", ",a", "a,b", "a,,b", "a,,,b", ",a,,b,",
        " a , b ,, c ", "a;b,c", "  ", " , "
    ];

    private static readonly StringSplitOptions[] Options = [
        StringSplitOptions.None,
        StringSplitOptions.RemoveEmptyEntries,
        StringSplitOptions.TrimEntries,
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
    ];

    private static readonly int[] Counts = [0, 1, 2, 3, int.MaxValue];

    public static void Run() {
        List<string> errors = [];
        char[] anyChars = [',', ';'];
        SearchValues<char> anyValues = SearchValues.Create(anyChars);

        foreach(string input in Inputs) {
            foreach(StringSplitOptions opt in Options) {
                foreach(int count in Counts) {
                    Compare(errors, "char", input, opt, count,
                        input.Split(',', count, opt),
                        Collect(input.AsSpan().SplitSpan(',', opt, count)));

                    Compare(errors, "any", input, opt, count,
                        input.Split(anyChars, count, opt),
                        Collect(input.AsSpan().SplitSpan(anyValues, opt, count)));

                    Compare(errors, "seq \",,\"", input, opt, count,
                        input.Split(",,", count, opt),
                        Collect(input.AsSpan().SplitSpan(",,".AsSpan(), opt, count)));

                    Compare(errors, "seq \"\"", input, opt, count,
                        input.Split("", count, opt),
                        Collect(input.AsSpan().SplitSpan(ReadOnlySpan<char>.Empty, opt, count)));
                }
            }
        }

        if(errors.Count > 0) {
            throw new InvalidOperationException(
                $"{errors.Count} mismatch(es) vs string.Split:{Environment.NewLine}" +
                string.Join(Environment.NewLine, errors.Take(50)));
        }

        Console.WriteLine("SpanSplitter verification passed.");
    }

    private static string[] Collect<TSeparator>(SpanSplitter<TSeparator> splitter)
        where TSeparator : struct, ISplitSeparator, allows ref struct {
        List<string> list = [];
        foreach(SplitEntry e in splitter) list.Add(e.ToString());
        return [.. list];
    }

    private static void Compare(List<string> errors, string kind, string input, StringSplitOptions opt, int count, string[] expected, string[] actual) {
        if(expected.SequenceEqual(actual)) return;
        errors.Add($"[{kind}] input=\"{input}\" opt={opt} count={count}: " +
                   $"expected [{string.Join("|", expected)}] got [{string.Join("|", actual)}]");
    }
}