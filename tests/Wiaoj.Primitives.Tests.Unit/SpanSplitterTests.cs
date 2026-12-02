#pragma warning disable WIAOJ_SPNSPLTTR // Test the experimental splitter contract explicitly.
using System.Buffers;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Primitives.Tests.Unit;

public sealed class SpanSplitterTests {
    [Theory]
    [InlineData("a,,b",2)]
    [InlineData("a,,,b",2)]
    [InlineData(",a,,b,",2)]
    [InlineData(" a , b ,, c ",3)]
    [InlineData("a, ,b",2)]
    [InlineData("a,\t,\r\n,b",2)]
    [InlineData("a,,,",2)]
    [InlineData(",,a,b",1)]
    public void Limited_remove_empty_matches_string_split(string input,int count) {
        foreach(var options in new[] {StringSplitOptions.RemoveEmptyEntries,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries}) {
            Assert.Equal(input.Split(',',count,options),Collect(input,input.AsSpan().SplitSpan(',',options,count)));
            char[] separators=[',',';'];
            Assert.Equal(input.Split(separators,count,options),Collect(input,input.AsSpan().SplitSpan(SearchValues.Create(separators),options,count)));
        }
    }
    [Theory]
    [InlineData("a||||b","||",2)]
    [InlineData("a||||||b","||",2)]
    [InlineData("a||  ||b","||",2)]
    [InlineData("a||||","||",2)]
    [InlineData("||||a||b","||",1)]
    [InlineData("a,,,b",",,",2)]
    public void Limited_sequence_preserves_nonempty_remainder_and_partial_delimiters(string input,string separator,int count) {
        foreach(var options in new[] {StringSplitOptions.RemoveEmptyEntries,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries})
            Assert.Equal(input.Split(separator,count,options),Collect(input,input.AsSpan().SplitSpan(separator.AsSpan(),options,count)));
    }
    [Fact]
    public void Edge_case_matrix_matches_entries_and_original_slices() {
        string[] inputs=["",",",",,",",,,","a","a,",",a","a,b","a,,b","a,,,b",",a,,b,"," a , b ,, c ","a;b,c","  "," , ","a\u00a0,\u00a0,b","😀,,ü"];
        foreach(string input in inputs)
        foreach(var options in Enum.GetValues<StringSplitOptions>().Concat([StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries]))
        foreach(int count in new[] {0,1,2,3,int.MaxValue}) Verify(input,options,count);
    }
    [Fact]
    public void Seeded_random_inputs_match_bcl_across_options_counts_and_separator_strategies() {
        var random=new Random(20261202);
        const string alphabet="ab,;| \t\r\nü";
        for(int sample=0;sample<1000;sample++) {
            string input=new(Enumerable.Range(0,random.Next(80)).Select(_=>alphabet[random.Next(alphabet.Length)]).ToArray());
            foreach(var options in new[] {StringSplitOptions.None,StringSplitOptions.RemoveEmptyEntries,StringSplitOptions.TrimEntries,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries})
                Verify(input,options,sample%9);
        }
    }
    [Fact]
    public void Trimmed_last_remainder_exposes_correct_original_offsets() {
        const string input="a, ,  b,c  ";
        var splitter=input.AsSpan().SplitSpan(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries,2);
        Assert.True(splitter.MoveNext());Assert.Equal("a",splitter.Current.ToString());
        Assert.True(splitter.MoveNext());Assert.Equal("b,c",splitter.Current.ToString());
        Assert.Equal(6,splitter.Current.Start);Assert.Equal(9,splitter.Current.End);
        Assert.False(splitter.MoveNext());Assert.False(splitter.MoveNext());
    }
    [Fact]
    public void Bounded_remove_empty_iteration_does_not_allocate() {
        const string input="a,, , b,c";
        for(int i=0;i<1000;i++) _=Consume(input);
        long before=GC.GetAllocatedBytesForCurrentThread();int total=0;
        for(int i=0;i<1000;i++)total+=Consume(input);
        long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
        Assert.Equal(4000,total);Assert.Equal(0,allocated);
    }
    private static int Consume(string input) {
        int total=0;
        foreach(var entry in input.AsSpan().SplitSpan(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries,2)) total+=entry.Length;
        return total;
    }
    private static void Verify(string input,StringSplitOptions options,int count) {
        Assert.Equal(input.Split(',',count,options),Collect(input,input.AsSpan().SplitSpan(',',options,count)));
        char[] any=[',',';','|'];
        Assert.Equal(input.Split(any,count,options),Collect(input,input.AsSpan().SplitSpan(SearchValues.Create(any),options,count)));
        foreach(string sequence in new[] {",,",", ","||",""})
            Assert.Equal(input.Split(sequence,count,options),Collect(input,input.AsSpan().SplitSpan(sequence.AsSpan(),options,count)));
    }
    private static string[] Collect<T>(string original,SpanSplitter<T> splitter) where T:struct,ISplitSeparator,allows ref struct {
        var parts=new List<string>();
        foreach(var entry in splitter) {
            Assert.InRange(entry.Start,0,original.Length);Assert.InRange(entry.End,entry.Start,original.Length);
            Assert.Equal(original.AsSpan(entry.Start,entry.End-entry.Start).ToString(),entry.ToString());
            parts.Add(entry.ToString());
        }
        return parts.ToArray();
    }
}
