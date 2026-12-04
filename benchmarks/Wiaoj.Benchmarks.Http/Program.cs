using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Wiaoj.Http;
using Wiaoj.Http.AspNetCore;
using Wiaoj.Pagination;
using Wiaoj.Pagination.AspNetCore.Linking;

const int iterations = 10000, samples = 7;
foreach(int count in new[] { 3, 40 }) {
    IQueryCollection query = new QueryCollection(Enumerable.Range(0, count).ToDictionary(i => "key" + i, i => new StringValues("value" + i)));
    string expected = Legacy(query), actual = Current(query);
    if(expected != actual) throw new InvalidOperationException("Safe ASCII wire output changed.");
    if(args.Contains("--verify-only")) { Console.WriteLine($"Verified safe ASCII output for {count} pairs."); continue; }
    var before = Measure(() => Legacy(query)); var after = Measure(() => Current(query));
    Console.WriteLine($"pairs={count}: legacy {before.Ns:F1} ns {before.Bytes:F0} B; shared HTTP {after.Ns:F1} ns {after.Bytes:F0} B");
    if(args.Contains("--profile")) {
        var prepared = query.ReadDecodedQuery(); var reference = HttpUriReference.ParseEncoded("/items").WithQuery(prepared);
        foreach(var scenario in new (string Name, Func<string> Action)[] {
            ("query", () => query.ReadDecodedQuery().ToString()), ("path", () => HttpUriReference.ParseEncoded("/items").ToString()),
            ("write1", () => reference.FormatWithQueryParameters(new QueryParameter("page", "2"))) }) {
            var diagnostic = Measure(scenario.Action); Console.WriteLine($"  {scenario.Name}: {diagnostic.Ns:F1} ns {diagnostic.Bytes:F0} B");
        }
    }
}

static string Current(IQueryCollection query) {
    var context = new DefaultHttpContext(); context.Request.Path = "/items"; context.Request.Query = query;
    HttpRequest request = context.Request;
    var reference = HttpUriReference.ParseEncoded(request.PathBase.Add(request.Path).ToUriComponent())
        .WithQuery(request.ReadDecodedQuery());
    return Rfc8288LinkHeaderBuilder.Build(new PageMetadata(100, 3, 10), page =>
        reference.FormatWithQueryParameters(new QueryParameter("page", page.ToString(CultureInfo.InvariantCulture))));
}
// Frozen original production paths, including their complete escaping checks.
static string Legacy(IQueryCollection query) => BenchmarkBaseline.Rfc8288LinkHeaderBuilder.Build(
    new PageMetadata(100, 3, 10), page => LegacyPaginationUri.BuildOffsetUri("/items", query, page));
(double Ns, double Bytes) Measure(Func<string> action) {
    long warmStart = Stopwatch.GetTimestamp();
    do { for(int i = 0; i < 1000; i++) _ = action(); } while(Stopwatch.GetElapsedTime(warmStart).TotalSeconds < 1);
    double[] times = new double[samples], bytes = new double[samples]; int sink = 0;
    for(int round = 0; round < samples; round++) {
        long allocated = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for(int i = 0; i < iterations; i++) sink ^= action().Length;
        times[round] = Stopwatch.GetElapsedTime(start).TotalNanoseconds / iterations;
        bytes[round] = (GC.GetAllocatedBytesForCurrentThread() - allocated) / (double)iterations;
    }
    GC.KeepAlive(sink); Array.Sort(times); Array.Sort(bytes); return (times[samples / 2], bytes[samples / 2]);
}
