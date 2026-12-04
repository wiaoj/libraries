using BenchmarkDotNet.Running;
using System;
using Wiaoj.Primitives;

namespace Wiaoj.Benchmarks.Primitives;

internal class Program {
    static void Main(string[] args) {
        // var _ = BenchmarkRunner.Run(typeof(Program).Assembly);
        //var _ = BenchmarkRunner.Run<BufferAndListBenchmarks>();
        //var _ = BenchmarkRunner.Run<IdGenerationBenchmark>();
        //BenchmarkRunner.Run<ValueListVsListBenchmark>();
        if(args is ["--base62-span", ..]) {
            BenchmarkSwitcher.FromTypes([typeof(Base62SpanBenchmarks)]).Run(args[1..]);
            return;
        }

        SpanSplitterVerification.Run();
        if(Array.IndexOf(args, "--verify-only") >= 0) return;
        var _ = BenchmarkRunner.Run<SpanSplitterBenchmark>();
        //var _ = BenchmarkRunner.Run<HashingBenchmark>(); 

    }
}