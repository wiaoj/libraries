using System.Buffers;
using System.Text;
using Wiaoj.Http.Internal;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http;

/// <summary>Escaped query pairs sorted according to explicit application semantics.</summary>
internal static class QueryCanonical {
    private const int SmallInputThreshold = 8;
    private const int PairStackCapacity = 16;
    private const int OutputStackCapacity = 512;
    private static readonly SearchValues<char> Unreserved = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~");
    private readonly record struct SmallPair(string Key, string Value, bool HasEquals, int Order);
    // Retain the measured small-input path; native struct comparers are used by the pooled path.
    private static readonly IComparer<SmallPair> SmallValueOrder = Comparer<SmallPair>.Create(static (a,b) => {
        int al=a.Key.Length+(a.HasEquals?1:0)+a.Value.Length, bl=b.Key.Length+(b.HasEquals?1:0)+b.Value.Length;
        for(int i=0,length=Math.Min(al,bl);i<length;i++) {
            char ac=i<a.Key.Length?a.Key[i]:i==a.Key.Length?'=':a.Value[i-a.Key.Length-1];
            char bc=i<b.Key.Length?b.Key[i]:i==b.Key.Length?'=':b.Value[i-b.Key.Length-1];
            if(ac!=bc)return ac.CompareTo(bc);
        }
        return al.CompareTo(bl);
    });
    private static readonly IComparer<SmallPair> SmallKeyOrder = Comparer<SmallPair>.Create(static (a,b) => {
        int key=StringComparer.Ordinal.Compare(a.Key,b.Key);return key!=0?key:a.Order.CompareTo(b.Order);
    });
    private readonly record struct RawPair(string Key, string? Value, int KeyLength, int ValueLength, int Order);
    private readonly record struct Pair(int Start, int Length, int KeyLength, int Order);
    private readonly struct PairComparer(char[] text, bool sortValues) : IComparer<Pair> {
        public int Compare(Pair a, Pair b) {
            int order = text.AsSpan(a.Start, sortValues ? a.Length : a.KeyLength)
                .SequenceCompareTo(text.AsSpan(b.Start, sortValues ? b.Length : b.KeyLength));
            return order != 0 || sortValues ? order : a.Order.CompareTo(b.Order);
        }
    }
    private readonly struct RawComparer(bool sortValues, bool keyOnly) : IComparer<RawPair> {
        public int Compare(RawPair a, RawPair b) {
            if(!sortValues) { int key = a.Key.AsSpan().SequenceCompareTo(b.Key); return key != 0 ? key : a.Order.CompareTo(b.Order); }
            int al = a.Key.Length + (a.Value is null && keyOnly ? 0 : 1) + (a.Value?.Length ?? 0);
            int bl = b.Key.Length + (b.Value is null && keyOnly ? 0 : 1) + (b.Value?.Length ?? 0);
            for(int i=0, length=Math.Min(al,bl);i<length;i++) {
                char ac = i<a.Key.Length ? a.Key[i] : i==a.Key.Length ? '=' : a.Value![i-a.Key.Length-1];
                char bc = i<b.Key.Length ? b.Key[i] : i==b.Key.Length ? '=' : b.Value![i-b.Key.Length-1];
                if(ac!=bc) return ac.CompareTo(bc);
            }
            return al.CompareTo(bl);
        }
    }
    private readonly ref struct OutputState(ReadOnlySpan<char> text, ReadOnlySpan<Pair> pairs) {
        public ReadOnlySpan<char> Text { get; } = text;
        public ReadOnlySpan<Pair> Pairs { get; } = pairs;
    }
    public static string Build(IEnumerable<KeyValuePair<string,string?>> pairs) => Build(pairs,QueryCanonicalOptions.Default,HttpInputLimits.Unlimited);
    public static string Build(IEnumerable<KeyValuePair<string,string?>> pairs, QueryCanonicalOptions options) => Build(pairs,options,HttpInputLimits.Unlimited);
    public static string Build(IEnumerable<KeyValuePair<string,string?>> pairs, HttpInputLimits limits) => Build(pairs,QueryCanonicalOptions.Default,limits);
    public static string Build(IEnumerable<KeyValuePair<string, string?>> pairs, QueryCanonicalOptions options, HttpInputLimits limits) {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(pairs);
        if(ReferenceEquals(limits,HttpInputLimits.Unlimited) && pairs.TryGetNonEnumeratedCount(out int count) && count <= SmallInputThreshold) return BuildSmall(pairs,options);
        if(TryBuild(pairs, out string result, options, limits) == HttpParseStatus.LimitExceeded)
            throw new ArgumentException("HTTP input exceeds configured limits.", nameof(pairs));
        return result;
    }
    public static HttpParseStatus TryBuild(IEnumerable<KeyValuePair<string,string?>> pairs, out string result) => TryBuild(pairs,out result,QueryCanonicalOptions.Default,HttpInputLimits.Unlimited);
    public static HttpParseStatus TryBuild(IEnumerable<KeyValuePair<string,string?>> pairs, out string result, QueryCanonicalOptions options) => TryBuild(pairs,out result,options,HttpInputLimits.Unlimited);
    public static HttpParseStatus TryBuild(IEnumerable<KeyValuePair<string,string?>> pairs, out string result, HttpInputLimits limits) => TryBuild(pairs,out result,QueryCanonicalOptions.Default,limits);
    public static HttpParseStatus TryBuild(IEnumerable<KeyValuePair<string, string?>> pairs, out string result,
        QueryCanonicalOptions options, HttpInputLimits limits) {
        ArgumentNullException.ThrowIfNull(pairs);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(limits);
        result = string.Empty;
        InlineBuffer<RawPair> rawStorage = default;
        var raw = new ValueList<RawPair>(rawStorage);
        Span<Pair> pairStorage = stackalloc Pair[PairStackCapacity];
        var encoded = new ValueList<Pair>(pairStorage);
        char[]? arena = null;
        long inputLength = 0, count = 0;
        int encodedLength = 0;
        bool allUnescaped = true;
        try {
            foreach(var pair in pairs) {
                ArgumentNullException.ThrowIfNull(pair.Key);
                inputLength += pair.Key.Length + (long)(pair.Value?.Length ?? 0);
                if(!ReferenceEquals(limits,HttpInputLimits.Unlimited) && !limits.Allows(inputLength, ++count)) return HttpParseStatus.LimitExceeded;
                if(pair.Value is null && options.NullValues == QueryNullValueHandling.Omit) continue;
                string key = options.LowercaseKeys ? pair.Key.ToLowerInvariant() : pair.Key;
                raw.Add(new(key, pair.Value, 0, 0, raw.Count));
            }
            if(raw.Count == 0) return HttpParseStatus.Success;
            if(raw.Count <= 8) {
                // Small requests favor BCL escaping; the pooled arena pays off for larger collections.
                var small = raw.AsSpan();
                for(int i=0;i<small.Length;i++) {
                    var pair = small[i];
                    string key = Uri.EscapeDataString(pair.Key);
                    string? value = pair.Value is null ? null : Uri.EscapeDataString(pair.Value);
                    small[i] = new(key, value, key.Length, value?.Length ?? 0, pair.Order);
                    encodedLength = checked(encodedLength + key.Length + (value?.Length ?? 0) + (value is not null || options.NullValues != QueryNullValueHandling.KeyOnly ? 1 : 0));
                }
                result = FormatPrepared(small,checked(encodedLength+small.Length-1),options);
                return HttpParseStatus.Success;
            }
            var prepared = raw.AsSpan();
            for(int i=0;i<prepared.Length;i++) {
                var pair = prepared[i];
                int kl = EscapeLength(pair.Key), vl = EscapeLength(pair.Value);
                allUnescaped &= kl == pair.Key.Length && vl == (pair.Value?.Length ?? 0);
                prepared[i] = pair with { KeyLength=kl,ValueLength=vl };
                encodedLength = checked(encodedLength + kl + vl + (pair.Value is not null || options.NullValues != QueryNullValueHandling.KeyOnly ? 1 : 0));
            }
            int outputLength = checked(encodedLength + raw.Count - 1);
            if(allUnescaped) {
                result = FormatPrepared(prepared,outputLength,options);
                return HttpParseStatus.Success;
            }
            arena = ArrayPool<char>.Shared.Rent(Math.Max(1, encodedLength));
            int offset = 0;
            foreach(var pair in raw.AsSpan()) {
                int start = offset;
                int keyLength = pair.KeyLength;
                if(keyLength == pair.Key.Length) pair.Key.AsSpan().CopyTo(arena.AsSpan(offset));
                else if(!Uri.TryEscapeDataString(pair.Key, arena.AsSpan(offset, keyLength), out _)) throw new InvalidOperationException("Incorrect escape capacity.");
                offset += keyLength;
                if(pair.Value is not null || options.NullValues != QueryNullValueHandling.KeyOnly) arena[offset++] = '=';
                int valueLength = pair.ValueLength;
                if(valueLength == (pair.Value?.Length ?? 0)) pair.Value.AsSpan().CopyTo(arena.AsSpan(offset));
                else if(!Uri.TryEscapeDataString(pair.Value.AsSpan(), arena.AsSpan(offset, valueLength), out _)) throw new InvalidOperationException("Incorrect escape capacity.");
                offset += valueLength;
                encoded.Add(new(start, offset - start, keyLength, encoded.Count));
            }
            encoded.AsSpan().Sort(new PairComparer(arena, options.SortValues));
            result = string.Create(outputLength, new OutputState(arena.AsSpan(0, offset), encoded.AsSpan()), static (destination, state) => {
                int position = 0;
                bool first = true;
                foreach(var pair in state.Pairs) {
                    if(!first) destination[position++] = '&';
                    first = false;
                    state.Text.Slice(pair.Start, pair.Length).CopyTo(destination[position..]);
                    position += pair.Length;
                }
            });
            return HttpParseStatus.Success;
        } finally {
            raw.Dispose(); encoded.Dispose();
            if(arena is not null) ArrayPool<char>.Shared.Return(arena, clearArray: true);
        }
    }
    private static string BuildSmall(IEnumerable<KeyValuePair<string,string?>> pairs, QueryCanonicalOptions options) {
        InlineBuffer<SmallPair> storage = default;
        var values = new ValueList<SmallPair>(storage);
        int length=0;
        try {
            foreach(var pair in pairs) {
                ArgumentNullException.ThrowIfNull(pair.Key);
                if(pair.Value is null && options.NullValues == QueryNullValueHandling.Omit) continue;
                string key=Uri.EscapeDataString(options.LowercaseKeys?pair.Key.ToLowerInvariant():pair.Key);
                string value=Uri.EscapeDataString(pair.Value??string.Empty);
                bool equals=pair.Value is not null || options.NullValues!=QueryNullValueHandling.KeyOnly;
                values.Add(new(key,value,equals,values.Count));
                length=checked(length+key.Length+value.Length+(equals?1:0));
            }
            if(values.Count==0)return string.Empty;
            length=checked(length+values.Count-1);
            values.AsSpan().Sort(options.SortValues?SmallValueOrder:SmallKeyOrder);
            using var output=new ValueBuffer<char>(length,stackalloc char[OutputStackCapacity]);
            var destination=output.Span;int offset=0;bool first=true;
            foreach(var pair in values.AsSpan()) {
                if(!first)destination[offset++]='&';first=false;
                pair.Key.AsSpan().CopyTo(destination[offset..]);offset+=pair.Key.Length;
                if(pair.HasEquals)destination[offset++]='=';
                pair.Value.AsSpan().CopyTo(destination[offset..]);offset+=pair.Value.Length;
            }
            return new string(destination);
        }finally {values.Dispose();}
    }
    private static string FormatPrepared(Span<RawPair> pairs, int length, QueryCanonicalOptions options) {
        pairs.Sort(new RawComparer(options.SortValues,options.NullValues == QueryNullValueHandling.KeyOnly));
        using var buffer = new ValueBuffer<char>(length,stackalloc char[OutputStackCapacity]);
        Span<char> destination=buffer.Span;
        int position=0; bool first=true;
        foreach(var pair in pairs) {
            if(!first) destination[position++]='&'; first=false;
            pair.Key.AsSpan().CopyTo(destination[position..]); position+=pair.Key.Length;
            if(pair.Value is not null || options.NullValues != QueryNullValueHandling.KeyOnly) destination[position++]='=';
            pair.Value.AsSpan().CopyTo(destination[position..]); position+=pair.Value?.Length ?? 0;
        }
        return new string(destination);
    }
    private static int EscapeLength(ReadOnlySpan<char> text) {
        if(!text.ContainsAnyExcept(Unreserved)) return text.Length;
        int length = 0;
        while(!text.IsEmpty) {
            char c = text[0];
            if(char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~') { length = checked(length + 1); text = text[1..]; }
            else if(c <= 127) { length = checked(length + 3); text = text[1..]; }
            else {
                var status = Rune.DecodeFromUtf16(text, out Rune rune, out int consumed);
                if(status != OperationStatus.Done) { rune = Rune.ReplacementChar; consumed = 1; }
                length = checked(length + rune.Utf8SequenceLength * 3);
                text = text[consumed..];
            }
        }
        return length;
    }
}
